using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LinkedIT.Core.Trust;

/// <summary>A host address offered in the pairing code (where the phone should connect).</summary>
public sealed record PairingHost(string Host, string Label);

/// <summary>
/// Owns the PC's local trust state for the whole app run: the DPAPI-protected
/// identity, the trusted-device store, and the TCP listener that handles
/// QR pairing and authenticated sessions.
/// </summary>
public sealed class TrustService : IDisposable
{
    public const int DefaultPort = ProtocolInfo.PairingPort;

    private bool _disposed;

    public TrustService(string? dataDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LinkedIT")
            : dataDirectory;
        Directory.CreateDirectory(DataDirectory);

        Identity = DeviceIdentity.LoadOrCreate(Path.Combine(DataDirectory, "identity.json"));
        Store = new TrustStore(Path.Combine(DataDirectory, "devices.json"));
        Server = new PairingServer(Identity, Store, DefaultPort);

        try
        {
            Server.Start();
        }
        catch (SocketException ex)
        {
            ListenerError = ex.Message;
        }
    }

    public string DataDirectory { get; }

    public DeviceIdentity Identity { get; }

    public TrustStore Store { get; }

    public PairingServer Server { get; }

    /// <summary>Set when the listener could not start; the rest of the app keeps working.</summary>
    public string? ListenerError { get; }

    public bool IsListening => ListenerError is null && Server.IsRunning;

    public static IReadOnlyList<PairingHost> DiscoverHosts()
    {
        var hosts = new List<PairingHost>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string host, string label)
        {
            if (seen.Add(host))
            {
                hosts.Add(new PairingHost(host, label));
            }
        }

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                try
                {
                    foreach (var address in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (address.Address.AddressFamily != AddressFamily.InterNetwork ||
                            IPAddress.IsLoopback(address.Address) ||
                            address.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var kind = nic.NetworkInterfaceType switch
                        {
                            NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet => "Ethernet",
                            _ => "LAN"
                        };
                        var name = string.IsNullOrWhiteSpace(nic.Name) ? kind : $"{kind} · {nic.Name}";
                        Add(address.Address.ToString(), name);
                    }
                }
                catch (NetworkInformationException)
                {
                    // A vanished adapter must not hide the others.
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Fall through to the always-available addresses.
        }

        Add("10.0.2.2", "Android emulator → this PC");
        Add("127.0.0.1", "This PC only");
        return hosts;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            Server.Dispose();
        }
        finally
        {
            Identity.Dispose();
        }
    }
}
