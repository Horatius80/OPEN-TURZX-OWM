// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using OpenTurzx.Core.Transports;
using OpenTurzx.Core.Video;

namespace OpenTurzx.App.ViewModels;

// S20 seam: device file/storage operations (S01 file ops 110/111, play 120/140). Fakes only in tests.
public interface IDeviceFileOps
{
    // Null = failure (connect/read error).
    Task<DeviceStorage?> ReadStorageAsync(string id);
    // Names in device order; empty on empty reply or failed connect.
    Task<IReadOnlyList<string>> ListAsync(string id, string root);
    Task<bool> UploadAsync(string id, string root, string localPath);
    // Null = unknown: no such query on this link, or it failed.
    Task<DeviceFit?> QueryFitAsync(string id, string root, string localPath) => Task.FromResult<DeviceFit?>(null);
    // allowPurge = the user agreed that videos may be deleted to make room.
    Task<bool> UploadAsync(string id, string root, string localPath, bool allowPurge) => UploadAsync(id, root, localPath);
    Task<bool> DeleteAsync(string id, string root, string name);
    Task<bool> PlayAsync(string id, string root, string name);
    Task StopAsync(string id);
    // False when the link has no file ops (207/WCH/HID): the sub-page disables file controls.
    bool IsSupported(string id);
    // A-054: clears the device video buffer. False = failed or the transport has no such operation.
    Task<bool> ClearCacheAsync(string id) => Task.FromResult(false);
}

public interface IDeviceFilePicker
{
    // Null = cancelled.
    string? PickUploadFile();
}

// Fits an image to the panel before upload. Returns the file to send; null = failed.
public interface IImageFitter
{
    string? FitToPanel(string localPath, int w, int h);
}

// One file operation per panel, shared by all view models of that panel.
public sealed class DevicePanelBusy
{
    private readonly HashSet<string> _ids = new();
    public event Action<string>? Changed;
    public bool IsBusy(string id) => _ids.Contains(id);

    public bool TryEnter(string id)
    {
        if (!_ids.Add(id)) return false;
        Changed?.Invoke(id);
        return true;
    }

    public void Exit(string id)
    {
        if (_ids.Remove(id)) Changed?.Invoke(id);
    }
}

// S20 device sub-page "Zarizeni". Strings are lang keys (dev.sub.*); the view localizes them.
public sealed class DeviceSubPageViewModel : INotifyPropertyChanged
{
    private static readonly Regex NameRule = new("^[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
    private static readonly string[] Images = { ".jpg", ".jpeg", ".bmp", ".png" };
    private static readonly string[] Videos = { ".mp4", ".gif", ".h264" };
    // HW-CHECK (S20 GAP-3): reserved block subtracted from internal "used"; unknown until measured on hardware.
    private const long ReservedInternalBytes = 0;

    private readonly string _id;
    private readonly IDeviceSource _devices;
    private readonly IDeviceSettingsStore _store;
    private readonly ILiveDeviceSink _sink;
    private readonly IDeviceFileOps _ops;
    private readonly IDeviceFilePicker _picker;
    private readonly IDialogService _dialogs;
    private readonly Func<string, string> _text;
    private readonly IDeviceThemeLists? _themeLists;
    private bool _family207;
    private string _panelName;
    private readonly IImageFitter? _fitter;
    private readonly IVideoToolHost? _videoHost;
    private string? _selectedThemeKey;
    private DeviceSettingsDto _settings;
    private DeviceStorage? _storage;
    private bool _attached;
    private bool _detached;
    private readonly DevicePanelBusy _panelBusy;
    private int _rootIndex = -1;
    private int _startMode;
    private int _sleepMinutes;
    private bool _flip;
    private string? _statusKey;
    private string? _selectedFile;
    private IReadOnlyList<string> _files = Array.Empty<string>();

    public DeviceSubPageViewModel(DeviceInfo info, IDeviceSource devices, IDeviceSettingsStore store, ILiveDeviceSink sink,
        IDeviceFileOps ops, IDeviceFilePicker picker, IDialogService dialogs, Func<string, string>? text = null,
        IDeviceThemeLists? themeLists = null, IImageFitter? fitter = null,
        IVideoToolHost? videoHost = null, DevicePanelBusy? busy = null)
    {
        _id = info.Id;
        _devices = devices;
        _store = store;
        _sink = sink;
        _ops = ops;
        _picker = picker;
        _dialogs = dialogs;
        _text = text ?? (k => k);
        _themeLists = themeLists;
        _fitter = fitter;
        _videoHost = videoHost;
        _panelName = info.PanelName ?? info.Name;
        var list = themeLists?.Get(_id);
        ThemeItems = list?.Items ?? Array.Empty<DeviceThemeItem>();
        _selectedThemeKey = list?.SelectedKey;
        _family207 = IsFamily207(_panelName);
        _storage = info.Storage;
        _attached = IsAttached(info);
        _settings = store.Load(_id);
        _startMode = _settings.StartMode;
        _sleepMinutes = _settings.SleepDelayMin;
        _flip = _settings.Flip != 0;
        devices.Changed += OnDevicesChanged;
        _panelBusy = busy ?? new();
        _panelBusy.Changed += OnPanelBusyChanged;
        RefreshStorageCommand = new DelegateCommand(() => _ = RefreshStorageAsync(), () => FileOpsEnabled);
        RestartCommand = new DelegateCommand(() => _ = RestartAsync(), () => RestartEnabled);
        SaveCommand = new DelegateCommand(Save);
        ReloadCommand = new DelegateCommand(() => _ = ReloadAsync(), () => FileOpsEnabled);
        UploadCommand = new DelegateCommand(() => _ = UploadAsync(), () => WriteOpsEnabled);
        DeleteCommand = new DelegateCommand(() => _ = DeleteAsync(), () => WriteOpsEnabled);
        PlayCommand = new DelegateCommand(() => _ = PlayAsync(), () => WriteOpsEnabled);
        StopCommand = new DelegateCommand(() => _ = StopAsync(), () => WriteOpsEnabled);
        ClearCacheCommand = new DelegateCommand(() => _ = ClearCacheAsync(), () => WriteOpsEnabled && ClearCacheVisible);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // Raised when the device disconnects while the page is open (CEO decision): the view returns to the Device page.
    public event EventHandler? ReturnRequested;

    public System.Windows.Input.ICommand RefreshStorageCommand { get; }
    public System.Windows.Input.ICommand RestartCommand { get; }
    public System.Windows.Input.ICommand SaveCommand { get; }
    public System.Windows.Input.ICommand ReloadCommand { get; }
    public System.Windows.Input.ICommand UploadCommand { get; }
    public System.Windows.Input.ICommand DeleteCommand { get; }
    public System.Windows.Input.ICommand PlayCommand { get; }
    public System.Windows.Input.ICommand StopCommand { get; }
    public System.Windows.Input.ICommand ClearCacheCommand { get; }

    // A running theme does NOT disable the page (S20 sec 3); only no device or a running device operation does.
    public bool ActionsEnabled => _attached && !_detached && !_panelBusy.IsBusy(_id);
    public bool FileOpsEnabled => ActionsEnabled && _ops.IsSupported(_id);
    // These send a device stop or reboot, which would kill a running theme.
    public bool WriteOpsEnabled => FileOpsEnabled && !_sink.IsRunning(_id);
    public bool RestartEnabled => ActionsEnabled && !_sink.IsRunning(_id);
    public bool UpdateRomEnabled => false; // CEO decision: ROM update deferred
    public bool StartModeNoteVisible => true;
    public bool ClearCacheVisible => !_family207 && _ops.IsSupported(_id); // A-054
    public bool FlipVisible => !_family207; // A-068
    public string? StatusKey => _statusKey;

    public int StartMode { get => _startMode; set => Set(ref _startMode, value, nameof(StartMode)); }
    public int SleepMinutes { get => _sleepMinutes; set => Set(ref _sleepMinutes, value, nameof(SleepMinutes)); }
    public bool AlbumFlip { get => _flip; set => Set(ref _flip, value, nameof(AlbumFlip)); }

    public IReadOnlyList<DeviceThemeItem> ThemeItems { get; }

    public string? SelectedThemeKey
    {
        get => _selectedThemeKey;
        set
        {
            if (value == _selectedThemeKey || !ThemeItems.Any(i => i.Key == value)) return;
            _selectedThemeKey = value;
            _themeLists!.Remember(_id, value!);
            _sink.ApplyTheme(_id, value);
            Raise(nameof(SelectedThemeKey));
        }
    }

    public IReadOnlyList<string> StorageLines
    {
        get
        {
            if (_storage is not { } s) return new[] { _text("dev.sub.storage.placeholder") };
            var lines = new List<string>
            {
                Line("dev.sub.storage.int.total", s.InternalTotal),
                Line("dev.sub.storage.int.used", Math.Max(0, s.InternalUsed - ReservedInternalBytes)),
                Line("dev.sub.storage.int.free", s.InternalFree ?? (s.InternalTotal - s.InternalUsed)),
                Line("dev.sub.storage.sd.total", s.SdTotal),
                Line("dev.sub.storage.sd.used", s.SdUsed),
                Line("dev.sub.storage.sd.free", s.SdFree ?? (s.SdTotal - s.SdUsed)),
                s.RomText,
            };
            return lines;
        }
    }

    // SD roots hidden when the device reports no card (CEO decision).
    public IReadOnlyList<string> Roots =>
        _storage is { SdTotal: > 0 }
            ? new[] { @"internal\Video\", @"internal\Image\", @"Karta SD\Video\", @"Karta SD\Obrazky\" }
            : new[] { @"internal\Video\", @"internal\Image\" };

    public IReadOnlyList<string> Files => _files;

    public string? SelectedFile
    {
        get => _selectedFile;
        set => Set(ref _selectedFile, value, nameof(SelectedFile));
    }

    public async Task RefreshStorageAsync()
    {
        if (!ActionsEnabled) return;
        await RunAsync(async () =>
        {
            var s = await _ops.ReadStorageAsync(_id);
            if (s is null) { await ShowNoticeAsync("dev.sub.err.path"); return; }
            _storage = s;
            Raise(nameof(StorageLines), nameof(Roots));
        });
    }

    public async Task ClearCacheAsync()
    {
        if (!WriteOpsEnabled || !ClearCacheVisible) return;
        var yes = await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Confirm", "dev.sub.clear.title", "dev.sub.clear.msg", DialogButton.Cancel));
        if (!yes || !WriteOpsEnabled) return; // device left, busy or theme started while the dialog was open
        await RunAsync(async () =>
        {
            if (await _ops.ClearCacheAsync(_id)) SetStatus("dev.sub.saved");
            else await ShowNoticeAsync("dev.sub.err.path");
        });
    }

    public async Task RestartAsync()
    {
        if (!RestartEnabled) return;
        var yes = await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Confirm", "dev.sub.restart.title", "dev.sub.restart.msg", DialogButton.Cancel));
        if (yes && RestartEnabled) _sink.Reboot(_id);
    }

    public void Save()
    {
        if (!ActionsEnabled) return;
        _settings = _settings with { StartMode = _startMode, SleepDelayMin = _sleepMinutes, Flip = _flip ? 1 : 0 };
        _store.Save(_id, _settings);
        var sent = _sink.ApplyPersistentConfig(_id, _settings.Brightness, _startMode, _settings.Flip, _sleepMinutes);
        SetStatus(sent ? "dev.sub.saved" : "dev.sub.saved.local");
    }

    public async Task SelectRootAsync(int index)
    {
        _rootIndex = index;
        await ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        if (!ActionsEnabled || Root is null) return;
        await RunAsync(LoadFilesAsync);
    }

    public async Task UploadAsync()
    {
        if (!WriteOpsEnabled) return;
        if (Root is not { } root) { await ShowNoticeAsync("dev.sub.err.noroot"); return; }
        var path = _picker.PickUploadFile();
        if (path is null || !WriteOpsEnabled) return;
        var name = System.IO.Path.GetFileName(path);
        if (!NameRule.IsMatch(name)) { await ShowNoticeAsync("dev.sub.err.name"); return; }
        var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        var image = Array.IndexOf(Images, ext) >= 0;
        if (!image && Array.IndexOf(Videos, ext) < 0) { await ShowNoticeAsync("dev.sub.err.format"); return; }
        string? copy = null;
        await RunAsync(async () =>
        {
            try
            {
                var file = image ? FitImage(path) : await Task.Run(() => ConvertVideo(path));
                copy = file != path ? file : null;
                if (file is null) { await ShowNoticeAsync("dev.sub.err.upload"); return; }
                var fit = await _ops.QueryFitAsync(_id, root, file);
                if (fit == DeviceFit.NoRoom) { await ShowNoticeAsync("dev.sub.err.noroom"); return; }
                if (fit == DeviceFit.FitsAfterPurge)
                {
                    var yes = await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Confirm", "dev.sub.purge.title", "dev.sub.purge.msg", DialogButton.Cancel, "dlg.btn.yes", "dlg.btn.no"));
                    if (!yes || !_attached || _detached || _sink.IsRunning(_id)) return; // device left or theme started while the dialog was open
                }
                if (!await _ops.UploadAsync(_id, root, file, fit == DeviceFit.FitsAfterPurge)) { await ShowNoticeAsync("dev.sub.err.upload"); return; }
                await LoadFilesAsync();
            }
            catch (Exception)
            {
                await ShowNoticeAsync("dev.sub.err.upload");
            }
            finally
            {
                DeleteFittedCopy(copy);
            }
        });
    }

    // The resized or converted copy (and its then empty folder) is temporary; a failed cleanup must not change the upload result.
    private static void DeleteFittedCopy(string? copy)
    {
        if (copy is null) return;
        try
        {
            if (File.Exists(copy)) File.Delete(copy);
            var dir = System.IO.Path.GetDirectoryName(copy);
            if (dir != null && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception)
        {
        }
    }

    // Unfitted when there is no fitter or the panel size is unknown; null = the fit failed.
    private string? FitImage(string path) =>
        _fitter is not null && DisplayModelTable.ByName(_panelName) is { Width: > 0, Height: > 0 } m
            ? _fitter.FitToPanel(path, m.Width, m.Height)
            : path;

    // Unconverted when there is no video host or the panel size is unknown; null = the conversion failed.
    private string? ConvertVideo(string path)
    {
        if (_videoHost is null || DisplayModelTable.ByName(_panelName) is not { Width: > 0, Height: > 0 } m) return path;
        var runDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OpenTurzx", "video", Guid.NewGuid().ToString("N"));
        string? result = null;
        try
        {
            var runner = new VideoImportRunner(_videoHost, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));
            var run = runner.Import(path, m.Width, m.Height, DateTime.Now, runDir, null);
            if (!run.Success) return null;
            if (run.Kind == VideoImportKind.UseInPlace) return result = path;
            // The device file keeps the picked name, not the planner's time-stamped one.
            var named = System.IO.Path.Combine(runDir, System.IO.Path.GetFileName(path));
            File.Move(run.FinalPath!, named, overwrite: true);
            return result = named;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            // A converted file is removed after the upload (DeleteFittedCopy); otherwise nothing here is needed.
            if (result is null || result == path)
            {
                try
                {
                    if (Directory.Exists(runDir)) Directory.Delete(runDir, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine("ConvertVideo cleanup: " + ex);
                }
            }
        }
    }

    public async Task DeleteAsync()
    {
        if (!WriteOpsEnabled || Root is not { } root || _selectedFile is not { } name) return;
        // T1017 (user decision 2026-12-26, approved overview-1/2.png): Ok label = dev.sub.delete ("Smazat"/"Delete").
        var yes = await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Confirm", "dev.sub.delete.title", "dev.sub.delete.msg:1", DialogButton.Cancel, "dev.sub.delete"));
        if (!yes || !WriteOpsEnabled) return;
        await RunAsync(async () =>
        {
            if (!await _ops.DeleteAsync(_id, root, name)) { await ShowNoticeAsync("dev.sub.err.delete"); return; }
            await LoadFilesAsync();
        });
    }

    public async Task PlayAsync()
    {
        if (!WriteOpsEnabled || Root is not { } root || _selectedFile is not { } name) return;
        var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        var video = ext is ".mp4" or ".h264";
        if (!video && Array.IndexOf(Images, ext) < 0) { await ShowNoticeAsync("dev.sub.err.format"); return; }
        await RunAsync(async () =>
        {
            _sink.ApplyBrightness(_id, _store.Load(_id).Brightness);
            var ok = await _ops.PlayAsync(_id, root, name);
            if (ok) SetStatus("dev.sub.played");
            else await ShowNoticeAsync(video ? "dev.sub.err.video" : "dev.sub.err.image");
        });
    }

    public async Task StopAsync()
    {
        if (!WriteOpsEnabled) return;
        await RunAsync(() => _ops.StopAsync(_id));
    }

    private string? Root => _rootIndex >= 0 && _rootIndex < Roots.Count ? Roots[_rootIndex] : null;

    private async Task LoadFilesAsync()
    {
        _files = await _ops.ListAsync(_id, Root!);
        _selectedFile = null;
        Raise(nameof(Files), nameof(SelectedFile));
    }

    // All page controls are disabled while a device operation runs, also on failure.
    private async Task RunAsync(Func<Task> op)
    {
        if (!_panelBusy.TryEnter(_id)) return;
        try { await op(); }
        finally { _panelBusy.Exit(_id); }
    }

    private void OnPanelBusyChanged(string id)
    {
        if (id == _id) RaiseEnabled();
    }

    // Command-bound buttons also need CanExecuteChanged, or a page opened while busy stays disabled.
    private void RaiseEnabled()
    {
        Raise(nameof(ActionsEnabled), nameof(FileOpsEnabled), nameof(WriteOpsEnabled), nameof(RestartEnabled));
        foreach (var command in new[] { RefreshStorageCommand, RestartCommand, ReloadCommand, UploadCommand, DeleteCommand, PlayCommand, StopCommand, ClearCacheCommand })
            ((DelegateCommand)command).RaiseCanExecuteChanged();
    }

    private string Line(string key, long bytes) => _text(key) + ":" + Size(bytes);

    // "#0.00" current culture; up to 1 GiB in MiB, above in GiB, unit attached.
    private static string Size(long bytes) =>
        bytes <= 1L << 30
            ? (bytes / 1048576.0).ToString("0.00", CultureInfo.CurrentCulture) + "MiB"
            : (bytes / 1073741824.0).ToString("0.00", CultureInfo.CurrentCulture) + "GiB";

    internal static bool IsFamily207(string? name) => name?.Contains("207", StringComparison.Ordinal) == true;

    private static bool IsAttached(DeviceInfo i) => i.State is not (DeviceConnectionState.Off or DeviceConnectionState.Disconnected);

    // A closed page stops listening; _attached is kept so Attach can still report a device that left meanwhile.
    public void Detach()
    {
        if (_detached) return;
        _detached = true;
        _devices.Changed -= OnDevicesChanged;
        _panelBusy.Changed -= OnPanelBusyChanged;
    }

    public void Attach()
    {
        if (!_detached) return;
        _detached = false;
        _devices.Changed += OnDevicesChanged;
        _panelBusy.Changed += OnPanelBusyChanged;
        RaiseEnabled();
        OnDevicesChanged(this, EventArgs.Empty);
    }

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        var info = _devices.Devices.FirstOrDefault(d => d.Id == _id);
        var attached = info is not null && IsAttached(info);
        if (info is not null)
        {
            _panelName = info.PanelName ?? info.Name;
            var family207 = IsFamily207(_panelName);
            if (family207 != _family207)
            {
                _family207 = family207;
                Raise(nameof(ClearCacheVisible), nameof(FlipVisible));
            }
        }
        if (attached == _attached) return;
        _attached = attached;
        Raise(nameof(ActionsEnabled), nameof(FileOpsEnabled), nameof(WriteOpsEnabled), nameof(RestartEnabled));
        if (!attached) ReturnRequested?.Invoke(this, EventArgs.Empty);
    }

    // Device errors are OK-only pop-ups; the status bar carries success messages only.
    private async Task ShowNoticeAsync(string messageKey)
    {
        try
        {
            await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Notice", "dev.sub.folder.label", messageKey, DialogButton.Ok));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private void SetStatus(string? key)
    {
        _statusKey = key;
        Raise(nameof(StatusKey));
    }

    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    private void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

// Placeholder seams until the device transport (S01 file ops) is wired: every operation fails/empties without device I/O.
internal sealed class NullDeviceFileOps : IDeviceFileOps
{
    public Task<DeviceStorage?> ReadStorageAsync(string id) => Task.FromResult<DeviceStorage?>(null);
    public Task<IReadOnlyList<string>> ListAsync(string id, string root) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    public Task<bool> UploadAsync(string id, string root, string localPath) => Task.FromResult(false);
    public Task<bool> DeleteAsync(string id, string root, string name) => Task.FromResult(false);
    public Task<bool> PlayAsync(string id, string root, string name) => Task.FromResult(false);
    public Task StopAsync(string id) => Task.CompletedTask;
    public bool IsSupported(string id) => false;
}

internal sealed class NullDeviceFilePicker : IDeviceFilePicker
{
    public string? PickUploadFile() => null;
}
