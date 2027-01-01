using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using LinkedIT.Core;

namespace LinkedIT.App.ViewModels;

/// <summary>One row in the PC or phone browser (folder, file, or drive).</summary>
public sealed record FileEntry(
    string Name,
    string Path,
    bool IsDirectory,
    long? Size = null,
    bool IsDrive = false,
    string? DetailText = null)
{
    public string Glyph => IsDrive ? DriveCatalog.DriveGlyph : IsDirectory ? "\uE8B7" : "\uE7C3";

    public string Detail => DetailText ?? (IsDirectory ? "Folder" : FormatSize(Size));

    private static string FormatSize(long? bytes)
    {
        if (bytes is not { } value)
        {
            return "File";
        }

        if (value < 1024)
        {
            return $"{value} B";
        }

        if (value < 1024L * 1024)
        {
            return $"{value / 1024.0:0.#} KB";
        }

        if (value < 1024L * 1024 * 1024)
        {
            return $"{value / (1024.0 * 1024):0.#} MB";
        }

        return $"{value / (1024.0 * 1024 * 1024):0.##} GB";
    }
}

/// <summary>A folder shortcut in a browser pane.</summary>
public sealed record QuickLink(string Label, string Path);

/// <summary>Which side of the Files view currently has the user's context.</summary>
public enum FilesPane
{
    Pc,
    Phone
}

/// <summary>
/// The files panel: an Explorer-style two-pane browser. The left side is the
/// PC (starting at "This PC" with every drive), the right side is the phone
/// (listed through the files module over adb). Double-click opens folders and
/// files, right-click offers Explorer-like actions, drag and drop transfers
/// between sides, and one context-aware button sends or pulls the selection.
/// </summary>
public sealed class FilesViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly Func<ModuleProcessHost?> _hostFactory;
    private readonly SemaphoreSlim _transfers = new(1, 1);
    private readonly NavigationHistory _pcHistory = new();
    private readonly NavigationHistory _phoneHistory = new();
    private ModuleProcessHost? _host;
    private DeviceInfo? _selectedDevice;
    private string _pcPath = string.Empty;
    private string _pcPathInput = string.Empty;
    private string _phonePath = "/sdcard";
    private string _phonePathInput = "/sdcard";
    private string _status = "Browse this PC and the phone side by side — double-click to open, right-click for actions, drag between panes.";
    private bool _isBusy;
    private bool _isPhoneLoading;
    private bool _phoneLoadFailed;
    private int _phoneLoadVersion;
    private FilesPane _activePane = FilesPane.Pc;
    private IReadOnlyList<FileEntry> _selectedPc = [];
    private IReadOnlyList<FileEntry> _selectedPhone = [];

    public FilesViewModel(
        ObservableCollection<DeviceInfo> devices,
        Func<ModuleProcessHost?> hostFactory)
    {
        Devices = devices;
        _hostFactory = hostFactory;

        PcQuickLinks = BuildPcQuickLinks();
        PhoneQuickLinks =
        [
            new QuickLink("Storage", "/sdcard"),
            new QuickLink("Download", "/sdcard/Download"),
            new QuickLink("DCIM", "/sdcard/DCIM"),
            new QuickLink("Pictures", "/sdcard/Pictures"),
            new QuickLink("Movies", "/sdcard/Movies"),
            new QuickLink("Music", "/sdcard/Music")
        ];

        PcGoCommand = new RelayCommand(() => LoadPc(PcPathInput, announce: true));
        PcBackCommand = new RelayCommand(GoBackPc);
        PcRefreshCommand = new RelayCommand(RefreshPc);
        PcQuickCommand = new RelayCommand(parameter =>
        {
            if (parameter is string path)
            {
                LoadPc(path, announce: true);
            }
        });

        PhoneGoCommand = new AsyncRelayCommand(() => LoadPhoneAsync(PhonePathInput, announce: true));
        PhoneBackCommand = new AsyncRelayCommand(GoBackPhoneAsync);
        PhoneUpCommand = new AsyncRelayCommand(GoUpPhoneAsync);
        PhoneRefreshCommand = new AsyncRelayCommand(() => LoadPhoneAsync(PhonePath, announce: true));
        PhoneQuickCommand = new AsyncRelayCommand(parameter =>
            parameter is string path ? LoadPhoneAsync(path, announce: true) : Task.CompletedTask);

        TransferCommand = new AsyncRelayCommand(TransferAsync);

        // Start at This PC with every drive listed.
        LoadPc(DriveCatalog.ThisPcLabel, announce: false);
    }

    public ObservableCollection<DeviceInfo> Devices { get; }

    public ObservableCollection<FileEntry> PcEntries { get; } = [];

    public ObservableCollection<FileEntry> PhoneEntries { get; } = [];

    public IReadOnlyList<QuickLink> PcQuickLinks { get; }

    public IReadOnlyList<QuickLink> PhoneQuickLinks { get; }

    public DeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (Set(ref _selectedDevice, value))
            {
                NotifyTransfer();
                _ = LoadPhoneAsync(PhonePath, announce: false);
            }
        }
    }

    public string PcPath
    {
        get => _pcPath;
        private set => Set(ref _pcPath, value);
    }

    public string PcPathInput
    {
        get => _pcPathInput;
        set => Set(ref _pcPathInput, value);
    }

    public string PhonePath
    {
        get => _phonePath;
        private set => Set(ref _phonePath, value);
    }

    public string PhonePathInput
    {
        get => _phonePathInput;
        set => Set(ref _phonePathInput, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                NotifyTransfer();
            }
        }
    }

    public bool IsPhoneLoading
    {
        get => _isPhoneLoading;
        private set
        {
            if (Set(ref _isPhoneLoading, value))
            {
                OnPropertyChanged(nameof(PhoneEmptyText));
            }
        }
    }

    public bool IsPcDrivesView =>
        string.Equals(PcPath, DriveCatalog.ThisPcLabel, StringComparison.OrdinalIgnoreCase);

    public bool CanPcBack => _pcHistory.CanGoBack;

    public bool CanPhoneBack => _phoneHistory.CanGoBack;

    public bool PcEmptyVisible => PcEntries.Count == 0;

    public bool PhoneEmptyVisible => PhoneEntries.Count == 0;

    public string PcEmptyText => IsPcDrivesView ? "No drives found." : "This folder is empty.";

    public string PhoneEmptyText
    {
        get
        {
            if (IsPhoneLoading)
            {
                return "Loading…";
            }

            if (SelectedDevice is null)
            {
                return "No phone connected. Plug in with USB debugging on, then press Refresh.";
            }

            if (!SelectedDevice.IsOnline)
            {
                return $"Phone is {SelectedDevice.State}.";
            }

            if (_phoneLoadFailed)
            {
                return "Couldn't list this folder — see the message below.";
            }

            return "This folder is empty.";
        }
    }

    public FilesPane ActivePane => _activePane;

    public IReadOnlyList<FileEntry> SelectedPcEntries => _selectedPc;

    public IReadOnlyList<FileEntry> SelectedPhoneEntries => _selectedPhone;

    /// <summary>Label of the one context-aware transfer button.</summary>
    public string TransferLabel => _activePane == FilesPane.Phone
        ? "← PULL TO PC"
        : "SEND TO PHONE →";

    public bool CanTransfer
    {
        get
        {
            if (IsBusy || SelectedDevice is not { IsOnline: true })
            {
                return false;
            }

            return _activePane == FilesPane.Phone
                ? _selectedPhone.Count > 0
                : _selectedPc.Any(entry => !entry.IsDrive);
        }
    }

    public string TransferHint
    {
        get
        {
            if (SelectedDevice is not { IsOnline: true })
            {
                return "Connect a phone with USB debugging on to transfer files.";
            }

            if (_activePane == FilesPane.Phone)
            {
                return _selectedPhone.Count == 0
                    ? "Select a file or folder on the phone side to pull it to the PC."
                    : $"Pull {_selectedPhone.Count} item{(_selectedPhone.Count == 1 ? string.Empty : "s")} to the PC folder.";
            }

            if (_selectedPc.Count == 0)
            {
                return "Select a file or folder on the PC side to send it to the phone.";
            }

            if (_selectedPc.All(entry => entry.IsDrive))
            {
                return "Open a drive and select files or folders inside it — a whole drive cannot be sent.";
            }

            return $"Send {_selectedPc.Count(e => !e.IsDrive)} item{(_selectedPc.Count(e => !e.IsDrive) == 1 ? string.Empty : "s")} to {PhonePath}.";
        }
    }

    public ICommand PcGoCommand { get; }

    public ICommand PcBackCommand { get; }

    public ICommand PcRefreshCommand { get; }

    public ICommand PcQuickCommand { get; }

    public ICommand PhoneGoCommand { get; }

    public ICommand PhoneBackCommand { get; }

    public ICommand PhoneUpCommand { get; }

    public ICommand PhoneRefreshCommand { get; }

    public ICommand PhoneQuickCommand { get; }

    public ICommand TransferCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when a user-initiated transfer finishes: (message, direction, isError).</summary>
    public event Action<string, string, bool>? ActivityLogged;

    /// <summary>Keeps the current phone if it is still attached; otherwise picks the first online one.</summary>
    public void SelectDefaultDevice()
    {
        var current = SelectedDevice;
        var next = Devices.FirstOrDefault(d => current is not null && d.Serial == current.Serial)
                   ?? Devices.FirstOrDefault(d => d.IsOnline)
                   ?? Devices.FirstOrDefault();
        SelectedDevice = next;
    }

    /// <summary>Called after the device list is refreshed: reload both panes.</summary>
    public async Task RefreshFromDevicesAsync()
    {
        LoadPc(PcPath, announce: false);
        await LoadPhoneAsync(PhonePath, announce: false);
        NotifyTransfer();
    }

    public void SetActivePane(FilesPane pane)
    {
        if (_activePane == pane)
        {
            return;
        }

        _activePane = pane;
        NotifyTransfer();
    }

    public void SetSelection(FilesPane pane, IReadOnlyList<FileEntry> items)
    {
        if (pane == FilesPane.Pc)
        {
            _selectedPc = items;
        }
        else
        {
            _selectedPhone = items;
        }

        NotifyTransfer();
    }

    public void ReportStatus(string message) => Status = message;

    public void LoadPc(string? path, bool announce = true) => NavigatePc(path, announce, recordHistory: true);

    private void RefreshPc()
    {
        if (IsPcDrivesView)
        {
            ShowThisPc(announce: true, recordHistory: false);
        }
        else
        {
            NavigatePc(PcPath, announce: true, recordHistory: false);
        }
    }

    private void GoBackPc()
    {
        if (!_pcHistory.TryGoBack(out var previous))
        {
            return;
        }

        NavigatePc(previous, announce: true, recordHistory: false);
    }

    private void NavigatePc(string? path, bool announce, bool recordHistory)
    {
        var raw = string.IsNullOrWhiteSpace(path)
            ? (string.IsNullOrEmpty(PcPath) ? DriveCatalog.ThisPcLabel : PcPath)
            : path.Trim().Trim('"');
        if (raw.Length == 0)
        {
            raw = DriveCatalog.ThisPcLabel;
        }

        if (string.Equals(raw, DriveCatalog.ThisPcLabel, StringComparison.OrdinalIgnoreCase))
        {
            ShowThisPc(announce, recordHistory);
            return;
        }

        try
        {
            raw = Environment.ExpandEnvironmentVariables(raw);

            // "D:" alone is ambiguous to Path.GetFullPath (it means the current folder on D:),
            // but a user typing a drive letter means the root of that drive.
            if (raw.Length == 2 && raw[1] == ':' && char.IsLetter(raw[0]))
            {
                raw += Path.DirectorySeparatorChar;
            }

            var basePath = IsPcDrivesView || string.IsNullOrEmpty(PcPath)
                ? Environment.CurrentDirectory
                : PcPath;
            var full = Path.GetFullPath(raw, basePath);
            if (File.Exists(full))
            {
                full = Path.GetDirectoryName(full) ?? full;
            }

            if (!Directory.Exists(full))
            {
                Status = $"PC folder not found: {raw}";
                PcPathInput = PcPath;
                return;
            }

            var previous = PcPath;
            var ordered = EnumeratePc(full);

            PcEntries.Clear();
            foreach (var entry in ordered)
            {
                PcEntries.Add(entry);
            }

            if (recordHistory &&
                !string.IsNullOrEmpty(previous) &&
                !string.Equals(previous, full, StringComparison.OrdinalIgnoreCase))
            {
                _pcHistory.Push(previous);
            }

            PcPath = full;
            PcPathInput = full;
            _selectedPc = [];
            OnPropertyChanged(nameof(PcEmptyVisible));
            OnPropertyChanged(nameof(PcEmptyText));
            OnPropertyChanged(nameof(IsPcDrivesView));
            OnPropertyChanged(nameof(CanPcBack));
            NotifyTransfer();

            if (announce)
            {
                Status = $"{ordered.Count} item{(ordered.Count == 1 ? string.Empty : "s")} in {full}";
            }
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException
                                       or PathTooLongException
                                       or System.Security.SecurityException)
        {
            Status = $"Cannot open PC folder '{raw}': {ex.Message}";
            PcPathInput = PcPath;
        }
    }

    private void ShowThisPc(bool announce, bool recordHistory)
    {
        var previous = PcPath;
        var drives = DriveCatalog.ListDrives();

        PcEntries.Clear();
        foreach (var drive in drives)
        {
            PcEntries.Add(new FileEntry(
                drive.Name,
                drive.RootPath,
                IsDirectory: true,
                IsDrive: true,
                DetailText: drive.Detail));
        }

        if (recordHistory &&
            !string.IsNullOrEmpty(previous) &&
            !string.Equals(previous, DriveCatalog.ThisPcLabel, StringComparison.OrdinalIgnoreCase))
        {
            _pcHistory.Push(previous);
        }

        PcPath = DriveCatalog.ThisPcLabel;
        PcPathInput = DriveCatalog.ThisPcLabel;
        _selectedPc = [];
        OnPropertyChanged(nameof(PcEmptyVisible));
        OnPropertyChanged(nameof(PcEmptyText));
        OnPropertyChanged(nameof(IsPcDrivesView));
        OnPropertyChanged(nameof(CanPcBack));
        NotifyTransfer();

        if (announce)
        {
            Status = $"{drives.Count} drive{(drives.Count == 1 ? string.Empty : "s")} on this PC";
        }
    }

    private static List<FileEntry> EnumeratePc(string full)
    {
        var entries = new List<FileEntry>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = 0
        };

        foreach (var info in new DirectoryInfo(full).EnumerateFileSystemInfos("*", options))
        {
            try
            {
                var isDirectory = (info.Attributes & FileAttributes.Directory) != 0;
                long? size = null;
                if (!isDirectory && info is FileInfo fileInfo)
                {
                    size = fileInfo.Length;
                }

                entries.Add(new FileEntry(info.Name, info.FullName, isDirectory, size));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // One unreadable entry should not hide the rest of the folder.
            }
        }

        return entries
            .OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Lists a folder on the phone. Failures leave the previous folder displayed.</summary>
    public Task LoadPhoneAsync(string? path, bool announce = true) =>
        LoadPhoneCoreAsync(path, announce, recordHistory: true);

    private async Task LoadPhoneCoreAsync(string? path, bool announce, bool recordHistory)
    {
        var target = NormalizeRemote(path ?? PhonePath);
        var version = ++_phoneLoadVersion;

        if (!TryGetOnlineDevice(out var device, out var deviceError))
        {
            IsPhoneLoading = false;
            FailPhoneLoad(deviceError);
            return;
        }

        IsPhoneLoading = true;

        try
        {
            var host = EnsureHost();
            var result = await host.SendAsync("files.list", new
            {
                serial = device.Serial,
                path = target
            });

            // A newer navigation (another click or device switch) wins.
            if (version != _phoneLoadVersion)
            {
                return;
            }

            var entries = new List<FileEntry>();
            if (result.TryGetProperty("entries", out var list) &&
                list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nameNode)
                        ? nameNode.GetString() ?? string.Empty
                        : string.Empty;
                    if (name.Length == 0)
                    {
                        continue;
                    }

                    var isDirectory = item.TryGetProperty("isDirectory", out var dirNode) &&
                                      dirNode.ValueKind == JsonValueKind.True;
                    var full = target == "/" ? "/" + name : target + "/" + name;
                    entries.Add(new FileEntry(name, full, isDirectory));
                }
            }

            var ordered = entries
                .OrderByDescending(entry => entry.IsDirectory)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var previous = PhonePath;

            PhoneEntries.Clear();
            foreach (var entry in ordered)
            {
                PhoneEntries.Add(entry);
            }

            if (recordHistory &&
                !string.IsNullOrEmpty(previous) &&
                !string.Equals(previous, target, StringComparison.Ordinal))
            {
                _phoneHistory.Push(previous);
            }

            PhonePath = target;
            PhonePathInput = target;
            _phoneLoadFailed = false;
            _selectedPhone = [];
            OnPropertyChanged(nameof(PhoneEmptyVisible));
            OnPropertyChanged(nameof(PhoneEmptyText));
            OnPropertyChanged(nameof(CanPhoneBack));
            NotifyTransfer();

            if (announce)
            {
                Status = $"{ordered.Count} item{(ordered.Count == 1 ? string.Empty : "s")} in {target} on phone";
            }
        }
        catch (Exception ex)
        {
            if (version != _phoneLoadVersion)
            {
                return;
            }

            FailPhoneLoad($"Cannot open {target} on phone: {ex.Message}");
        }
        finally
        {
            if (version == _phoneLoadVersion)
            {
                IsPhoneLoading = false;
            }
        }
    }

    private void FailPhoneLoad(string message)
    {
        // Keep the folder that is already displayed; only the path box and
        // the status message reflect the failed navigation.
        _phoneLoadFailed = true;
        PhonePathInput = PhonePath;
        Status = message;
        OnPropertyChanged(nameof(PhoneEmptyVisible));
        OnPropertyChanged(nameof(PhoneEmptyText));
    }

    private Task GoBackPhoneAsync()
    {
        if (!_phoneHistory.TryGoBack(out var previous))
        {
            return Task.CompletedTask;
        }

        return LoadPhoneCoreAsync(previous, announce: true, recordHistory: false);
    }

    private Task GoUpPhoneAsync()
    {
        if (PhonePath == "/")
        {
            return Task.CompletedTask;
        }

        var trimmed = PhonePath.TrimEnd('/');
        var index = trimmed.LastIndexOf('/');
        var parent = index <= 0 ? "/" : trimmed[..index];
        return LoadPhoneAsync(parent);
    }

    /// <summary>Double-click on the PC side: folders/drives open, files open in their default app (never sent).</summary>
    public void OpenLocalEntry(FileEntry entry)
    {
        if (entry.IsDirectory)
        {
            LoadPc(entry.Path);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(entry.Path) { UseShellExecute = true });
            Status = $"Opened {entry.Name} in its default Windows app";
        }
        catch (Exception ex)
        {
            Status = $"Cannot open {entry.Name}: {ex.Message}";
        }
    }

    /// <summary>Double-click on the phone side: folders enter, files pull to the PC and open.</summary>
    public async Task OpenPhoneEntryAsync(FileEntry entry)
    {
        if (entry.IsDirectory)
        {
            await LoadPhoneAsync(entry.Path);
            return;
        }

        await PullAndOpenAsync(entry);
    }

    /// <summary>Pulls one phone file to the current PC folder (or Received when at This PC) and opens it.</summary>
    public async Task PullAndOpenAsync(FileEntry entry)
    {
        if (!TryGetOnlineDevice(out var device, out var deviceError))
        {
            Status = deviceError;
            return;
        }

        var targetDir = IsPcDrivesView
            ? Path.Combine(Path.GetTempPath(), "LinkedIT", "Received")
            : PcPath;

        try
        {
            Directory.CreateDirectory(targetDir);
        }
        catch (Exception ex)
        {
            Status = $"Cannot create {targetDir}: {ex.Message}";
            return;
        }

        var localTarget = UniqueLocalPath(targetDir, entry.Name);
        await _transfers.WaitAsync();
        IsBusy = true;

        try
        {
            var host = EnsureHost();
            Status = $"Pulling {entry.Name}…";
            await host.SendAsync("files.pull", new
            {
                serial = device.Serial,
                remotePath = entry.Path,
                localPath = localTarget
            });

            if (!IsPcDrivesView)
            {
                NavigatePc(PcPath, announce: false, recordHistory: false);
            }

            Status = $"Pulled {entry.Name} to {targetDir} and opened it";
            ActivityLogged?.Invoke(Status, "Phone → PC", false);
            Process.Start(new ProcessStartInfo(localTarget) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Status = $"Cannot open {entry.Name}: {ex.Message}";
            ActivityLogged?.Invoke(Status, "Phone → PC", true);
        }
        finally
        {
            IsBusy = false;
            _transfers.Release();
        }
    }

    /// <summary>Pushes local files or folders (from the PC pane or Explorer) into the phone's current folder.</summary>
    public async Task SendLocalPathsAsync(IReadOnlyList<string> localPaths)
    {
        if (localPaths.Count == 0)
        {
            Status = "Select one or more files or folders on the PC side first — or drag them onto the phone pane.";
            return;
        }

        var sendable = new List<string>();
        var skippedDrive = false;
        foreach (var raw in localPaths)
        {
            var local = (raw ?? string.Empty).Trim().Trim('"');
            if (local.Length == 0)
            {
                continue;
            }

            if (IsDriveRoot(local))
            {
                skippedDrive = true;
                continue;
            }

            sendable.Add(local);
        }

        if (sendable.Count == 0)
        {
            Status = skippedDrive
                ? "Drives can't be sent to the phone — open a folder and select items inside it."
                : "Select one or more files or folders on the PC side first — or drag them onto the phone pane.";
            return;
        }

        if (!TryGetOnlineDevice(out var device, out var deviceError))
        {
            Status = deviceError;
            return;
        }

        await _transfers.WaitAsync();
        IsBusy = true;
        var sent = 0;
        string? lastFailure = null;

        try
        {
            var host = EnsureHost();
            var remoteDir = PhonePath.EndsWith('/') ? PhonePath : PhonePath + "/";

            for (var i = 0; i < sendable.Count; i++)
            {
                var local = sendable[i];
                var name = Path.GetFileName(
                    local.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (name.Length == 0)
                {
                    name = local;
                }

                if (!File.Exists(local) && !Directory.Exists(local))
                {
                    lastFailure = $"not found: {local}";
                    continue;
                }

                Status = sendable.Count == 1
                    ? $"Sending {name}…"
                    : $"Sending {i + 1} of {sendable.Count}: {name}…";

                try
                {
                    await host.SendAsync("files.push", new
                    {
                        serial = device.Serial,
                        localPath = local,
                        remotePath = remoteDir
                    });
                    sent++;
                }
                catch (Exception ex)
                {
                    lastFailure = $"{name}: {ex.Message}";
                }
            }

            await LoadPhoneAsync(PhonePath, announce: false);

            Status = lastFailure is null
                ? $"Sent {sent} item{(sent == 1 ? string.Empty : "s")} to {PhonePath}"
                : $"Sent {sent} of {sendable.Count} to {PhonePath} · last error: {lastFailure}";
            ActivityLogged?.Invoke(Status, "PC → Phone", lastFailure is not null);
        }
        catch (Exception ex)
        {
            Status = $"Files error: {ex.Message}";
            ActivityLogged?.Invoke(Status, "PC → Phone", true);
        }
        finally
        {
            IsBusy = false;
            _transfers.Release();
        }
    }

    /// <summary>Pulls phone files or folders into the PC's current folder (Downloads when at This PC).</summary>
    public async Task PullEntriesAsync(IReadOnlyList<FileEntry> entries)
    {
        if (entries.Count == 0)
        {
            Status = "Select one or more files or folders on the phone side first — or drag them onto the PC pane.";
            return;
        }

        if (!TryGetOnlineDevice(out var device, out var deviceError))
        {
            Status = deviceError;
            return;
        }

        var targetDir = IsPcDrivesView ? GetPullFallbackFolder() : PcPath;
        if (!Directory.Exists(targetDir))
        {
            try
            {
                Directory.CreateDirectory(targetDir);
            }
            catch (Exception ex)
            {
                Status = $"Cannot open PC folder '{targetDir}': {ex.Message}";
                return;
            }
        }

        await _transfers.WaitAsync();
        IsBusy = true;
        var pulled = 0;
        string? lastFailure = null;

        try
        {
            var host = EnsureHost();

            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var localTarget = UniqueLocalPath(targetDir, entry.Name);

                Status = entries.Count == 1
                    ? $"Pulling {entry.Name}…"
                    : $"Pulling {i + 1} of {entries.Count}: {entry.Name}…";

                try
                {
                    await host.SendAsync("files.pull", new
                    {
                        serial = device.Serial,
                        remotePath = entry.Path,
                        localPath = localTarget
                    });
                    pulled++;
                }
                catch (Exception ex)
                {
                    lastFailure = $"{entry.Name}: {ex.Message}";
                }
            }

            if (!IsPcDrivesView)
            {
                NavigatePc(PcPath, announce: false, recordHistory: false);
            }

            Status = lastFailure is null
                ? $"Pulled {pulled} item{(pulled == 1 ? string.Empty : "s")} to {targetDir}"
                : $"Pulled {pulled} of {entries.Count} to {targetDir} · last error: {lastFailure}";
            ActivityLogged?.Invoke(Status, "Phone → PC", lastFailure is not null);
        }
        catch (Exception ex)
        {
            Status = $"Files error: {ex.Message}";
            ActivityLogged?.Invoke(Status, "Phone → PC", true);
        }
        finally
        {
            IsBusy = false;
            _transfers.Release();
        }
    }

    private async Task TransferAsync()
    {
        if (_activePane == FilesPane.Phone)
        {
            await PullEntriesAsync(_selectedPhone);
        }
        else
        {
            await SendLocalPathsAsync(_selectedPc.Where(entry => !entry.IsDrive).Select(entry => entry.Path).ToList());
        }
    }

    public void Dispose()
    {
        _host?.Dispose();
        _host = null;
    }

    private ModuleProcessHost EnsureHost() =>
        _host ??= _hostFactory()
            ?? throw new InvalidOperationException(
                "files module is not installed (expected modules/files).");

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

    private void NotifyTransfer()
    {
        OnPropertyChanged(nameof(TransferLabel));
        OnPropertyChanged(nameof(CanTransfer));
        OnPropertyChanged(nameof(TransferHint));
    }

    private static bool IsDriveRoot(string path)
    {
        if (path.Length == 2 && path[1] == ':' && char.IsLetter(path[0]))
        {
            return true;
        }

        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        return string.Equals(
            root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string GetPullFallbackFolder()
    {
        var downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
        try
        {
            Directory.CreateDirectory(downloads);
            return downloads;
        }
        catch (Exception)
        {
            return Path.GetTempPath();
        }
    }

    private static string NormalizeRemote(string? path)
    {
        var value = (path ?? string.Empty).Trim().Replace('\\', '/');
        if (value.Length == 0)
        {
            return "/sdcard";
        }

        if (!value.StartsWith('/'))
        {
            value = "/" + value;
        }

        while (value.Contains("//", StringComparison.Ordinal))
        {
            value = value.Replace("//", "/", StringComparison.Ordinal);
        }

        if (value.Length > 1)
        {
            value = value.TrimEnd('/');
        }

        return value.Length == 0 ? "/" : value;
    }

    private static string UniqueLocalPath(string directory, string name)
    {
        var candidate = Path.Combine(directory, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate))
        {
            return candidate;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        if (stem.Length == 0)
        {
            stem = name;
            extension = string.Empty;
        }

        for (var i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{stem}-{Guid.NewGuid():N}{extension}");
    }

    private static IReadOnlyList<QuickLink> BuildPcQuickLinks()
    {
        var links = new List<QuickLink>
        {
            new("This PC", DriveCatalog.ThisPcLabel)
        };
        Add(links, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Home");
        Add(links, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop");
        Add(links, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "Downloads");
        Add(links, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents");
        return links;
    }

    private static void Add(List<QuickLink> links, string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        if (links.Any(link => string.Equals(link.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        links.Add(new QuickLink(label, path));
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
