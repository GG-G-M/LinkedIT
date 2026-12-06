namespace LinkedIT.Core;

/// <summary>
/// Wire-protocol constants. The protocol version is versioned separately from
/// the app version so that an older client can still connect when the format
/// has not changed.
/// </summary>
public static class ProtocolInfo
{
    /// <summary>Current wire-format version.</summary>
    public const int Version = 1;

    /// <summary>Human-facing app version. Keep in sync with the project file.</summary>
    public const string AppVersion = "0.1.0";
}
