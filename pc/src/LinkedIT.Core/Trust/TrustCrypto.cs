using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LinkedIT.Core.Trust;

/// <summary>
/// Shared cryptographic primitives for LinkedIT pairing and sessions. The phone
/// implements the same wire transcripts in Kotlin, so the strings here are part
/// of the protocol and must not be changed without bumping <see cref="ProtocolInfo.Version"/>.
/// </summary>
public static class TrustCrypto
{
    public const int TokenBytes = 16;
    public const int NonceBytes = 16;
    public const int AesKeyBytes = 32;
    public const int GcmNonceBytes = 12;
    public const int GcmTagBytes = 16;
    public const string P256Oid = "1.2.840.10045.3.1.7";

    public static string Fingerprint(byte[] publicKeySpki) =>
        Convert.ToHexString(SHA256.HashData(publicKeySpki)).ToLowerInvariant();

    public static string DeviceId(string rolePrefix, byte[] publicKeySpki) =>
        $"{rolePrefix}-{Fingerprint(publicKeySpki)[..16]}";

    public static string FormatFingerprint(string hex, int groups = 8)
    {
        var text = hex.ToLowerInvariant();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        var count = 0;
        foreach (var chunk in Enumerable.Range(0, (text.Length + 3) / 4)
                     .Select(i => text.Substring(i * 4, Math.Min(4, text.Length - i * 4))))
        {
            if (count > 0)
            {
                builder.Append(' ');
            }

            builder.Append(chunk);
            count++;
            if (count >= groups)
            {
                break;
            }
        }

        return builder.ToString();
    }

    public static string FormatToken(string token)
    {
        var text = token.ToLowerInvariant();
        var groups = new List<string>();
        for (var i = 0; i < text.Length; i += 4)
        {
            groups.Add(text.Substring(i, Math.Min(4, text.Length - i)));
        }

        return string.Join("-", groups);
    }

    public static string FormatCode(string digits) =>
        digits.Length == 6 ? $"{digits[..3]} {digits[3..]}" : digits;

    /// <summary>Bluetooth-style 6-digit confirmation derived from both public keys and the one-time token.</summary>
    public static string ConfirmationCode(byte[] pcPublicKeySpki, byte[] phonePublicKeySpki, string token)
    {
        var pc = Fingerprint(pcPublicKeySpki);
        var phone = Fingerprint(phonePublicKeySpki);
        var first = string.CompareOrdinal(pc, phone) <= 0 ? pc : phone;
        var second = string.CompareOrdinal(pc, phone) <= 0 ? phone : pc;

        if (!TryNormalizeToken(token, out var normalizedToken))
        {
            throw new ArgumentException("Pairing token must be 32 hex characters.", nameof(token));
        }

        var input = $"linkedit-pair-v2|{normalizedToken}|{first}|{second}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        var value = ((uint)hash[0] << 24) | ((uint)hash[1] << 16) | ((uint)hash[2] << 8) | hash[3];
        return (value % 1_000_000u).ToString("D6", CultureInfo.InvariantCulture);
    }

    public static bool TryNormalizeToken(string? raw, out string token)
    {
        var builder = new StringBuilder();
        foreach (var ch in raw ?? string.Empty)
        {
            if (ch is ' ' or '-' or '\t' or '\r' or '\n' or ':')
            {
                continue;
            }

            if (!Uri.IsHexDigit(ch))
            {
                token = string.Empty;
                return false;
            }

            builder.Append(char.ToLowerInvariant(ch));
        }

        if (builder.Length != TokenBytes * 2)
        {
            token = string.Empty;
            return false;
        }

        token = builder.ToString();
        return true;
    }

    public static string PairConfirmTranscript(
        string token,
        string codeDigits,
        string pcFingerprint,
        string phoneFingerprint) =>
        $"pair-confirm-v2|{token}|{codeDigits}|{pcFingerprint}|{phoneFingerprint}";

    public static string PairAcceptTranscript(
        string token,
        string codeDigits,
        string pcFingerprint,
        string phoneFingerprint) =>
        $"pair-accept-v2|{token}|{codeDigits}|{pcFingerprint}|{phoneFingerprint}";

    public static string SessionHelloTranscript(
        string deviceId,
        string nonce,
        string ephPublicKey,
        int protocolVersion,
        string appVersion) =>
        $"session-hello-v2|{deviceId}|{nonce}|{ephPublicKey}|{protocolVersion}|{appVersion}";

    public static string NormalizeGranted(IEnumerable<string> permissions)
    {
        return string.Join(
            ",",
            permissions
                .Select(p => p.Trim().ToLowerInvariant())
                .Where(p => p.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal));
    }

    public static string SessionAcceptTranscript(
        string deviceId,
        string phoneNonce,
        string pcNonce,
        string phoneEphPublicKey,
        string pcEphPublicKey,
        int protocolVersion,
        IEnumerable<string> grantedPermissions) =>
        $"session-accept-v2|{deviceId}|{phoneNonce}|{pcNonce}|{phoneEphPublicKey}|{pcEphPublicKey}|{protocolVersion}|{NormalizeGranted(grantedPermissions)}";

    public static string SessionKeyTranscript(
        string deviceId,
        string phoneNonce,
        string pcNonce,
        string phoneEphPublicKey,
        string pcEphPublicKey,
        int protocolVersion,
        IEnumerable<string> grantedPermissions) =>
        $"session-v2|{deviceId}|{phoneNonce}|{pcNonce}|{phoneEphPublicKey}|{pcEphPublicKey}|{protocolVersion}|{NormalizeGranted(grantedPermissions)}";

    public static byte[] TranscriptDigest(string transcript) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(transcript));

    public static byte[] DeriveSessionKey(byte[] sharedSecret, string sessionTranscript) =>
        HMACSHA256.HashData(sharedSecret, TranscriptDigest(sessionTranscript));

    public static bool ValidateEcPublicKey(byte[] publicKeySpki)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKeySpki, out _);
            if (key.KeySize != 256)
            {
                return false;
            }

            var curve = key.ExportParameters(false).Curve.Oid?.Value;
            return curve is null || string.Equals(curve, P256Oid, StringComparison.OrdinalIgnoreCase);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static bool VerifySignature(byte[] publicKeySpki, byte[] data, string signatureBase64)
    {
        try
        {
            var signature = Convert.FromBase64String(signatureBase64);
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKeySpki, out _);
            return key.VerifyData(
                data,
                signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// P-256 ECDH shared secret hashed with SHA-256. Both platforms do the same:
    /// the raw agreement value (the x coordinate) is hashed once, so the result
    /// does not depend on a platform KDF.
    /// </summary>
    public static byte[] DeriveEcdhSecret(ECDiffieHellman own, byte[] otherPublicKeySpki)
    {
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(otherPublicKeySpki, out _);
        var raw = own.DeriveRawSecretAgreement(other.PublicKey);
        return SHA256.HashData(raw);
    }

    public static string CreateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(TokenBytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static byte[] RandomBytes(int count) => RandomNumberGenerator.GetBytes(count);

    public static string RandomBase64(int count) => Convert.ToBase64String(RandomBytes(count));

    public static (string Iv, string Data) AesGcmEncrypt(
        byte[] key,
        byte[] nonce,
        byte[] plaintext,
        byte[] associatedData)
    {
        if (key.Length != AesKeyBytes || nonce.Length != GcmNonceBytes)
        {
            throw new ArgumentException("Invalid AES-GCM key or nonce length.");
        }

        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[GcmTagBytes];
        using var aes = new AesGcm(key, GcmTagBytes);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);

        var data = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, data, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, data, ciphertext.Length, tag.Length);
        return (Convert.ToBase64String(nonce), Convert.ToBase64String(data));
    }

    public static byte[] AesGcmDecrypt(
        byte[] key,
        string ivBase64,
        string dataBase64,
        byte[] associatedData)
    {
        if (key.Length != AesKeyBytes)
        {
            throw new CryptographicException("Invalid AES-GCM key length.");
        }

        var nonce = Convert.FromBase64String(ivBase64);
        var data = Convert.FromBase64String(dataBase64);
        if (nonce.Length != GcmNonceBytes || data.Length < GcmTagBytes)
        {
            throw new CryptographicException("Invalid AES-GCM payload.");
        }

        var ciphertext = data[..^GcmTagBytes];
        var tag = data[^GcmTagBytes..];
        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(key, GcmTagBytes);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
        return plaintext;
    }

    public static string Base64UrlEncode(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool TryBase64UrlDecode(string? text, out byte[] bytes)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                bytes = [];
                return false;
            }

            var padded = text.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + ((4 - padded.Length % 4) % 4), '=');
            bytes = Convert.FromBase64String(padded);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    public static bool FixedTimeEquals(string left, string right)
    {
        var a = Encoding.UTF8.GetBytes(left);
        var b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
