using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LinkedIT.Core;

namespace LinkedIT.App.ViewModels;

/// <summary>One row in LinkedIT's own clipboard history.</summary>
public sealed record ClipboardHistoryRow(
    Guid Id,
    string Text,
    string Source,
    string Preview,
    string Time,
    bool Pinned)
{
    public string PinnedMark => Pinned ? "PINNED" : string.Empty;

    public string PinAction => Pinned ? "Unpin" : "Pin";

    public string PinGlyph => Pinned ? "\uE77A" : "\uE718";
}

/// <summary>
/// Clipboard panel: automatic PC -> phone push (driven by the window's
/// clipboard listener), automatic phone -> PC pull via the foreground phone
/// app's bridge file, manual compose/send, and LinkedIT's own history.
/// </summary>
public sealed class ClipboardViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly Func<ModuleProcessHost?> _hostFactory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ClipboardStore _store = new();
    private readonly CancellationTokenSource _pollCts = new();
    private ModuleProcessHost? _host;
    private DeviceInfo? _selectedDevice;
    private string _outgoingText = string.Empty;
    private string _incomingText = string.Empty;
    private string _sendStatus = "Type or paste text, then send it to your phone's clipboard.";
    private bool _sendStatusIsError;
    private string _readStatus = "Phone copies sync while the LinkedIT phone app is open in front.";
    private bool _readStatusIsError;
    private string _autoStatus = "Watching the PC clipboard. Phone copies sync while LinkedIT is open in front.";
    private bool _isBusy;
    private bool _autoSyncEnabled = true;
    private string? _lastBridgeText;
    private bool _polling;
    private bool _disposed;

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

        CopyEntryCommand = new RelayCommand(parameter =>
        {
            if (parameter is ClipboardHistoryRow row)
            {
                CopyEntry(row);
            }
        });
        SendEntryCommand = new AsyncRelayCommand(parameter =>
            parameter is ClipboardHistoryRow row ? SendEntryAsync(row) : Task.CompletedTask);
        PinEntryCommand = new RelayCommand(parameter =>
        {
            if (parameter is ClipboardHistoryRow row && _store.TogglePin(row.Id))
            {
                RebuildHistory();
            }
        });
        DeleteEntryCommand = new RelayCommand(parameter =>
        {
            if (parameter is ClipboardHistoryRow row && _store.Remove(row.Id))
            {
                RebuildHistory();
            }
        });
        ClearHistoryCommand = new RelayCommand(ClearUnpinned);

        _ = PollPhoneBridgeAsync(_pollCts.Token);
    }

    public ObservableCollection<DeviceInfo> Devices { get; }

    public ObservableCollection<ClipboardHistoryRow> History { get; } = [];

    public DeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (Set(ref _selectedDevice, value))
            {
                _lastBridgeText = null;
            }
        }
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

    /// <summary>Text read back from the phone clipboard (manual read).</summary>
    public string IncomingText
    {
        get => _incomingText;
        private set => Set(ref _incomingText, value);
    }

    public bool AutoSyncEnabled
    {
        get => _autoSyncEnabled;
        set
        {
            if (!Set(ref _autoSyncEnabled, value))
            {
                return;
            }

            OnPropertyChanged(nameof(AutoSyncStateText));
            AutoStatus = value
                ? "Watching the PC clipboard. Phone copies sync while LinkedIT is open in front."
                : "Auto-sync paused — PC copies are still saved to history.";
        }
    }

    public string AutoSyncStateText => AutoSyncEnabled ? "ON" : "PAUSED";

    public string AutoStatus
    {
        get => _autoStatus;
        private set => Set(ref _autoStatus, value);
    }

    public string HistoryCountText
    {
        get
        {
            var count = History.Count;
            var pinned = History.Count(row => row.Pinned);
            if (count == 0)
            {
                return "0 CLIPS";
            }

            return $"{count} CLIP{(count == 1 ? string.Empty : "S")}" +
                   (pinned > 0 ? $" · {pinned} PINNED" : string.Empty);
        }
    }

    public bool HistoryEmptyVisible => History.Count == 0;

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

    public ICommand CopyEntryCommand { get; }

    public ICommand SendEntryCommand { get; }

    public ICommand PinEntryCommand { get; }

    public ICommand DeleteEntryCommand { get; }

    public ICommand ClearHistoryCommand { get; }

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

    /// <summary>
    /// Remembers what was already on the Windows clipboard when LinkedIT
    /// started so it is not pushed automatically as if it were a new copy.
    /// </summary>
    public void SeedInitialClipboard(string? text) => _store.NoteOwnWrite(text);

    /// <summary>Called on the UI thread when Windows reports a clipboard change.</summary>
    public void OnPcClipboardChanged(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var result = _store.Record(text, ClipboardStore.SourcePc, DateTime.Now, out var entry);
        if (result != ClipboardRecordResult.Added || entry is null)
        {
            return;
        }

        RebuildHistory();

        if (!AutoSyncEnabled)
        {
            AutoStatus = $"PC copy saved to history at {DateTime.Now:HH:mm} (auto-sync paused).";
            return;
        }

        if (!TryGetOnlineDevice(out var device, out _))
        {
            AutoStatus = "PC copy saved to history — no online phone to send it to.";
            return;
        }

        _ = AutoPushAsync(device.Serial, entry.Text);
    }

    /// <summary>Called from the phone bridge poll with text newly copied on the phone.</summary>
    private bool CaptureFromPhone(string text, bool copyToPc)
    {
        var result = _store.Record(text, ClipboardStore.SourcePhone, DateTime.Now, out var entry);
        if (result != ClipboardRecordResult.Added || entry is null)
        {
            return false;
        }

        RebuildHistory();

        if (copyToPc)
        {
            // Remember the value so Windows' clipboard event for our own set is ignored
            // and the text is never pushed back to the phone.
            _store.NoteOwnWrite(text);
            var copied = ClipboardIo.TrySetText(text);
            var message = copied
                ? $"Phone copy pulled to the PC clipboard at {DateTime.Now:HH:mm}."
                : "Phone copy saved to history; the PC clipboard was busy.";
            SetReadStatus(message, isError: false);
            AutoStatus = message;
        }

        ActivityLogged?.Invoke("Phone clipboard text pulled to PC", "Phone → PC", false);
        return true;
    }

    private async Task AutoPushAsync(string serial, string text)
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            var host = EnsureHost();
            _store.NoteOwnWrite(text);
            await host.SendAsync("clipboard.set", new
            {
                serial,
                text
            });

            var message = $"PC copy sent to phone at {DateTime.Now:HH:mm}.";
            AutoStatus = message;
            ActivityLogged?.Invoke(message, "PC → Phone", false);
        }
        catch (Exception ex)
        {
            AutoStatus = $"Auto-send failed: {ex.Message}";
            ActivityLogged?.Invoke($"Auto-send failed: {ex.Message}", "PC → Phone", true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PollPhoneBridgeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1300, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (_disposed || !AutoSyncEnabled || IsBusy || _polling)
            {
                continue;
            }

            if (!TryGetOnlineDevice(out var device, out _))
            {
                continue;
            }

            _polling = true;
            try
            {
                var host = EnsureHost();
                var result = await host.SendAsync(
                    "clipboard.bridge.read",
                    new { serial = device.Serial },
                    timeout: TimeSpan.FromSeconds(8));

                if (_disposed || !AutoSyncEnabled)
                {
                    continue;
                }

                var text = result.TryGetProperty("text", out var value)
                    ? value.GetString() ?? string.Empty
                    : string.Empty;
                var stamp = result.TryGetProperty("stamp", out var stampNode)
                    ? stampNode.GetString() ?? string.Empty
                    : string.Empty;

                if (text.Length == 0)
                {
                    _lastBridgeText = null;
                    continue;
                }

                // The phone prefixes each write with a timestamp, so copying the
                // same text twice still counts as a fresh clip.
                var token = stamp.Length > 0 ? $"{stamp}:{text}" : text;
                if (string.Equals(token, _lastBridgeText, StringComparison.Ordinal))
                {
                    continue;
                }

                _lastBridgeText = token;
                CaptureFromPhone(text, copyToPc: true);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // Phone unplugged, module not ready, or bridge file missing: try again next tick.
            }
            finally
            {
                _polling = false;
            }
        }
    }

    private void RebuildHistory()
    {
        History.Clear();
        foreach (var entry in _store.Entries)
        {
            History.Add(new ClipboardHistoryRow(
                entry.Id,
                entry.Text,
                entry.Source,
                BuildPreview(entry.Text),
                entry.CapturedAt.ToString("HH:mm"),
                entry.Pinned));
        }

        OnPropertyChanged(nameof(HistoryCountText));
        OnPropertyChanged(nameof(HistoryEmptyVisible));
    }

    private static string BuildPreview(string text)
    {
        var collapsed = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (collapsed.Length == 0)
        {
            return "(whitespace)";
        }

        return collapsed.Length <= 140 ? collapsed : collapsed[..139] + "…";
    }

    private void PasteFromPc()
    {
        try
        {
            if (!ClipboardIo.TryGetText(out var text))
            {
                SetSendStatus("Your PC clipboard has no text right now.", isError: true);
                return;
            }

            OutgoingText = text;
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

        var text = OutgoingText;
        await _gate.WaitAsync();
        IsBusy = true;
        SetSendStatus("Sending to the phone clipboard…", isError: false);

        try
        {
            var host = EnsureHost();
            _store.NoteOwnWrite(text);
            await host.SendAsync("clipboard.set", new
            {
                serial = device.Serial,
                text
            });

            if (_store.Record(text, ClipboardStore.SourcePc, DateTime.Now, out _) == ClipboardRecordResult.Added)
            {
                RebuildHistory();
            }

            SetSendStatus(
                $"Sent at {DateTime.Now:HH:mm}. Paste on the phone — Gboard stays your keyboard.",
                isError: false);
            AutoStatus = $"Sent composed text to phone at {DateTime.Now:HH:mm}.";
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

    private async Task SendEntryAsync(ClipboardHistoryRow row)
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

        await _gate.WaitAsync();
        IsBusy = true;
        SetSendStatus("Sending history clip to the phone…", isError: false);

        try
        {
            var host = EnsureHost();
            _store.NoteOwnWrite(row.Text);
            await host.SendAsync("clipboard.set", new
            {
                serial = device.Serial,
                text = row.Text
            });

            SetSendStatus($"Sent history clip at {DateTime.Now:HH:mm}.", isError: false);
            AutoStatus = SendStatus;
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

    private void CopyEntry(ClipboardHistoryRow row)
    {
        _store.NoteOwnWrite(row.Text);
        if (ClipboardIo.TrySetText(row.Text))
        {
            SetSendStatus($"Copied to the PC clipboard at {DateTime.Now:HH:mm}.", isError: false);
            AutoStatus = "Copied a history clip back to the PC clipboard.";
        }
        else
        {
            SetSendStatus("Couldn't copy — the PC clipboard is busy. Try again.", isError: true);
        }
    }

    private void ClearUnpinned()
    {
        var removed = _store.ClearUnpinned();
        RebuildHistory();
        SetSendStatus(
            removed == 0
                ? "Nothing to clear — pinned clips are kept."
                : $"Cleared {removed} unpinned clip{(removed == 1 ? string.Empty : "s")}. Pinned clips are kept.",
            isError: false);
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
            if (text.Length == 0)
            {
                SetReadStatus("The phone clipboard is empty.", isError: false);
            }
            else if (!CaptureFromPhone(text, copyToPc: true))
            {
                SetReadStatus(
                    $"Read at {DateTime.Now:HH:mm}. The text is already the latest clip on the PC.",
                    isError: false);
            }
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

        _store.NoteOwnWrite(IncomingText);
        if (ClipboardIo.TrySetText(IncomingText))
        {
            SetReadStatus("Copied to your PC clipboard.", isError: false);
            ActivityLogged?.Invoke(ReadStatus, "Phone → PC", false);
        }
        else
        {
            SetReadStatus("Couldn't copy to the PC clipboard — it is busy.", isError: true);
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
        _disposed = true;
        _pollCts.Cancel();
        _pollCts.Dispose();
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
