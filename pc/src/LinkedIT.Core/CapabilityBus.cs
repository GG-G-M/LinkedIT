namespace LinkedIT.Core;

/// <summary>Something that can serve one or more capabilities.</summary>
public interface ICapabilityProvider
{
    IEnumerable<string> Provides { get; }
}

/// <summary>
/// The registry that lets modules ask for a capability without knowing which
/// device or module supplies it.
/// </summary>
public sealed class CapabilityBus
{
    private readonly Dictionary<string, List<ICapabilityProvider>> _providers =
        new(StringComparer.OrdinalIgnoreCase);

    public void Register(ICapabilityProvider provider)
    {
        foreach (var capability in provider.Provides)
        {
            if (!_providers.TryGetValue(capability, out var list))
            {
                list = [];
                _providers[capability] = list;
            }

            if (!list.Contains(provider))
            {
                list.Add(provider);
            }
        }
    }

    public bool Has(string capability) => _providers.ContainsKey(capability);

    public IReadOnlyList<ICapabilityProvider> Resolve(string capability) =>
        _providers.TryGetValue(capability, out var list)
            ? list
            : Array.Empty<ICapabilityProvider>();
}
