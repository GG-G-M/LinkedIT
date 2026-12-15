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

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private sealed record LoadedModule(string Directory, ModuleManifest Manifest);

    private readonly AdbClient _adb = new();
    private readonly ModuleLoader _moduleLoader = new();
    private readonly Dictionary<string, LoadedModule> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private string _status = "Ready.";
    private string _moduleSummary = "No modules found.";
    private bool _isBusy;

    public MainViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        LoadModules();
        Files = new FilesViewModel(Devices, CreateFilesHost);
        _ = RefreshAsync();
    }

    public ObservableCollection<DeviceInfo> Devices { get; } = [];

    public ObservableCollection<ModuleRow> Modules { get; } = [];

    public CapabilityBus Bus { get; } = new();

    public FilesViewModel Files { get; }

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

    public string AdbPath => _adb.AdbPath;

    public ICommand RefreshCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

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

            Status = devices.Count == 0
                ? "No devices. Connect a phone with USB debugging on."
                : $"{devices.Count} device(s) found.";
        }
        catch (Exception ex)
        {
            Status = $"adb error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose() => Files.Dispose();

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
