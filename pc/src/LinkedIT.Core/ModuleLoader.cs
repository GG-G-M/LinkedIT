using System.Text.Json;

namespace LinkedIT.Core;

/// <summary>Outcome of trying to load one module folder.</summary>
public sealed record ModuleLoadResult(string Path, ModuleManifest? Manifest, string? Error)
{
    public bool IsValid => Manifest is not null && Error is null;
}

/// <summary>
/// Discovers module folders, reads each <c>manifest.json</c>, and validates it
/// against the host's API version. It does not start anything — that is the
/// process host's job, added when the first real module exists.
/// </summary>
public sealed class ModuleLoader
{
    /// <summary>The capability-bus API version this host speaks.</summary>
    public const int HostApiVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>Scans the subdirectories of <paramref name="modulesRoot"/> for manifests.</summary>
    public IReadOnlyList<ModuleLoadResult> Discover(string modulesRoot)
    {
        if (string.IsNullOrWhiteSpace(modulesRoot) || !Directory.Exists(modulesRoot))
        {
            return [];
        }

        var results = new List<ModuleLoadResult>();

        foreach (var directory in Directory.EnumerateDirectories(modulesRoot))
        {
            results.Add(LoadOne(directory));
        }

        return results;
    }

    private static ModuleLoadResult LoadOne(string directory)
    {
        var manifestPath = Path.Combine(directory, "manifest.json");

        if (!File.Exists(manifestPath))
        {
            return new ModuleLoadResult(directory, null, "manifest.json not found");
        }

        try
        {
            var json = File.ReadAllText(manifestPath);
            var dto = JsonSerializer.Deserialize<ManifestDto>(json, JsonOptions);

            if (dto is null)
            {
                return new ModuleLoadResult(directory, null, "manifest is empty");
            }

            var manifest = new ModuleManifest(
                Id: dto.Id ?? string.Empty,
                Name: dto.Name ?? string.Empty,
                ApiVersion: dto.ApiVersion,
                Requires: dto.Requires ?? [],
                Provides: dto.Provides ?? [],
                Entry: dto.Entry ?? string.Empty,
                Sha256: dto.Sha256);

            var error = Validate(manifest);
            return new ModuleLoadResult(directory, error is null ? manifest : null, error);
        }
        catch (JsonException ex)
        {
            return new ModuleLoadResult(directory, null, $"invalid JSON: {ex.Message}");
        }
        catch (IOException ex)
        {
            return new ModuleLoadResult(directory, null, ex.Message);
        }
    }

    private static string? Validate(ModuleManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest.Id))
        {
            return "id is required";
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
        {
            return "name is required";
        }

        if (manifest.ApiVersion != HostApiVersion)
        {
            return $"apiVersion {manifest.ApiVersion} does not match host {HostApiVersion}";
        }

        if (string.IsNullOrWhiteSpace(manifest.Entry))
        {
            return "entry is required";
        }

        return null;
    }

    private sealed class ManifestDto
    {
        public string? Id { get; init; }
        public string? Name { get; init; }
        public int ApiVersion { get; init; }
        public string[]? Requires { get; init; }
        public string[]? Provides { get; init; }
        public string? Entry { get; init; }
        public string? Sha256 { get; init; }
    }
}
