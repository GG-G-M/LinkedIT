using LinkedIT.Core;

namespace LinkedIT.Core.Tests;

public sealed class NavigationHistoryTests
{
    [Fact]
    public void Back_pops_locations_in_reverse_order()
    {
        var history = new NavigationHistory();
        history.Push("This PC");
        history.Push(@"C:\Users");

        Assert.True(history.CanGoBack);
        Assert.True(history.TryGoBack(out var first));
        Assert.Equal(@"C:\Users", first);
        Assert.True(history.TryGoBack(out var second));
        Assert.Equal("This PC", second);
        Assert.False(history.CanGoBack);
        Assert.False(history.TryGoBack(out _));
    }

    [Fact]
    public void Consecutive_duplicates_and_blanks_are_ignored()
    {
        var history = new NavigationHistory();
        history.Push(@"C:\");
        history.Push(@"C:\");
        history.Push(" ");
        history.Push(null);

        Assert.Equal(1, history.Count);
    }

    [Fact]
    public void Depth_is_capped_to_the_oldest_entries()
    {
        var history = new NavigationHistory();
        for (var i = 0; i < NavigationHistory.MaxDepth + 10; i++)
        {
            history.Push($"/folder/{i}");
        }

        Assert.Equal(NavigationHistory.MaxDepth, history.Count);

        var popped = new List<string>();
        while (history.TryGoBack(out var location))
        {
            popped.Add(location);
        }

        Assert.Equal($"/folder/{NavigationHistory.MaxDepth + 9}", popped[0]);
        Assert.DoesNotContain("/folder/0", popped);
    }
}

public sealed class DriveCatalogTests
{
    [Theory]
    [InlineData("Windows", @"C:\", "Fixed", "Windows (C:)")]
    [InlineData(null, @"C:\", "Fixed", "Local Disk (C:)")]
    [InlineData("", @"D:\", "Fixed", "Local Disk (D:)")]
    [InlineData("USB STICK", @"E:\", "Removable", "USB STICK (E:)")]
    [InlineData(null, @"E:\", "Removable", "Removable Disk (E:)")]
    [InlineData("share", @"Z:\", "Network", "share (Z:)")]
    public void Format_name_uses_label_letter_and_type(string? label, string root, string type, string expected)
    {
        Assert.Equal(expected, DriveCatalog.FormatName(label, root, type));
    }

    [Fact]
    public void Format_space_shows_free_of_total_and_not_ready()
    {
        const long total = 475L * 1024 * 1024 * 1024;
        const long free = 66L * 1024 * 1024 * 1024;

        Assert.Equal("66 GB free of 475 GB", DriveCatalog.FormatSpace(free, total));
        Assert.Equal("Not ready", DriveCatalog.FormatSpace(0, 0));
    }

    [Fact]
    public void Format_letter_strips_trailing_slash()
    {
        Assert.Equal("C:", DriveCatalog.FormatLetter(@"C:\"));
        Assert.Equal("D:", DriveCatalog.FormatLetter("D:/"));
    }

    [Fact]
    public void Lists_the_system_drive_ready_with_free_and_total_space()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var drives = DriveCatalog.ListDrives();

        Assert.NotEmpty(drives);
        Assert.All(drives, drive =>
        {
            Assert.EndsWith(":", drive.Letter);
            Assert.EndsWith(@"\", drive.RootPath);
            Assert.False(string.IsNullOrWhiteSpace(drive.Name));
            Assert.False(string.IsNullOrWhiteSpace(drive.Detail));
        });
        Assert.Contains(drives, drive => drive.IsReady && !drive.Detail.Equals("Not ready", StringComparison.Ordinal));
    }
}

public sealed class ClipboardStoreTests
{
    private static readonly DateTime T0 = new(2026, 12, 31, 10, 0, 0, DateTimeKind.Local);

    [Fact]
    public void Empty_text_is_ignored()
    {
        var store = new ClipboardStore();

        Assert.Equal(ClipboardRecordResult.Ignored, store.Record("", "PC", T0, out _));
        Assert.Equal(ClipboardRecordResult.Ignored, store.Record("   ", "PC", T0, out _));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Consecutive_duplicate_is_skipped()
    {
        var store = new ClipboardStore();
        Assert.Equal(ClipboardRecordResult.Added, store.Record("hello", "PC", T0, out _));
        Assert.Equal(ClipboardRecordResult.Duplicate, store.Record("hello", "PC", T0.AddSeconds(1), out _));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void Own_write_is_not_captured_again()
    {
        var store = new ClipboardStore();
        store.NoteOwnWrite("from linkedit");

        Assert.Equal(ClipboardRecordResult.Duplicate, store.Record("from linkedit", "PC", T0, out _));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Echo_from_the_other_side_does_not_loop()
    {
        var store = new ClipboardStore();

        // PC copies text -> push to phone -> phone bridge reports the same text back.
        Assert.Equal(ClipboardRecordResult.Added, store.Record("one", "PC", T0, out _));
        Assert.Equal(ClipboardRecordResult.Duplicate, store.Record("one", "PHONE", T0.AddSeconds(1), out _));

        // Phone copies text -> pulled to PC -> Windows listener fires for the same text.
        Assert.Equal(ClipboardRecordResult.Added, store.Record("two", "PHONE", T0.AddSeconds(2), out _));
        Assert.Equal(ClipboardRecordResult.Duplicate, store.Record("two", "PC", T0.AddSeconds(3), out _));

        Assert.Equal(2, store.Count);
    }

    [Fact]
    public void Recording_an_older_text_again_moves_it_to_the_top_without_duplicating()
    {
        var store = new ClipboardStore();
        store.Record("a", "PC", T0, out _);
        store.Record("b", "PC", T0.AddSeconds(1), out _);

        var result = store.Record("a", "PHONE", T0.AddSeconds(2), out var entry);

        Assert.Equal(ClipboardRecordResult.Added, result);
        Assert.NotNull(entry);
        Assert.Equal("a", entry!.Text);
        Assert.Equal("PHONE", entry.Source);
        Assert.Equal(2, store.Count);
        Assert.Equal("a", store.Entries[0].Text);
    }

    [Fact]
    public void Pin_survives_clear_and_delete_removes_one_entry()
    {
        var store = new ClipboardStore();
        store.Record("keep", "PC", T0, out var keep);
        store.Record("drop", "PC", T0.AddSeconds(1), out var drop);
        store.Record("gone", "PHONE", T0.AddSeconds(2), out _);

        Assert.True(store.TogglePin(keep!.Id));
        Assert.True(store.Entries.Single(e => e.Id == keep.Id).Pinned);

        Assert.Equal(2, store.ClearUnpinned());
        Assert.Equal(1, store.Count);
        Assert.Equal("keep", store.Entries[0].Text);

        Assert.True(store.Remove(keep.Id));
        Assert.Equal(0, store.Count);
        Assert.False(store.Remove(drop!.Id));
    }

    [Fact]
    public void History_is_trimmed_but_pinned_entries_are_kept()
    {
        var store = new ClipboardStore();
        store.Record("pinned", "PC", T0, out var pinned);
        Assert.True(store.TogglePin(pinned!.Id));

        for (var i = 0; i < ClipboardStore.MaxEntries + 25; i++)
        {
            store.Record($"clip-{i}", "PC", T0.AddSeconds(i + 1), out _);
        }

        Assert.Equal(ClipboardStore.MaxEntries, store.Count);
        Assert.Contains(store.Entries, e => e.Text == "pinned" && e.Pinned);
        Assert.DoesNotContain(store.Entries, e => e.Text == "clip-0");
    }
}
