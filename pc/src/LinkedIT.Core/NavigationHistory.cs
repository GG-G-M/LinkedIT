namespace LinkedIT.Core;

/// <summary>
/// Back-navigation history for one browser pane (PC or phone). The stack holds
/// the locations that were left behind; going back pops the most recent one.
/// </summary>
public sealed class NavigationHistory
{
    public const int MaxDepth = 64;

    private readonly List<string> _entries = [];

    public int Count => _entries.Count;

    public bool CanGoBack => _entries.Count > 0;

    /// <summary>Records the location that is being left. Consecutive duplicates are ignored.</summary>
    public void Push(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return;
        }

        if (_entries.Count > 0 &&
            string.Equals(_entries[^1], location, StringComparison.Ordinal))
        {
            return;
        }

        _entries.Add(location);
        if (_entries.Count > MaxDepth)
        {
            _entries.RemoveAt(0);
        }
    }

    /// <summary>Pops the previous location, if there is one.</summary>
    public bool TryGoBack(out string location)
    {
        if (_entries.Count == 0)
        {
            location = string.Empty;
            return false;
        }

        location = _entries[^1];
        _entries.RemoveAt(_entries.Count - 1);
        return true;
    }

    public void Clear() => _entries.Clear();
}
