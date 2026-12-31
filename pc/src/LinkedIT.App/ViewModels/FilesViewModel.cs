using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using LinkedIT.Core;

namespace LinkedIT.App.ViewModels;

/// <summary>One row in the PC or phone browser.</summary>
public sealed record FileEntry(string Name, string Path, bool IsDirectory, long? Size = null)
{
    public string Glyph => IsDirectory ? "\uE8B7" : "\uE7C3";

    public string Detail => IsDirectory ? "Folder" : FormatSize(Size);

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

/// <summary>
/// The files panel: a two-pane browser. The left side is the PC, the right
/// side is the phone (listed through the files module over adb). Folders open
/// on double-click; files transfer to the other side on double-click or drag
/// and drop; dropping from Explorer onto the phone pane pushes files there.
/// </summary>
public sealed class FilesViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly Func<ModuleProcessHost?> _hostFactory;
    private readonly SemaphoreSlim _transfers = new(1, 1);
    private ModuleProcessHost? _host;
    private DeviceInfo? _selectedDevice;
    private string _pcPath = string.Empty;
    private string _pcPathInput = string.Empty;
    private string _phonePath = "/sdcard";
    private string _phonePathInput = "/sdcard";
    private string _status = "Pick a folder on either side, then drag and drop files between your PC and phone.";
    private bool _isBusy;
    private bool _isPhoneLoading;
    private bool _phoneLoadFailed;
    private int _phoneLoadVersion;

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
        PcUpCommand = new RelayCommand(GoUpPc);
        PcRefreshCommand = new RelayCommand(() => LoadPc(PcPath, announce: true));
        PcQuickCommand = new RelayCommand(parameter =>
        {
            if (parameter is string path)
            {
                LoadPc(path, announce: true);
            }
        });

        PhoneGoCommand = new AsyncRelayCommand(() => LoadPhoneAsync(PhonePathInput, announce: true));
        PhoneUpCommand = new AsyncRelayCommand(GoUpPhoneAsync);
        PhoneRefreshCommand = new AsyncRelayCommand(() => LoadPhoneAsync(PhonePath, announce: true));
        PhoneQuickCommand = new AsyncRelayCommand(parameter =>
            parameter is string path ? LoadPhoneAsync(path, announce: true) : Task.CompletedTask);

        var start = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(start) || !Directory.Exists(start))
        {
            start = Environment.CurrentDirectory;
        }

        LoadPc(start, announce: false);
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
        private set => Set(ref _isBusy, value);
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

    public bool PcEmptyVisible => PcEntries.Count == 0;

    public bool PhoneEmptyVisible => PhoneEntries.Count == 0;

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

    public ICommand PcGoCommand { get; }

    public ICommand PcUpCommand { get; }

    public ICommand PcRefreshCommand { get; }

    public ICommand PcQuickCommand { get; }

    public ICommand PhoneGoCommand { get; }

    public ICommand PhoneUpCommand { get; }

    public ICommand PhoneRefreshCommand { get; }

    public ICommand PhoneQuickCommand { get; }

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
    }

    public void LoadPc(string? path) => LoadPc(path, announce: true);

    private void LoadPc(string? path, bool announce)
    {
        var raw = string.IsNullOrWhiteSpace(path) ? PcPath : path.Trim().Trim('"');
        if (raw.Length == 0)
        {
            raw = PcPath;
        }

        try
        {
            raw = Environment.ExpandEnvironmentVariables(raw);
            var basePath = string.IsNullOrEmpty(PcPath) ? Environment.CurrentDirectory : PcPath;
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

            var ordered = entries
                .OrderByDescending(entry => entry.IsDirectory)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            PcEntries.Clear();
            foreach (var entry in ordered)
            {
                PcEntries.Add(entry);
            }

            PcPath = full;
            PcPathInput = full;
            OnPropertyChanged(nameof(PcEmptyVisible));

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

    private void GoUpPc()
    {
        var trimmed = PcPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = trimmed.Length == 0 ? null : Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(parent))
        {
            parent = Path.GetPathRoot(PcPath);
        }

        if (!string.IsNullOrEmpty(parent) &&
            !string.Equals(parent, PcPath, StringComparison.OrdinalIgnoreCase))
        {
            LoadPc(parent, announce: true);
        }
    }

    /// <summary>Lists a folder on the phone. Failures leave the previous folder displayed.</summary>
    public Task LoadPhoneAsync(string? path) => LoadPhoneAsync(path, announce: true);

    private async Task LoadPhoneAsync(string? path, bool announce)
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

            PhoneEntries.Clear();
            foreach (var entry in ordered)
            {
                PhoneEntries.Add(entry);
            }

            PhonePath = target;
            PhonePathInput = target;
            _phoneLoadFailed = false;
            OnPropertyChanged(nameof(PhoneEmptyVisible));
            OnPropertyChanged(nameof(PhoneEmptyText));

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

    private Task GoUpPhoneAsync()
    {
        if (PhonePath == "/")
        {
            return Task.CompletedTask;
        }

        var trimmed = PhonePath.TrimEnd('/');
        var index = trimmed.LastIndexOf('/');
        var parent = index <= 0 ? "/" : trimmed[..index];
        return LoadPhoneAsync(parent, announce: true);
    }

    /// <summary>Pushes local files or folders (from the PC pane or Explorer) into the phone's current folder.</summary>
    public async Task SendLocalPathsAsync(IReadOnlyList<string> localPaths)
    {
        if (localPaths.Count == 0)
        {
            Status = "Select one or more files or folders on the PC side first — or drag them onto the phone pane.";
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

            for (var i = 0; i < localPaths.Count; i++)
            {
                var local = localPaths[i].Trim().Trim('"');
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

                Status = localPaths.Count == 1
                    ? $"Sending {name}…"
                    : $"Sending {i + 1} of {localPaths.Count}: {name}…";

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
                : $"Sent {sent} of {localPaths.Count} to {PhonePath} · last error: {lastFailure}";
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

    /// <summary>Pulls phone files or folders into the PC's current folder.</summary>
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

        if (!Directory.Exists(PcPath))
        {
            Status = "Open a PC folder on the left first.";
            return;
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
                var localTarget = UniqueLocalPath(PcPath, entry.Name);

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

            LoadPc(PcPath, announce: false);

            Status = lastFailure is null
                ? $"Pulled {pulled} item{(pulled == 1 ? string.Empty : "s")} to {PcPath}"
                : $"Pulled {pulled} of {entries.Count} to {PcPath} · last error: {lastFailure}";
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
        var links = new List<QuickLink>();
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
