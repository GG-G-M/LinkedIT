using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LinkedIT.App.ViewModels;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListView = System.Windows.Controls.ListView;
using ListViewItem = System.Windows.Controls.ListViewItem;
using MenuItem = System.Windows.Controls.MenuItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace LinkedIT.App;

public partial class MainWindow : Window
{
    private const string PcEntryFormat = "LinkedIT.PcEntries";
    private const string PhoneEntryFormat = "LinkedIT.PhoneEntries";

    private static readonly Brush DropIdleBorder = Frozen(Color.FromRgb(0x0B, 0x1F, 0x3A));
    private static readonly Brush DropIdleBackground = Frozen(Color.FromRgb(0xFB, 0xF8, 0xF1));
    private static readonly Brush DropActiveBorder = Frozen(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush DropActiveBackground = Frozen(Color.FromRgb(0xD7, 0xF1, 0xFC));

    private Point _pcDragOrigin;
    private Point _phoneDragOrigin;
    private bool _pcDragArmed;
    private bool _phoneDragArmed;
    private ClipboardMonitor? _clipboardMonitor;
    private SettingsWindow? _settingsWindow;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }

    private FilesViewModel? FilesVm => (DataContext as MainViewModel)?.Files;

    private ClipboardViewModel? ClipboardVm => (DataContext as MainViewModel)?.Clipboard;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _clipboardMonitor = new ClipboardMonitor(this);
        _clipboardMonitor.ClipboardChanged += OnClipboardChanged;

        if (DataContext is MainViewModel vm &&
            ClipboardIo.TryGetText(out var current) &&
            current.Length > 0)
        {
            // What was already on the clipboard before LinkedIT started is not a new copy.
            vm.Clipboard.SeedInitialClipboard(current);
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow
            {
                Owner = this,
                DataContext = vm.Settings
            };
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void OnClipboardChanged()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (DataContext is MainViewModel vm &&
                ClipboardIo.TryGetText(out var text) &&
                text.Length > 0)
            {
                vm.Clipboard.OnPcClipboardChanged(text);
            }
        }));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window hides it to the tray; only Exit really quits.
        if (!App.IsExiting)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _clipboardMonitor?.Dispose();
        _clipboardMonitor = null;
        (DataContext as IDisposable)?.Dispose();
        base.OnClosed(e);
    }

    // ---------- PC pane ----------

    private void PcList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        FilesVm?.SetSelection(FilesPane.Pc, PcList.SelectedItems.OfType<FileEntry>().ToList());
    }

    private void PcList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        FilesVm?.SetActivePane(FilesPane.Pc);
        _pcDragArmed = FindItem(PcList, e.OriginalSource as DependencyObject) is not null;
        _pcDragOrigin = e.GetPosition(null);
    }

    private void PcList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pcDragArmed || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var position = e.GetPosition(null);
        if (Math.Abs(position.X - _pcDragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(position.Y - _pcDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _pcDragArmed = false;
        var entries = PcList.SelectedItems.OfType<FileEntry>().ToArray();
        if (entries.Length == 0)
        {
            return;
        }

        var data = new DataObject();
        data.SetData(PcEntryFormat, entries);
        data.SetData(
            DataFormats.FileDrop,
            entries.Where(entry => !entry.IsDrive).Select(entry => entry.Path).ToArray());

        try
        {
            DragDrop.DoDragDrop(PcList, data, DragDropEffects.Copy);
        }
        catch (InvalidOperationException)
        {
            // The drag was cancelled or the window closed.
        }
        finally
        {
            ClearDropState();
        }
    }

    private void PcList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _pcDragArmed = false;

    private void PcList_LostMouseCapture(object sender, MouseEventArgs e) => _pcDragArmed = false;

    private void PcList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindItem(PcList, e.OriginalSource as DependencyObject) is null ||
            PcList.SelectedItem is not FileEntry entry ||
            FilesVm is not { } files)
        {
            return;
        }

        // Left double-click only: right-click double-click should not open anything.
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        e.Handled = true;
        files.OpenLocalEntry(entry);
    }

    private void PcList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        FilesVm?.SetActivePane(FilesPane.Pc);

        var item = FindItem(PcList, e.OriginalSource as DependencyObject);
        if (item is null)
        {
            PcList.SelectedItems.Clear();
            return;
        }

        if (!item.IsSelected)
        {
            PcList.SelectedItems.Clear();
            item.IsSelected = true;
        }

        item.Focus();
    }

    private void PcList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (PcList.ContextMenu is not { } menu)
        {
            return;
        }

        var hasSelection = PcList.SelectedItems.Count > 0;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (!Equals(item.Header, "Refresh"))
            {
                item.IsEnabled = hasSelection;
            }
        }
    }

    private void PcPathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || FilesVm is not { } files)
        {
            return;
        }

        files.LoadPc(files.PcPathInput);
        e.Handled = true;
    }

    private void PcPane_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(PhoneEntryFormat))
        {
            e.Effects = DragDropEffects.Copy;
            UpdateDropVisuals(FilesPane.Pc);
            var entries = e.Data.GetData(PhoneEntryFormat) as FileEntry[];
            ShowGhost($"← PULL TO PC · {GhostLabel(entries)}", e);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            SetPaneDropState(PcPane, false);
            PcDropHint.Visibility = Visibility.Collapsed;
            HideGhost();
        }

        e.Handled = true;
    }

    private void PcPane_DragLeave(object sender, DragEventArgs e)
    {
        SetPaneDropState(PcPane, false);
        PcDropHint.Visibility = Visibility.Collapsed;
    }

    private async void PcPane_Drop(object sender, DragEventArgs e)
    {
        ClearDropState();

        if (e.Data.GetData(PhoneEntryFormat) is FileEntry[] entries &&
            entries.Length > 0 &&
            FilesVm is { } files)
        {
            e.Handled = true;
            await files.PullEntriesAsync(entries);
        }
    }

    // ---------- Phone pane ----------

    private void PhoneList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        FilesVm?.SetSelection(FilesPane.Phone, PhoneList.SelectedItems.OfType<FileEntry>().ToList());
    }

    private void PhoneList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        FilesVm?.SetActivePane(FilesPane.Phone);
        _phoneDragArmed = FindItem(PhoneList, e.OriginalSource as DependencyObject) is not null;
        _phoneDragOrigin = e.GetPosition(null);
    }

    private void PhoneList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_phoneDragArmed || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var position = e.GetPosition(null);
        if (Math.Abs(position.X - _phoneDragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(position.Y - _phoneDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _phoneDragArmed = false;
        var entries = PhoneList.SelectedItems.OfType<FileEntry>().ToArray();
        if (entries.Length == 0)
        {
            return;
        }

        var data = new DataObject();
        data.SetData(PhoneEntryFormat, entries);

        try
        {
            DragDrop.DoDragDrop(PhoneList, data, DragDropEffects.Copy);
        }
        catch (InvalidOperationException)
        {
            // The drag was cancelled or the window closed.
        }
        finally
        {
            ClearDropState();
        }
    }

    private void PhoneList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _phoneDragArmed = false;

    private void PhoneList_LostMouseCapture(object sender, MouseEventArgs e) => _phoneDragArmed = false;

    private async void PhoneList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindItem(PhoneList, e.OriginalSource as DependencyObject) is null ||
            PhoneList.SelectedItem is not FileEntry entry ||
            FilesVm is not { } files)
        {
            return;
        }

        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        e.Handled = true;
        await files.OpenPhoneEntryAsync(entry);
    }

    private void PhoneList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        FilesVm?.SetActivePane(FilesPane.Phone);

        var item = FindItem(PhoneList, e.OriginalSource as DependencyObject);
        if (item is null)
        {
            PhoneList.SelectedItems.Clear();
            return;
        }

        if (!item.IsSelected)
        {
            PhoneList.SelectedItems.Clear();
            item.IsSelected = true;
        }

        item.Focus();
    }

    private void PhoneList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (PhoneList.ContextMenu is not { } menu)
        {
            return;
        }

        var hasSelection = PhoneList.SelectedItems.Count > 0;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (!Equals(item.Header, "Refresh"))
            {
                item.IsEnabled = hasSelection;
            }
        }
    }

    private void PhonePathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || FilesVm is not { } files)
        {
            return;
        }

        e.Handled = true;
        _ = files.LoadPhoneAsync(files.PhonePathInput);
    }

    private void PhonePane_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(PcEntryFormat) || e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            UpdateDropVisuals(FilesPane.Phone);

            var label = e.Data.GetDataPresent(PcEntryFormat)
                ? GhostLabel(e.Data.GetData(PcEntryFormat) as FileEntry[])
                : GhostLabel(e.Data.GetData(DataFormats.FileDrop) as string[]);
            ShowGhost($"SEND TO PHONE → · {label}", e);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            SetPaneDropState(PhonePane, false);
            PhoneDropHint.Visibility = Visibility.Collapsed;
            HideGhost();
        }

        e.Handled = true;
    }

    private void PhonePane_DragLeave(object sender, DragEventArgs e)
    {
        SetPaneDropState(PhonePane, false);
        PhoneDropHint.Visibility = Visibility.Collapsed;
    }

    private async void PhonePane_Drop(object sender, DragEventArgs e)
    {
        ClearDropState();

        var paths = new List<string>();
        if (e.Data.GetData(PcEntryFormat) is FileEntry[] pcEntries)
        {
            paths.AddRange(pcEntries.Select(entry => entry.Path));
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped)
        {
            paths.AddRange(dropped);
        }

        if (paths.Count > 0 && FilesVm is { } files)
        {
            e.Handled = true;
            await files.SendLocalPathsAsync(paths);
        }
    }

    // ---------- Root drag overlay ----------

    private void Root_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (DragGhost.Visibility == Visibility.Visible)
        {
            PositionGhost(e.GetPosition(RootGrid));
        }
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        // Reached only when the cursor is over a gap, not over a pane.
        if (e.Handled)
        {
            return;
        }

        e.Effects = DragDropEffects.None;
        SetPaneDropState(PcPane, false);
        SetPaneDropState(PhonePane, false);
        PcDropHint.Visibility = Visibility.Collapsed;
        PhoneDropHint.Visibility = Visibility.Collapsed;
        e.Handled = true;
    }

    // ---------- Actions ----------

    private void PcMenuOpen_Click(object sender, RoutedEventArgs e)
    {
        if (FilesVm is not { } files || PcList.SelectedItem is not FileEntry entry)
        {
            return;
        }

        files.OpenLocalEntry(entry);
    }

    private async void SendSelected_Click(object sender, RoutedEventArgs e)
    {
        if (FilesVm is not { } files)
        {
            return;
        }

        var paths = PcList.SelectedItems.OfType<FileEntry>().Select(entry => entry.Path).ToList();
        await files.SendLocalPathsAsync(paths);
    }

    private void PcMenuCopyPath_Click(object sender, RoutedEventArgs e) => CopyPaths(
        PcList.SelectedItems.OfType<FileEntry>().Select(entry => entry.Path).ToList());

    private void PcMenuRefresh_Click(object sender, RoutedEventArgs e) =>
        FilesVm?.PcRefreshCommand.Execute(null);

    private async void PhoneMenuOpen_Click(object sender, RoutedEventArgs e)
    {
        if (FilesVm is not { } files || PhoneList.SelectedItem is not FileEntry entry)
        {
            return;
        }

        await files.OpenPhoneEntryAsync(entry);
    }

    private async void PullSelected_Click(object sender, RoutedEventArgs e)
    {
        if (FilesVm is not { } files)
        {
            return;
        }

        var entries = PhoneList.SelectedItems.OfType<FileEntry>().ToList();
        await files.PullEntriesAsync(entries);
    }

    private void PhoneMenuCopyPath_Click(object sender, RoutedEventArgs e) => CopyPaths(
        PhoneList.SelectedItems.OfType<FileEntry>().Select(entry => entry.Path).ToList());

    private void PhoneMenuRefresh_Click(object sender, RoutedEventArgs e) =>
        FilesVm?.PhoneRefreshCommand.Execute(null);

    private void CopyPaths(IReadOnlyList<string> paths)
    {
        if (FilesVm is not { } files)
        {
            return;
        }

        if (paths.Count == 0)
        {
            files.ReportStatus("Select an item first.");
            return;
        }

        var text = string.Join(Environment.NewLine, paths);
        files.ReportStatus(ClipboardIo.TrySetText(text)
            ? $"Copied {paths.Count} path{(paths.Count == 1 ? string.Empty : "s")} to the PC clipboard"
            : "Couldn't copy the path — the PC clipboard is busy. Try again.");
    }

    // ---------- Drag visuals ----------

    private void ShowGhost(string text, DragEventArgs e)
    {
        if (DragGhost.Visibility != Visibility.Visible)
        {
            DragGhost.Visibility = Visibility.Visible;
        }

        if (!string.Equals(DragGhostText.Text, text, StringComparison.Ordinal))
        {
            DragGhostText.Text = text;
        }

        PositionGhost(e.GetPosition(RootGrid));
    }

    private void PositionGhost(Point position)
    {
        Canvas.SetLeft(DragGhost, position.X + 14);
        Canvas.SetTop(DragGhost, position.Y + 10);
    }

    private void HideGhost()
    {
        DragGhost.Visibility = Visibility.Collapsed;
    }

    private void UpdateDropVisuals(FilesPane target)
    {
        var pcActive = target == FilesPane.Pc;
        var phoneActive = target == FilesPane.Phone;
        SetPaneDropState(PcPane, pcActive);
        SetPaneDropState(PhonePane, phoneActive);
        PcDropHint.Visibility = pcActive ? Visibility.Visible : Visibility.Collapsed;
        PhoneDropHint.Visibility = phoneActive ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearDropState()
    {
        SetPaneDropState(PcPane, false);
        SetPaneDropState(PhonePane, false);
        PcDropHint.Visibility = Visibility.Collapsed;
        PhoneDropHint.Visibility = Visibility.Collapsed;
        HideGhost();
    }

    private static void SetPaneDropState(Border pane, bool active)
    {
        if (active)
        {
            pane.BorderBrush = DropActiveBorder;
            pane.Background = DropActiveBackground;
        }
        else
        {
            // Clearing the local value lets the theme's dynamic brushes apply again.
            pane.ClearValue(Border.BorderBrushProperty);
            pane.ClearValue(Border.BackgroundProperty);
        }
    }

    private static string GhostLabel(FileEntry[]? entries)
    {
        if (entries is not { Length: > 0 })
        {
            return "item";
        }

        return entries.Length == 1 ? entries[0].Name : $"{entries.Length} items";
    }

    private static string GhostLabel(string[]? paths)
    {
        if (paths is not { Length: > 0 })
        {
            return "file";
        }

        if (paths.Length > 1)
        {
            return $"{paths.Length} items";
        }

        var path = paths[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(path);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private static ListViewItem? FindItem(ListView list, DependencyObject? source)
    {
        while (source is not null and not ListViewItem)
        {
            if (ReferenceEquals(source, list))
            {
                return null;
            }

            source = source is Visual
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return source as ListViewItem;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
