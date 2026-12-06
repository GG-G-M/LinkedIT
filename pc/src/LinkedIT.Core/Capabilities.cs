namespace LinkedIT.Core;

/// <summary>
/// The capability vocabulary. Modules ask for one of these; the host wires it
/// to whichever device can serve it. Adding a capability here is the only way
/// a new stream becomes available to every module.
/// </summary>
public static class Capabilities
{
    public const string Screen = "screen";
    public const string Camera = "camera";
    public const string Mic = "mic";
    public const string Speaker = "speaker";
    public const string Input = "input";
    public const string Storage = "storage";
    public const string Clipboard = "clipboard";
    public const string Notifications = "notifications";
    public const string Sensors = "sensors";
    public const string Power = "power";

    public static readonly IReadOnlyList<string> All =
    [
        Screen, Camera, Mic, Speaker, Input, Storage,
        Clipboard, Notifications, Sensors, Power
    ];
}
