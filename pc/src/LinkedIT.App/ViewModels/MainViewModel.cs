using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LinkedIT.Core;
using LinkedIT.Transport;

namespace LinkedIT.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly AdbClient _adb = new();
    private string _status = "Ready.";
    private bool _isBusy;

    public MainViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        _ = RefreshAsync();
    }

    public ObservableCollection<DeviceInfo> Devices { get; } = [];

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

    public string AdbPath => _adb.AdbPath;

    public ICommand RefreshCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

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
