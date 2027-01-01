namespace LinkedIT.Core;

/// <summary>One captured clipboard text in LinkedIT's own history.</summary>
public sealed record ClipboardEntry(Guid Id, string Text, string Source, DateTime CapturedAt, bool Pinned);

public enum ClipboardRecordResult
{
    /// <summary>New text (or an existing match moved to the top).</summary>
    Added,

    /// <summary>Same text as the previous capture: an echo, a repeat, or LinkedIT's own write.</summary>
    Duplicate,

    /// <summary>Empty or whitespace text.</summary>
    Ignored
}

/// <summary>
/// In-memory clipboard ledger. It deduplicates consecutive identical copies,
/// suppresses echoes of LinkedIT's own clipboard writes (so PC and phone never
/// bounce a value back and forth), and keeps a bounded history where pinned
/// entries survive trimming.
/// </summary>
public sealed class ClipboardStore
{
    public const int MaxEntries = 200;
    public const string SourcePc = "PC";
    public const string SourcePhone = "PHONE";

    private readonly List<ClipboardEntry> _entries = [];
    private readonly object _gate = new();
    private string? _lastText;

    public IReadOnlyList<ClipboardEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public string? LastText
    {
        get
        {
            lock (_gate)
            {
                return _lastText;
            }
        }
    }

    /// <summary>
    /// Remembers text that LinkedIT itself placed on a clipboard. The next
    /// change notification carrying that same text is treated as an echo.
    /// </summary>
    public void NoteOwnWrite(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        lock (_gate)
        {
            _lastText = text;
        }
    }

    /// <summary>
    /// Records a copied text. Returns <see cref="ClipboardRecordResult.Added"/>
    /// only when the text is new; an identical previous capture returns
    /// <see cref="ClipboardRecordResult.Duplicate"/>.
    /// </summary>
    public ClipboardRecordResult Record(
        string? text,
        string source,
        DateTime capturedAt,
        out ClipboardEntry? entry)
    {
        entry = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            return ClipboardRecordResult.Ignored;
        }

        lock (_gate)
        {
            if (string.Equals(text, _lastText, StringComparison.Ordinal))
            {
                return ClipboardRecordResult.Duplicate;
            }

            _lastText = text;

            var existingIndex = _entries.FindIndex(item =>
                string.Equals(item.Text, text, StringComparison.Ordinal));
            if (existingIndex >= 0)
            {
                var existing = _entries[existingIndex];
                _entries.RemoveAt(existingIndex);
                var moved = existing with { CapturedAt = capturedAt, Source = source };
                _entries.Insert(0, moved);
                Trim();
                entry = moved;
                return ClipboardRecordResult.Added;
            }

            var added = new ClipboardEntry(Guid.NewGuid(), text, source, capturedAt, Pinned: false);
            _entries.Insert(0, added);
            Trim();
            entry = added;
            return ClipboardRecordResult.Added;
        }
    }

    public bool TogglePin(Guid id)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(item => item.Id == id);
            if (index < 0)
            {
                return false;
            }

            _entries[index] = _entries[index] with { Pinned = !_entries[index].Pinned };
            return true;
        }
    }

    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(item => item.Id == id);
            if (index < 0)
            {
                return false;
            }

            _entries.RemoveAt(index);
            return true;
        }
    }

    /// <summary>Removes every unpinned entry; pinned entries stay. Returns how many were removed.</summary>
    public int ClearUnpinned()
    {
        lock (_gate)
        {
            var removed = _entries.RemoveAll(item => !item.Pinned);
            return removed;
        }
    }

    private void Trim()
    {
        while (_entries.Count > MaxEntries)
        {
            var index = _entries.FindLastIndex(item => !item.Pinned);
            if (index < 0)
            {
                break;
            }

            _entries.RemoveAt(index);
        }
    }
}
