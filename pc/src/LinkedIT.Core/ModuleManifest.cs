namespace LinkedIT.Core;

/// <summary>
/// A module's declaration of what it needs and what it adds. Mirrors
/// protocol/schema/module-manifest.schema.json.
/// </summary>
public sealed record ModuleManifest(
    string Id,
    string Name,
    int ApiVersion,
    IReadOnlyList<string> Requires,
    IReadOnlyList<string> Provides,
    string Entry,
    string? Sha256 = null);
