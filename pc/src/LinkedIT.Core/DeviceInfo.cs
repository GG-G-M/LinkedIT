namespace LinkedIT.Core;

/// <summary>What adb reports about one connected device.</summary>
public sealed record DeviceInfo(
    string Serial,
    string State,
    string? Model = null,
    string? Product = null,
    string? Transport = null)
{
    public bool IsOnline =>
        string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Model) ? Serial : $"{Model} ({Serial})";
}
