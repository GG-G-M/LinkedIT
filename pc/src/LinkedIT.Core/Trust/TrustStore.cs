using System.Text;
using System.Text.Json;

namespace LinkedIT.Core.Trust;

/// <summary>One phone that the PC has paired and still trusts.</summary>
public sealed class TrustedDevice
{
    public string DeviceId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public string Platform { get; set; } = string.Empty;

    public string PublicKey { get; set; } = string.Empty;

    public string Fingerprint { get; set; } = string.Empty;

    public DateTimeOffset PairedAt { get; set; }

    public DateTimeOffset? LastSeenAt { get; set; }

    public List<string> Permissions { get; set; } = [];

    public bool HasPermission(string permission) =>
        Permissions.Contains(permission, StringComparer.OrdinalIgnoreCase);

    public TrustedDevice Clone() => new()
    {
        DeviceId = DeviceId,
        Name = Name,
        Model = Model,
        Platform = Platform,
        PublicKey = PublicKey,
        Fingerprint = Fingerprint,
        PairedAt = PairedAt,
        LastSeenAt = LastSeenAt,
        Permissions = [.. Permissions]
    };
}

/// <summary>
/// Local trusted-phone store. No account and no server: one JSON file in the
/// user's profile, written atomically on every change.
/// </summary>
public sealed class TrustStore
{
    public static readonly IReadOnlyList<string> DefaultPermissions = ["files", "clipboard"];
    public static readonly IReadOnlyList<string> KnownPermissions = ["files", "clipboard"];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<TrustedDevice> _devices = [];
    private bool _loaded;

    public TrustStore(string path)
    {
        _path = path;
    }

    public string Path => _path;

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            var dto = JsonSerializer.Deserialize<StoreDto>(
                File.ReadAllText(_path, Encoding.UTF8),
                JsonOptions);
            if (dto?.Devices is null)
            {
                return;
            }

            foreach (var device in dto.Devices)
            {
                if (device is null ||
                    string.IsNullOrWhiteSpace(device.DeviceId) ||
                    string.IsNullOrWhiteSpace(device.PublicKey))
                {
                    continue;
                }

                device.Name = string.IsNullOrWhiteSpace(device.Name) ? "Phone" : device.Name.Trim();
                device.Permissions = (device.Permissions ?? [])
                    .Where(IsKnownPermission)
                    .Select(p => p.ToLowerInvariant())
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .ToList();
                _devices.RemoveAll(d => string.Equals(d.DeviceId, device.DeviceId, StringComparison.Ordinal));
                _devices.Add(device);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // A damaged store must not crash the app; treat it as empty and let
            // the next write replace it.
            _devices.Clear();
        }
    }

    private static bool IsKnownPermission(string? permission) =>
        !string.IsNullOrWhiteSpace(permission) &&
        KnownPermissions.Contains(permission.Trim(), StringComparer.OrdinalIgnoreCase);

    private void SaveLocked()
    {
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var dto = new StoreDto { Devices = _devices.Select(d => d.Clone()).ToList() };
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(dto, JsonOptions), new UTF8Encoding(false));
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }

        File.Move(temp, _path);
    }

    public IReadOnlyList<TrustedDevice> GetAll()
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _devices
                .OrderByDescending(d => d.LastSeenAt ?? d.PairedAt)
                .Select(d => d.Clone())
                .ToList();
        }
    }

    public TrustedDevice? Find(string deviceId)
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _devices
                .FirstOrDefault(d => string.Equals(d.DeviceId, deviceId, StringComparison.Ordinal))
                ?.Clone();
        }
    }

    /// <summary>
    /// Adds a newly paired phone or refreshes a re-paired one. Existing
    /// permissions survive a re-pair, so a revoke is not silently undone.
    /// </summary>
    public TrustedDevice Upsert(
        string deviceId,
        string name,
        string model,
        string platform,
        string publicKeyBase64,
        string fingerprint,
        DateTimeOffset pairedAt,
        IEnumerable<string>? defaultPermissions = null)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var existing = _devices.FirstOrDefault(d =>
                string.Equals(d.DeviceId, deviceId, StringComparison.Ordinal));
            var permissions = existing is not null
                ? existing.Permissions.ToList()
                : (defaultPermissions ?? DefaultPermissions)
                    .Where(IsKnownPermission)
                    .Select(p => p.ToLowerInvariant())
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .ToList();

            var device = existing ?? new TrustedDevice { DeviceId = deviceId };
            device.Name = string.IsNullOrWhiteSpace(name) ? "Phone" : name.Trim();
            device.Model = model.Trim();
            device.Platform = platform.Trim();
            device.PublicKey = publicKeyBase64;
            device.Fingerprint = fingerprint.ToLowerInvariant();
            device.PairedAt = pairedAt;
            device.Permissions = permissions;

            if (existing is null)
            {
                _devices.Add(device);
            }

            SaveLocked();
            return device.Clone();
        }
    }

    public bool Remove(string deviceId)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var removed = _devices.RemoveAll(d =>
                string.Equals(d.DeviceId, deviceId, StringComparison.Ordinal)) > 0;
            if (removed)
            {
                SaveLocked();
            }

            return removed;
        }
    }

    public bool SetPermission(string deviceId, string permission, bool enabled)
    {
        if (!IsKnownPermission(permission))
        {
            return false;
        }

        lock (_gate)
        {
            EnsureLoaded();
            var device = _devices.FirstOrDefault(d =>
                string.Equals(d.DeviceId, deviceId, StringComparison.Ordinal));
            if (device is null)
            {
                return false;
            }

            var normalized = permission.Trim().ToLowerInvariant();
            var has = device.Permissions.Contains(normalized, StringComparer.Ordinal);
            if (enabled == has)
            {
                return true;
            }

            if (enabled)
            {
                device.Permissions.Add(normalized);
            }
            else
            {
                device.Permissions.RemoveAll(p => string.Equals(p, normalized, StringComparison.Ordinal));
            }

            device.Permissions = device.Permissions
                .Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
            SaveLocked();
            return true;
        }
    }

    public TrustedDevice? Touch(string deviceId, DateTimeOffset when)
    {
        lock (_gate)
        {
            EnsureLoaded();
            var device = _devices.FirstOrDefault(d =>
                string.Equals(d.DeviceId, deviceId, StringComparison.Ordinal));
            if (device is null)
            {
                return null;
            }

            device.LastSeenAt = when;
            SaveLocked();
            return device.Clone();
        }
    }

    private sealed class StoreDto
    {
        public int Version { get; set; } = 1;
        public List<TrustedDevice>? Devices { get; set; } = [];
    }
}
