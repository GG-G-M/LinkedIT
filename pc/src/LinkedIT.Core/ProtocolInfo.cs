namespace LinkedIT.Core;

/// <summary>
/// Wire-protocol constants. The protocol version is versioned separately from
/// the app version so that an older client can still connect when the format
/// has not changed.
/// </summary>
public static class ProtocolInfo
{
    /// <summary>Current wire-format version (v2 adds authenticated pairing/session).</summary>
    public const int Version = 2;

    /// <summary>Human-facing app version. Keep in sync with the project file.</summary>
    public const string AppVersion = "0.5.0";

    /// <summary>Default TCP port for pairing and authenticated sessions.</summary>
    public const int PairingPort = 47321;

    /// <summary>How long a one-time QR pairing code stays valid.</summary>
    public static readonly TimeSpan PairingLifetime = TimeSpan.FromMinutes(2);
}
