using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LinkedIT.Core;
using LinkedIT.Transport;

namespace LinkedIT.App.ViewModels;

/// <summary>One row in the modules list.</summary>
public sealed record ModuleRow(string Id, string Name, string Detail, bool Ok);

/// <summary>One sidebar destination.</summary>
public sealed record NavItem(string Key, string Title, string Icon);

/// <summary>One planned module shown in the sidebar and dashboard.</summary>
public sealed record RoadmapItem(string Name, string Icon, string Phase);

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private sealed record LoadedModule(string Directory, ModuleManifest Manifest);

    private readonly AdbClient _adb = new();
    private readonly ModuleLoader _moduleLoader = new();
    private readonly Dictionary<string, LoadedModule> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private string _status = "Ready.";
    private string _moduleSummary = "No modules found.";
    private bool _isBusy;
    private NavItem? _selectedNav;

    public MainViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        NavigateCommand = new RelayCommand(Navigate);

        NavItems =
        [
            new NavItem("dashboard", "Dashboard", "\uE80F"),
            new NavItem("files", "Files", "\uE8B7"),
            new NavItem("clipboard", "Clipboard", "\uE77F")
        ];

        Upcoming =
        [
            new RoadmapItem("Screen mirroring", "\uE7F4", "P1"),
            new RoadmapItem("Notifications", "\uEA8F", "P1"),
            new RoadmapItem("Phone as webcam", "\uE722", "P1"),
            new RoadmapItem("Screen recording", "\uE714", "P1"),
            new RoadmapItem("Touchpad & remote", "\uE8EA", "P2"),
            new RoadmapItem("Presence & lock", "\uE72E", "P2"),
            new RoadmapItem("Locate devices", "\uE707", "P3"),
            new RoadmapItem("Second screen", "\uE7F4", "P3"),
            new RoadmapItem("Game streaming", "\uE7FC", "P3"),
            new RoadmapItem("Browser & media", "\uE774", "P3")
        ];

        LoadModules();
        Files = new FilesViewModel(Devices, CreateFilesHost);
        Clipboard = new ClipboardViewModel(Devices, CreateClipboardHost);
        SelectedNav = NavItems[0];
        _ = RefreshAsync();
    }

    public ObservableCollection<DeviceInfo> Devices { get; } = [];

    public ObservableCollection<ModuleRow> Modules { get; } = [];

    public ObservableCollection<NavItem> NavItems { get; }

    public ObservableCollection<RoadmapItem> Upcoming { get; }

    public CapabilityBus Bus { get; } = new();

    public FilesViewModel Files { get; }

    public ClipboardViewModel Clipboard { get; }

    public NavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (!Set(ref _selectedNav, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsDashboardVisible));
            OnPropertyChanged(nameof(IsFilesVisible));
            OnPropertyChanged(nameof(IsClipboardVisible));
            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(PageSubtitle));
        }
    }

    public bool IsDashboardVisible => SelectedNav?.Key == "dashboard";

    public bool IsFilesVisible => SelectedNav?.Key == "files";

    public bool IsClipboardVisible => SelectedNav?.Key == "clipboard";

    public string PageTitle => SelectedNav?.Key switch
    {
        "files" => "Files",
        "clipboard" => "Clipboard",
        _ => "Dashboard"
    };

    public string PageSubtitle => SelectedNav?.Key switch
    {
        "files" => "Browse your PC and phone side by side — drag and drop files both ways.",
        "clipboard" => "Share text between your PC and phone — Gboard stays your keyboard.",
        _ => "Your devices and modules at a glance."
    };

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public string ModuleSummary
    {
        get => _moduleSummary;
        private set => Set(ref _moduleSummary, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => Set(ref _isBusy, value);
    }

    public bool HasDevices => Devices.Count > 0;

    public bool HasNoDevices => Devices.Count == 0;

    public string DeviceSummary => Devices.Count == 0
        ? "No devices"
        : $"{Devices.Count} device{(Devices.Count == 1 ? string.Empty : "s")} connected";

    public string AdbPath => _adb.AdbPath;

    public ICommand RefreshCommand { get; }

    public ICommand NavigateCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Navigate(object? parameter)
    {
        if (parameter is string key)
        {
            var target = NavItems.FirstOrDefault(item =>
                string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));

            if (target is not null)
            {
                SelectedNav = target;
            }
        }
    }

    private void LoadModules()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "modules");
        var results = _moduleLoader.Discover(root);

        Modules.Clear();
        _loaded.Clear();
        var loaded = 0;

        foreach (var result in results)
        {
            if (result.IsValid && result.Manifest is { } manifest)
            {
                Bus.Register(new ModuleCapabilityProvider(manifest));
                _loaded[manifest.Id] = new LoadedModule(result.Path, manifest);

                var provides = manifest.Provides.Count == 0
                    ? "no capabilities"
                    : string.Join(", ", manifest.Provides);

                Modules.Add(new ModuleRow(
                    manifest.Id,
                    manifest.Name,
                    $"api {manifest.ApiVersion} · {provides}",
                    Ok: true));

                loaded++;
            }
            else
            {
                var folder = Path.GetFileName(result.Path);
                Modules.Add(new ModuleRow(
                    folder,
                    folder,
                    result.Error ?? "invalid manifest",
                    Ok: false));
            }
        }

        ModuleSummary = loaded == 0
            ? "No valid modules found."
            : $"{loaded} module(s) loaded.";
    }

    private ModuleProcessHost? CreateFilesHost()
    {
        if (!_loaded.TryGetValue("files", out var module))
        {
            return null;
        }

        return new ModuleProcessHost(module.Manifest.Entry, module.Directory, "serve");
    }

    private ModuleProcessHost? CreateClipboardHost()
    {
        if (!_loaded.TryGetValue("clipboard", out var module))
        {
            return null;
        }

        return new ModuleProcessHost(module.Manifest.Entry, module.Directory, "serve");
    }

    private async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Status = "Looking for devices…";

        try
        {
            var devices = await _adb.GetDevicesAsync();

            Devices.Clear();
            foreach (var device in devices)
            {
                Devices.Add(device);
            }

            Files.SelectDefaultDevice();
            Clipboard.SelectDefaultDevice();
            await Files.RefreshFromDevicesAsync();

            OnPropertyChanged(nameof(HasDevices));
            OnPropertyChanged(nameof(HasNoDevices));
            OnPropertyChanged(nameof(DeviceSummary));

            Status = devices.Count == 0
                ? "No devices. Connect a phone with USB debugging on."
                : $"{devices.Count} device(s) found.";
        }
        catch (Exception ex)
        {
            Status = $"adb error: {ex.Message}";
            OnPropertyChanged(nameof(HasDevices));
            OnPropertyChanged(nameof(HasNoDevices));
            OnPropertyChanged(nameof(DeviceSummary));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose()
    {
        Files.Dispose();
        Clipboard.Dispose();
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
