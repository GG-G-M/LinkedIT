using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LinkedIT.Core;

namespace LinkedIT.App.ViewModels;

/// <summary>
/// The files panel: push a local file to the phone and pull a phone file back,
/// both through the files module running as its own process.
/// </summary>
public sealed class FilesViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly Func<ModuleProcessHost?> _hostFactory;
    private ModuleProcessHost? _host;
    private DeviceInfo? _selectedDevice;
    private string _localPath = string.Empty;
    private string _remotePath = "/sdcard/Download/";
    private string _remotePullPath = "/sdcard/Download/";
    private string _status = "Choose a file, then send it to the phone.";
    private bool _isBusy;

    public FilesViewModel(
        ObservableCollection<DeviceInfo> devices,
        Func<ModuleProcessHost?> hostFactory)
    {
        Devices = devices;
        _hostFactory = hostFactory;
        BrowseCommand = new RelayCommand(Browse);
        SendCommand = new AsyncRelayCommand(SendAsync);
        PullCommand = new AsyncRelayCommand(PullAsync);
    }

    public ObservableCollection<DeviceInfo> Devices { get; }

    public DeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set => Set(ref _selectedDevice, value);
    }

    public string LocalPath
    {
        get => _localPath;
        set => Set(ref _localPath, value);
    }

    public string RemotePath
    {
        get => _remotePath;
        set => Set(ref _remotePath, value);
    }

    public string RemotePullPath
    {
        get => _remotePullPath;
        set => Set(ref _remotePullPath, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => Set(ref _isBusy, value);
    }

    public ICommand BrowseCommand { get; }

    public ICommand SendCommand { get; }

    public ICommand PullCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SelectDefaultDevice()
    {
        SelectedDevice = Devices.FirstOrDefault(d => d.IsOnline) ?? Devices.FirstOrDefault();
    }

    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a file to send",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            LocalPath = dialog.FileName;
        }
    }

    private async Task SendAsync()
    {
        if (!EnsureDeviceReady("send"))
        {
            return;
        }

        var local = LocalPath.Trim().Trim('"');
        if (local.Length == 0)
        {
            Status = "Choose a file to send first.";
            return;
        }

        if (!File.Exists(local))
        {
            Status = $"File not found: {local}";
            return;
        }

        var remote = RemotePath.Trim();
        if (remote.Length == 0)
        {
            Status = "Enter a destination folder on the phone, e.g. /sdcard/Download/";
            return;
        }

        var localPath = local;
        await RunAsync("Sending…", async host =>
        {
            await host.SendAsync("files.push", new
            {
                serial = SelectedDevice!.Serial,
                localPath,
                remotePath = remote
            });

            Status = $"Sent {Path.GetFileName(localPath)} to {remote}";
        });
    }

    private async Task PullAsync()
    {
        if (!EnsureDeviceReady("pull"))
        {
            return;
        }

        var remote = RemotePullPath.Trim();
        if (remote.Length == 0)
        {
            Status = "Enter a file path on the phone to pull.";
            return;
        }

        var fileName = remote.TrimEnd('/').Split('/')[^1];
        if (fileName.Length == 0)
        {
            fileName = "file";
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save file from phone",
            FileName = fileName,
            OverwritePrompt = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var localPath = dialog.FileName;
        await RunAsync("Pulling…", async host =>
        {
            await host.SendAsync("files.pull", new
            {
                serial = SelectedDevice!.Serial,
                remotePath = remote,
                localPath
            });

            Status = $"Pulled to {localPath}";
        });
    }

    private bool EnsureDeviceReady(string action)
    {
        if (IsBusy)
        {
            return false;
        }

        if (SelectedDevice is null)
        {
            Status = $"No device selected. Connect a phone, then refresh.";
            return false;
        }

        if (!SelectedDevice.IsOnline)
        {
            Status = $"Device '{SelectedDevice.DisplayName}' is {SelectedDevice.State}, not online.";
            return false;
        }

        return true;
    }

    private async Task RunAsync(string busyStatus, Func<ModuleProcessHost, Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Status = busyStatus;

        try
        {
            _host ??= _hostFactory()
                ?? throw new InvalidOperationException(
                    "files module is not installed (expected modules/files).");

            await action(_host);
        }
        catch (Exception ex)
        {
            Status = $"Files error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose()
    {
        _host?.Dispose();
        _host = null;
    }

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
