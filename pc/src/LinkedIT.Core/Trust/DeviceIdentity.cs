using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LinkedIT.Core.Trust;

/// <summary>
/// The PC's long-lived ECDSA P-256 identity. The private key is stored encrypted
/// with Windows DPAPI (current user), or with the supplied protector in tests.
/// </summary>
public sealed class DeviceIdentity : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly ECDsa _key;
    private readonly object _signGate = new();
    private bool _disposed;

    private DeviceIdentity(string name, ECDsa key)
    {
        Name = name;
        _key = key;
        PublicKeySpki = key.ExportSubjectPublicKeyInfo();
        PublicKeyBase64 = Convert.ToBase64String(PublicKeySpki);
        Fingerprint = TrustCrypto.Fingerprint(PublicKeySpki);
        DeviceId = TrustCrypto.DeviceId("pc", PublicKeySpki);
    }

    public string Name { get; }

    public byte[] PublicKeySpki { get; }

    public string PublicKeyBase64 { get; }

    public string Fingerprint { get; }

    public string DeviceId { get; }

    public string ShortFingerprint => TrustCrypto.FormatFingerprint(Fingerprint, 4);

    public string Sign(byte[] data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_signGate)
        {
            return Convert.ToBase64String(
                _key.SignData(
                    data,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.Rfc3279DerSequence));
        }
    }

    public string SignText(string text) => Sign(Encoding.UTF8.GetBytes(text));

    public static DeviceIdentity LoadOrCreate(
        string path,
        Func<byte[], byte[]>? protect = null,
        Func<byte[], byte[]>? unprotect = null)
    {
        var protectBytes = protect ?? Dpapi.Protect;
        var unprotectBytes = unprotect ?? Dpapi.Unprotect;

        if (File.Exists(path))
        {
            var dto = JsonSerializer.Deserialize<IdentityDto>(
                          File.ReadAllText(path, Encoding.UTF8),
                          JsonOptions)
                      ?? throw new InvalidOperationException("The PC identity file is empty.");

            if (string.IsNullOrWhiteSpace(dto.PrivateKey) ||
                string.IsNullOrWhiteSpace(dto.PublicKey))
            {
                throw new InvalidOperationException("The PC identity file is incomplete.");
            }

            var protectedBytes = Convert.FromBase64String(dto.PrivateKey);
            var pkcs8 = unprotectBytes(protectedBytes);
            var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(pkcs8, out _);

            var publicKey = key.ExportSubjectPublicKeyInfo();
            var storedPublic = Convert.FromBase64String(dto.PublicKey);
            if (!CryptographicOperations.FixedTimeEquals(publicKey, storedPublic))
            {
                key.Dispose();
                throw new InvalidOperationException("The PC identity file does not match its public key.");
            }

            var loadedName = string.IsNullOrWhiteSpace(dto.Name)
                ? Environment.MachineName
                : dto.Name.Trim();
            return new DeviceIdentity(loadedName, key);
        }

        var created = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = string.IsNullOrWhiteSpace(Environment.MachineName)
            ? "Windows PC"
            : Environment.MachineName;
        var publicSpki = created.ExportSubjectPublicKeyInfo();
        var privatePkcs8 = created.ExportPkcs8PrivateKey();
        var dtoNew = new IdentityDto
        {
            Name = name,
            PublicKey = Convert.ToBase64String(publicSpki),
            PrivateKey = Convert.ToBase64String(protectBytes(privatePkcs8))
        };

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(dtoNew, JsonOptions), new UTF8Encoding(false));
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        File.Move(temp, path);
        return new DeviceIdentity(name, created);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _key.Dispose();
    }

    private sealed class IdentityDto
    {
        public string? Name { get; set; }
        public string? PublicKey { get; set; }
        public string? PrivateKey { get; set; }
    }

    /// <summary>Windows DPAPI (current-user scope), no admin or extra package required.</summary>
    private static class Dpapi
    {
        private const int CryptProtectUiForbidden = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int Size;
            public IntPtr Data;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(
            ref DataBlob dataIn,
            string? description,
            IntPtr optionalEntropy,
            IntPtr reserved,
            IntPtr prompt,
            int flags,
            out DataBlob dataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(
            ref DataBlob dataIn,
            IntPtr description,
            IntPtr optionalEntropy,
            IntPtr reserved,
            IntPtr prompt,
            int flags,
            out DataBlob dataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        public static byte[] Protect(byte[] plaintext)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("DPAPI identity protection is Windows-only.");
            }

            var input = ToBlob(plaintext);
            try
            {
                if (!CryptProtectData(
                        ref input,
                        "LinkedIT PC identity",
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        CryptProtectUiForbidden,
                        out var output))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI protect failed.");
                }

                try
                {
                    return FromBlob(output);
                }
                finally
                {
                    LocalFree(output.Data);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(input.Data);
            }
        }

        public static byte[] Unprotect(byte[] protectedBytes)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("DPAPI identity protection is Windows-only.");
            }

            var input = ToBlob(protectedBytes);
            try
            {
                if (!CryptUnprotectData(
                        ref input,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        CryptProtectUiForbidden,
                        out var output))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI unprotect failed.");
                }

                try
                {
                    return FromBlob(output);
                }
                finally
                {
                    LocalFree(output.Data);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(input.Data);
            }
        }

        private static DataBlob ToBlob(byte[] bytes)
        {
            var pointer = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
            return new DataBlob { Size = bytes.Length, Data = pointer };
        }

        private static byte[] FromBlob(DataBlob blob)
        {
            var result = new byte[blob.Size];
            if (blob.Size > 0)
            {
                Marshal.Copy(blob.Data, result, 0, blob.Size);
            }

            return result;
        }
    }
}
