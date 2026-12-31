using System.ComponentModel;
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

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }

    private FilesViewModel? FilesVm => (DataContext as MainViewModel)?.Files;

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

    // ---------- PC pane ----------

    private void PcList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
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
        data.SetData(DataFormats.FileDrop, entries.Select(entry => entry.Path).ToArray());

        try
        {
            DragDrop.DoDragDrop(PcList, data, DragDropEffects.Copy);
        }
        catch (InvalidOperationException)
        {
            // The drag was cancelled or the window closed.
        }
    }

    private async void PcList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindItem(PcList, e.OriginalSource as DependencyObject) is null ||
            PcList.SelectedItem is not FileEntry entry ||
            FilesVm is not { } files)
        {
            return;
        }

        e.Handled = true;
        if (entry.IsDirectory)
        {
            files.LoadPc(entry.Path);
        }
        else
        {
            await files.SendLocalPathsAsync([entry.Path]);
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
            SetDropHighlight(PcPane, true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            SetDropHighlight(PcPane, false);
        }

        e.Handled = true;
    }

    private void PcPane_DragLeave(object sender, DragEventArgs e) => SetDropHighlight(PcPane, false);

    private async void PcPane_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(PcPane, false);

        if (e.Data.GetData(PhoneEntryFormat) is FileEntry[] entries &&
            entries.Length > 0 &&
            FilesVm is { } files)
        {
            e.Handled = true;
            await files.PullEntriesAsync(entries);
        }
    }

    // ---------- Phone pane ----------

    private void PhoneList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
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
    }

    private async void PhoneList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindItem(PhoneList, e.OriginalSource as DependencyObject) is null ||
            PhoneList.SelectedItem is not FileEntry entry ||
            FilesVm is not { } files)
        {
            return;
        }

        e.Handled = true;
        if (entry.IsDirectory)
        {
            await files.LoadPhoneAsync(entry.Path);
        }
        else
        {
            await files.PullEntriesAsync([entry]);
        }
    }

    private async void PhonePathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || FilesVm is not { } files)
        {
            return;
        }

        e.Handled = true;
        await files.LoadPhoneAsync(files.PhonePathInput);
    }

    private void PhonePane_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(PcEntryFormat) || e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            SetDropHighlight(PhonePane, true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            SetDropHighlight(PhonePane, false);
        }

        e.Handled = true;
    }

    private void PhonePane_DragLeave(object sender, DragEventArgs e) => SetDropHighlight(PhonePane, false);

    private async void PhonePane_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(PhonePane, false);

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

    // ---------- Actions ----------

    private async void SendSelected_Click(object sender, RoutedEventArgs e)
    {
        if (FilesVm is not { } files)
        {
            return;
        }

        var paths = PcList.SelectedItems.OfType<FileEntry>().Select(entry => entry.Path).ToList();
        await files.SendLocalPathsAsync(paths);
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

    private static void SetDropHighlight(Border pane, bool active)
    {
        pane.BorderBrush = active ? DropActiveBorder : DropIdleBorder;
        pane.Background = active ? DropActiveBackground : DropIdleBackground;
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
