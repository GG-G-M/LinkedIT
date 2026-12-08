namespace LinkedIT.Core;

/// <summary>
/// Adapts a loaded module manifest into a capability provider so the bus can
/// answer "who can do this?" without knowing anything about the module.
/// </summary>
public sealed class ModuleCapabilityProvider(ModuleManifest manifest) : ICapabilityProvider
{
    public ModuleManifest Manifest { get; } = manifest;

    public IEnumerable<string> Provides => Manifest.Provides;
}
