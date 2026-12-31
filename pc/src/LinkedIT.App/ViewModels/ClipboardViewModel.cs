using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LinkedIT.Core;

namespace LinkedIT.App.ViewModels;

/// <summary>
/// The clipboard panel, split by direction. PC -> phone sends text to the
/// phone clipboard through the clipboard module (Gboard stays the keyboard).
/// Phone -> PC reads the phone clipboard back and can copy it to the PC.
/// </summary>
public sealed class ClipboardViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly Func<ModuleProcessHost?> _hostFactory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ModuleProcessHost? _host;
    private DeviceInfo? _selectedDevice;
    private string _outgoingText = string.Empty;
    private string _incomingText = string.Empty;
    private string _sendStatus = "Type or paste text, then send it to your phone's clipboard.";
    private bool _sendStatusIsError;
    private string _readStatus = "Read the latest text you copied on the phone.";
    private bool _readStatusIsError;
    private bool _isBusy;

    public ClipboardViewModel(
        ObservableCollection<DeviceInfo> devices,
        Func<ModuleProcessHost?> hostFactory)
    {
        Devices = devices;
        _hostFactory = hostFactory;

        PastePcCommand = new RelayCommand(PasteFromPc);
        SendCommand = new AsyncRelayCommand(SendAsync);
        ReadPhoneCommand = new AsyncRelayCommand(ReadPhoneAsync);
        CopyToPcCommand = new RelayCommand(CopyToPc);
    }

    public ObservableCollection<DeviceInfo> Devices { get; }

    public DeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set => Set(ref _selectedDevice, value);
    }

    /// <summary>Text to send from the PC to the phone.</summary>
    public string OutgoingText
    {
        get => _outgoingText;
        set
        {
            if (Set(ref _outgoingText, value))
            {
                OnPropertyChanged(nameof(OutgoingLength));
                OnPropertyChanged(nameof(OutgoingLengthText));
            }
        }
    }

    public int OutgoingLength => OutgoingText.Length;

    public string OutgoingLengthText =>
        $"{OutgoingLength} character{(OutgoingLength == 1 ? string.Empty : "s")}";

    /// <summary>Text read back from the phone clipboard.</summary>
    public string IncomingText
    {
        get => _incomingText;
        private set => Set(ref _incomingText, value);
    }

    public string SendStatus
    {
        get => _sendStatus;
        private set => Set(ref _sendStatus, value);
    }

    public bool SendStatusIsError
    {
        get => _sendStatusIsError;
        private set => Set(ref _sendStatusIsError, value);
    }

    public string ReadStatus
    {
        get => _readStatus;
        private set => Set(ref _readStatus, value);
    }

    public bool ReadStatusIsError
    {
        get => _readStatusIsError;
        private set => Set(ref _readStatusIsError, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => Set(ref _isBusy, value);
    }

    public ICommand PastePcCommand { get; }

    public ICommand SendCommand { get; }

    public ICommand ReadPhoneCommand { get; }

    public ICommand CopyToPcCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when a clipboard action finishes: (message, direction, isError).</summary>
    public event Action<string, string, bool>? ActivityLogged;

    public void SelectDefaultDevice()
    {
        var current = SelectedDevice;
        SelectedDevice = Devices.FirstOrDefault(d => current is not null && d.Serial == current.Serial)
                         ?? Devices.FirstOrDefault(d => d.IsOnline)
                         ?? Devices.FirstOrDefault();
    }

    private void PasteFromPc()
    {
        try
        {
            if (!System.Windows.Clipboard.ContainsText())
            {
                SetSendStatus("Your PC clipboard has no text right now.", isError: true);
                return;
            }

            OutgoingText = System.Windows.Clipboard.GetText();
            SetSendStatus("Pasted from your PC. Press 'Send to phone' when ready.", isError: false);
        }
        catch (Exception ex)
        {
            SetSendStatus($"Couldn't read the PC clipboard: {ex.Message}", isError: true);
        }
    }

    private async Task SendAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryGetOnlineDevice(out var device, out var deviceError))
        {
            SetSendStatus(deviceError, isError: true);
            return;
        }

        if (OutgoingText.Length == 0)
        {
            SetSendStatus("Type or paste some text first.", isError: true);
            return;
        }

        await _gate.WaitAsync();
        IsBusy = true;
        SetSendStatus("Sending to the phone clipboard…", isError: false);

        try
        {
            var host = EnsureHost();
            await host.SendAsync("clipboard.set", new
            {
                serial = device.Serial,
                text = OutgoingText
            });

            SetSendStatus(
                $"Sent at {DateTime.Now:HH:mm}. Paste on the phone — Gboard stays your keyboard.",
                isError: false);
            ActivityLogged?.Invoke(SendStatus, "PC → Phone", false);
        }
        catch (Exception ex)
        {
            SetSendStatus($"Couldn't send: {ex.Message}", isError: true);
            ActivityLogged?.Invoke(SendStatus, "PC → Phone", true);
        }
        finally
        {
            IsBusy = false;
            _gate.Release();
        }
    }

    private async Task ReadPhoneAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!TryGetOnlineDevice(out var device, out var deviceError))
        {
            SetReadStatus(deviceError, isError: true);
            return;
        }

        await _gate.WaitAsync();
        IsBusy = true;
        SetReadStatus("Reading the phone clipboard…", isError: false);

        try
        {
            var host = EnsureHost();
            var result = await host.SendAsync("clipboard.get", new
            {
                serial = device.Serial
            });

            var text = result.TryGetProperty("text", out var value)
                ? value.GetString() ?? string.Empty
                : string.Empty;

            IncomingText = text;
            SetReadStatus(
                text.Length == 0
                    ? "The phone clipboard is empty."
                    : $"Read at {DateTime.Now:HH:mm}. Press 'Copy to PC' to use it.",
                isError: false);
            ActivityLogged?.Invoke(ReadStatus, "Phone → PC", false);
        }
        catch (Exception ex)
        {
            SetReadStatus(ex.Message, isError: true);
            ActivityLogged?.Invoke(ReadStatus, "Phone → PC", true);
        }
        finally
        {
            IsBusy = false;
            _gate.Release();
        }
    }

    private void CopyToPc()
    {
        if (IncomingText.Length == 0)
        {
            SetReadStatus("Nothing to copy yet — read the phone clipboard first.", isError: true);
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(IncomingText);
            SetReadStatus("Copied to your PC clipboard.", isError: false);
            ActivityLogged?.Invoke(ReadStatus, "Phone → PC", false);
        }
        catch (Exception ex)
        {
            SetReadStatus($"Couldn't copy to the PC clipboard: {ex.Message}", isError: true);
            ActivityLogged?.Invoke(ReadStatus, "Phone → PC", true);
        }
    }

    private bool TryGetOnlineDevice(out DeviceInfo device, out string error)
    {
        device = SelectedDevice!;

        if (SelectedDevice is null)
        {
            error = "No phone selected. Connect a phone with USB debugging on, then press Refresh.";
            return false;
        }

        if (!SelectedDevice.IsOnline)
        {
            error = $"Phone '{SelectedDevice.DisplayName}' is {SelectedDevice.State}, not online.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private ModuleProcessHost EnsureHost() =>
        _host ??= _hostFactory()
            ?? throw new InvalidOperationException(
                "clipboard module is not installed (expected modules/clipboard).");

    private void SetSendStatus(string text, bool isError)
    {
        SendStatus = text;
        SendStatusIsError = isError;
    }

    private void SetReadStatus(string text, bool isError)
    {
        ReadStatus = text;
        ReadStatusIsError = isError;
    }

    public void Dispose()
    {
        _host?.Dispose();
        _host = null;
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
