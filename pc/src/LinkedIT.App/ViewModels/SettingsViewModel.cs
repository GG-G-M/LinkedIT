using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LinkedIT.Core.Trust;
using QRCoder;

namespace LinkedIT.App.ViewModels;

/// <summary>One trusted phone in the settings list, with live permission toggles.</summary>
public sealed class TrustedDeviceRow : INotifyPropertyChanged
{
    private readonly TrustStore _store;
    private readonly Action<TrustedDeviceRow, string, bool> _permissionChanged;
    private readonly bool _loading;
    private bool _filesEnabled;
    private bool _clipboardEnabled;

    public TrustedDeviceRow(
        TrustedDevice device,
        TrustStore store,
        Action<TrustedDeviceRow, string, bool> permissionChanged,
        Action<TrustedDeviceRow> unpair)
    {
        DeviceId = device.DeviceId;
        Name = string.IsNullOrWhiteSpace(device.Name) ? "Phone" : device.Name;
        Initial = Name[..1].ToUpperInvariant();
        ModelLine = string.Join(
            " · ",
            new[] { device.Model, device.Platform }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
        if (ModelLine.Length == 0)
        {
            ModelLine = "Android phone";
        }

        FingerprintLine = $"KEY {TrustCrypto.FormatFingerprint(device.Fingerprint, 6).ToUpperInvariant()}";
        PairedText = $"PAIRED {device.PairedAt.ToLocalTime():dd MMM yyyy · HH:mm}";
        LastSeenText = device.LastSeenAt is { } seen
            ? $"LAST SESSION {FormatRelative(seen)}"
            : "NO WI-FI SESSION YET";

        _store = store;
        _permissionChanged = permissionChanged;
        _loading = true;
        _filesEnabled = device.HasPermission("files");
        _clipboardEnabled = device.HasPermission("clipboard");
        _loading = false;

        UnpairCommand = new RelayCommand(() => unpair(this));
    }

    public string DeviceId { get; }

    public string Name { get; }

    public string Initial { get; }

    public string ModelLine { get; }

    public string FingerprintLine { get; }

    public string PairedText { get; }

    public string LastSeenText { get; }

    public bool FilesEnabled
    {
        get => _filesEnabled;
        set
        {
            if (Set(ref _filesEnabled, value) && !_loading)
            {
                _store.SetPermission(DeviceId, "files", value);
                _permissionChanged(this, "Files", value);
            }
        }
    }

    public bool ClipboardEnabled
    {
        get => _clipboardEnabled;
        set
        {
            if (Set(ref _clipboardEnabled, value) && !_loading)
            {
                _store.SetPermission(DeviceId, "clipboard", value);
                _permissionChanged(this, "Clipboard", value);
            }
        }
    }

    public string PermissionSummary
    {
        get
        {
            var granted = new List<string>();
            if (FilesEnabled) granted.Add("Files");
            if (ClipboardEnabled) granted.Add("Clipboard");
            return granted.Count switch
            {
                0 => "No permissions — the phone can connect but nothing is granted.",
                1 => $"{granted[0]} only",
                _ => "Files + Clipboard"
            };
        }
    }

    public ICommand UnpairCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string FormatRelative(DateTimeOffset when)
    {
        var delta = DateTimeOffset.UtcNow - when;
        if (delta < TimeSpan.FromMinutes(1)) return "just now";
        if (delta < TimeSpan.FromHours(1)) return $"{(int)delta.TotalMinutes} min ago";
        if (delta < TimeSpan.FromDays(1)) return $"{(int)delta.TotalHours} h ago";
        return when.ToLocalTime().ToString("dd MMM yyyy");
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        if (name is nameof(FilesEnabled) or nameof(ClipboardEnabled))
        {
            OnPropertyChanged(nameof(PermissionSummary));
        }

        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// The settings window's view model: one-time QR pairing, the 6-digit confirmation
/// gate, trusted devices with per-device permissions, and the live listener state.
/// </summary>
public sealed class SettingsViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly TrustService _service;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;

    private PairingOffer? _offer;
    private ImageSource? _qrImage;
    private PairingRequest? _pending;
    private PairingHost? _selectedHost;
    private string _lastOfferMessage = "No active code. Create one when your phone is ready.";
    private string _statusText;
    private string _statusTone = "Info";
    private string _offerExpiryText = string.Empty;
    private string _sessionText;
    private bool _disposed;

    public SettingsViewModel(TrustService service)
    {
        _service = service;
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        PcName = service.Identity.Name;
        PcDeviceId = service.Identity.DeviceId;
        PcFingerprint = TrustCrypto.FormatFingerprint(service.Identity.Fingerprint, 8).ToUpperInvariant();

        Hosts = new ObservableCollection<PairingHost>(TrustService.DiscoverHosts());
        _selectedHost = Hosts.FirstOrDefault();

        CreateCodeCommand = new RelayCommand(CreateOffer);
        CancelCodeCommand = new RelayCommand(() => _service.Server.ClearOffer());
        CopyLinkCommand = new RelayCommand(CopyLink);
        ApproveCommand = new RelayCommand(Approve);
        RejectCommand = new RelayCommand(Reject);

        _statusText = service.IsListening
            ? $"Ready. Pairing listener is on port {service.Server.Port}."
            : $"Pairing listener could not start: {service.ListenerError}";
        _statusTone = service.IsListening ? "Info" : "Error";
        _sessionText = "No authenticated session yet.";

        _offer = _service.Server.CurrentOffer;
        UpdateOfferUi();
        RefreshPending();
        RefreshDevices();

        _timer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        _service.Server.OfferChanged += OnOfferChanged;
        _service.Server.PairingRequested += OnPairingRequested;
        _service.Server.PairingPhoneConfirmed += OnPairingPhoneConfirmed;
        _service.Server.PairingFinished += OnPairingFinished;
        _service.Server.SessionAuthenticated += OnSessionAuthenticated;
    }

    /// <summary>Recent trust events for the main window's activity log (newest last).</summary>
    public event Action<string, string, bool>? ActivityLogged;

    public string PcName { get; }

    public string PcDeviceId { get; }

    public string PcFingerprint { get; }

    public string ListenerLine => _service.IsListening
        ? $"LISTENING · PORT {_service.Server.Port}"
        : "LISTENER OFFLINE";

    public bool IsListening => _service.IsListening;

    public ObservableCollection<PairingHost> Hosts { get; }

    public ObservableCollection<TrustedDeviceRow> Devices { get; } = [];

    public ICommand CreateCodeCommand { get; }

    public ICommand CancelCodeCommand { get; }

    public ICommand CopyLinkCommand { get; }

    public ICommand ApproveCommand { get; }

    public ICommand RejectCommand { get; }

    public PairingHost? SelectedHost
    {
        get => _selectedHost;
        set
        {
            if (!Set(ref _selectedHost, value) || value is null)
            {
                return;
            }

            if (_service.Server.CurrentOffer is { IsExpired: false })
            {
                // The QR address changed, so the old code is replaced with a fresh one.
                _service.Server.CreatePairingOffer(value.Host);
                SetStatus($"New code created for {value.Host}.", "Info");
            }
        }
    }

    // ---------- Offer / QR ----------

    public bool HasOffer => _offer is { IsExpired: false };

    public bool HasNoOffer => !HasOffer;

    public ImageSource? QrImage
    {
        get => _qrImage;
        private set => Set(ref _qrImage, value);
    }

    private string _offerLink = string.Empty;

    public string OfferLink
    {
        get => _offerLink;
        private set => Set(ref _offerLink, value);
    }

    public string OfferTokenDisplay { get; private set; } = string.Empty;

    public string OfferHostPort { get; private set; } = string.Empty;

    public string OfferExpiryText
    {
        get => _offerExpiryText;
        private set => Set(ref _offerExpiryText, value);
    }

    public string OfferStatusMessage
    {
        get => _lastOfferMessage;
        private set => Set(ref _lastOfferMessage, value);
    }

    // ---------- Pending confirmation ----------

    public bool HasPending => _pending is not null;

    public bool HasNoPending => _pending is null;

    public bool CanApprove => _pending is { PhoneConfirmed: true };

    public string PendingName => _pending?.PhoneName ?? string.Empty;

    public string PendingInitial => string.IsNullOrEmpty(PendingName) ? "?" : PendingName[..1].ToUpperInvariant();

    public string PendingMeta
    {
        get
        {
            if (_pending is null)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(_pending.PhoneModel)) parts.Add(_pending.PhoneModel);
            if (!string.IsNullOrWhiteSpace(_pending.PhonePlatform)) parts.Add(_pending.PhonePlatform);
            parts.Add($"LinkedIT {_pending.PhoneAppVersion}");
            return string.Join(" · ", parts);
        }
    }

    public string PendingCode => _pending?.CodeDisplay ?? string.Empty;

    public string PendingFingerprint =>
        _pending is null
            ? string.Empty
            : $"PHONE KEY {TrustCrypto.FormatFingerprint(_pending.PhoneFingerprint, 6).ToUpperInvariant()}";

    public string PendingStatusText => _pending switch
    {
        null => string.Empty,
        { PhoneConfirmed: true } => "Phone confirmed the digits. Approve only if your phone shows the same code.",
        _ => "Waiting for the phone to confirm the same digits…"
    };

    public string PendingStatusTone => _pending is { PhoneConfirmed: true } ? "Success" : "Info";

    // ---------- Devices ----------

    public bool HasDevices => Devices.Count > 0;

    public bool HasNoDevices => Devices.Count == 0;

    public string DeviceCountText => Devices.Count == 1 ? "1 PAIRED" : $"{Devices.Count} PAIRED";

    // ---------- Status ----------

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public string StatusTone
    {
        get => _statusTone;
        private set => Set(ref _statusTone, value);
    }

    public string SessionText
    {
        get => _sessionText;
        private set => Set(ref _sessionText, value);
    }

    // ---------- Actions ----------

    private void CreateOffer()
    {
        if (!_service.IsListening)
        {
            SetStatus($"Can't create a code — the listener is offline: {_service.ListenerError}", "Error");
            return;
        }

        var host = SelectedHost?.Host ?? "127.0.0.1";
        _service.Server.CreatePairingOffer(host);
    }

    private void CopyLink()
    {
        var offer = _service.Server.CurrentOffer;
        if (offer is null || offer.IsExpired)
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(offer.Link);
            SetStatus("Pairing link copied. Paste it into LinkedIT on the phone.", "Success");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            SetStatus("The Windows clipboard is busy. Try Copy again.", "Error");
        }
    }

    private void Approve()
    {
        if (_pending is not { PhoneConfirmed: true })
        {
            return;
        }

        _service.Server.ApprovePending();
    }

    private void Reject()
    {
        if (_pending is null)
        {
            return;
        }

        _service.Server.RejectPending("Pairing was rejected on the PC.");
    }

    private void Unpair(TrustedDeviceRow row)
    {
        if (!_service.Store.Remove(row.DeviceId))
        {
            return;
        }

        RefreshDevices();
        SetStatus($"{row.Name} was unpaired and can no longer start a session.", "Info");
        Log($"Unpaired {row.Name}", "The phone must pair again with a new code.", false);
    }

    private void OnPermissionChanged(TrustedDeviceRow row, string permission, bool enabled)
    {
        var summary = row.PermissionSummary;
        SetStatus(
            enabled
                ? $"{permission} turned on for {row.Name}."
                : $"{permission} turned off for {row.Name}. Next session: {summary}",
            "Info");
        Log(
            $"{permission} {(enabled ? "granted to" : "revoked from")} {row.Name}",
            $"Next authenticated session: {summary}",
            enabled);
    }

    // ---------- Server events (background threads) ----------

    private void OnOfferChanged(PairingOffer? offer) => OnUi(() =>
    {
        _offer = offer;
        if (offer is null)
        {
            _lastOfferMessage = "No active code. Create one when your phone is ready.";
        }

        UpdateOfferUi();
    });

    private void OnPairingRequested(PairingRequest request) => OnUi(() =>
    {
        _pending = request;
        NotifyPending();
        SetStatus($"{request.PhoneName} wants to pair. Check the digits on both screens.", "Info");
        Log(
            "Pair request from " + request.PhoneName,
            $"Ask the phone to confirm the code {request.CodeDisplay}",
            true);
    });

    private void OnPairingPhoneConfirmed(PairingRequest request) => OnUi(() =>
    {
        if (_pending is not null && _pending.PhoneDeviceId == request.PhoneDeviceId)
        {
            _pending = request;
        }

        NotifyPending();
        SetStatus($"{request.PhoneName} confirmed the digits. Approve if the code matches.", "Success");
    });

    private void OnPairingFinished(PairingRequest request, PairingOutcome outcome) => OnUi(() =>
    {
        if (_pending is not null && _pending.PhoneDeviceId == request.PhoneDeviceId)
        {
            _pending = null;
        }

        RefreshDevices();
        NotifyPending();
        switch (outcome)
        {
            case PairingOutcome.Approved:
            {
                var stored = _service.Store.Find(request.PhoneDeviceId);
                var permissions = stored is null || stored.Permissions.Count == 0
                    ? "no permissions yet"
                    : string.Join(" + ", stored.Permissions);
                SetStatus($"{request.PhoneName} is now trusted · {permissions}.", "Success");
                Log(
                    $"Paired with {request.PhoneName}",
                    $"Trusted · {permissions} · pair again with a new code to change its key",
                    true);
                break;
            }
            case PairingOutcome.Rejected:
                SetStatus($"Pairing with {request.PhoneName} was rejected.", "Error");
                Log($"Pairing rejected · {request.PhoneName}", "The phone was not added to trusted devices.", false);
                break;
            case PairingOutcome.Expired:
                _lastOfferMessage = "The last code expired — create a new one.";
                OnPropertyChanged(nameof(OfferStatusMessage));
                SetStatus("The pairing code expired before both sides confirmed.", "Error");
                Log("Pairing code expired", $"{request.PhoneName} did not finish in time.", false);
                break;
            default:
                SetStatus($"Pairing with {request.PhoneName} was cancelled.", "Info");
                Log($"Pairing cancelled · {request.PhoneName}", "Nothing was saved.", false);
                break;
        }
    });

    private void OnSessionAuthenticated(TrustedDevice device, IReadOnlyList<string> permissions) => OnUi(() =>
    {
        RefreshDevices();
        var granted = permissions.Count == 0 ? "no permissions" : string.Join(" + ", permissions);
        SessionText = $"Last session · {device.Name} · {DateTime.Now:HH:mm} · {granted}";
        SetStatus($"{device.Name} opened an authenticated session ({granted}).", "Success");
        Log($"Authenticated session · {device.Name}", $"Encrypted channel · granted {granted}", true);
    });

    private void OnUi(Action action)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else if (!_dispatcher.HasShutdownStarted)
        {
            _dispatcher.BeginInvoke(action);
        }
    }

    // ---------- Refresh helpers ----------

    private void UpdateOfferUi()
    {
        var offer = _offer is { IsExpired: false } ? _offer : null;
        if (offer is null)
        {
            QrImage = null;
            OfferLink = string.Empty;
            OfferTokenDisplay = string.Empty;
            OfferHostPort = string.Empty;
            OfferExpiryText = string.Empty;
            OnPropertyChanged(nameof(OfferTokenDisplay));
            OnPropertyChanged(nameof(OfferHostPort));
        }
        else
        {
            QrImage = RenderQr(offer.Link);
            OfferLink = offer.Link;
            var token = offer.TokenDisplay;
            OfferTokenDisplay = token.Length > 20
                ? token[..19].TrimEnd('-') + "\n" + token[19..].TrimStart('-')
                : token;
            OfferHostPort = offer.HostPort;
            OfferExpiryText = offer.ExpiresInText;
            OnPropertyChanged(nameof(OfferTokenDisplay));
            OnPropertyChanged(nameof(OfferHostPort));
        }

        OnPropertyChanged(nameof(HasOffer));
        OnPropertyChanged(nameof(HasNoOffer));
    }

    private void RefreshPending()
    {
        _pending = _service.Server.PendingRequest;
        NotifyPending();
    }

    private void NotifyPending()
    {
        OnPropertyChanged(nameof(HasPending));
        OnPropertyChanged(nameof(HasNoPending));
        OnPropertyChanged(nameof(CanApprove));
        OnPropertyChanged(nameof(PendingName));
        OnPropertyChanged(nameof(PendingInitial));
        OnPropertyChanged(nameof(PendingMeta));
        OnPropertyChanged(nameof(PendingCode));
        OnPropertyChanged(nameof(PendingFingerprint));
        OnPropertyChanged(nameof(PendingStatusText));
        OnPropertyChanged(nameof(PendingStatusTone));
    }

    private void RefreshDevices()
    {
        Devices.Clear();
        foreach (var device in _service.Store.GetAll())
        {
            Devices.Add(new TrustedDeviceRow(device, _service.Store, OnPermissionChanged, Unpair));
        }

        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(HasNoDevices));
        OnPropertyChanged(nameof(DeviceCountText));
    }

    private void Tick()
    {
        if (_offer is null)
        {
            return;
        }

        if (_offer.IsExpired)
        {
            _service.Server.ExpireOfferIfStale();
            return;
        }

        OfferExpiryText = _offer.ExpiresInText;
    }

    private static ImageSource? RenderQr(string link)
    {
        try
        {
            if (!QrCache.TryGetValue(link, out var image))
            {
                using var generator = new QRCodeGenerator();
                using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
                var png = new PngByteQRCode(data).GetGraphic(10);
                var bitmap = new BitmapImage();
                using var stream = new MemoryStream(png);
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                QrCache[link] = bitmap;
                image = bitmap;
            }

            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static readonly Dictionary<string, BitmapImage> QrCache = new(StringComparer.Ordinal);

    private void SetStatus(string text, string tone)
    {
        StatusText = text;
        StatusTone = tone;
    }

    private void Log(string text, string detail, bool highlight)
    {
        ActivityLogged?.Invoke(text, detail, highlight);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _service.Server.OfferChanged -= OnOfferChanged;
        _service.Server.PairingRequested -= OnPairingRequested;
        _service.Server.PairingPhoneConfirmed -= OnPairingPhoneConfirmed;
        _service.Server.PairingFinished -= OnPairingFinished;
        _service.Server.SessionAuthenticated -= OnSessionAuthenticated;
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

    public event PropertyChangedEventHandler? PropertyChanged;
}
