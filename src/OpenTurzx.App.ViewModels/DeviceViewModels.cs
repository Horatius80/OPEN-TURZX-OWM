// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.App.ViewModels;

internal static class ConfirmDialogs
{
    // Destructive confirms: Dlg.Confirm, default and Esc = Cancel (S09 Dlg.Confirm).
    public static Task<bool> ConfirmDestructiveAsync(IDialogService dialogs, string area, string subject) =>
        dialogs.ConfirmAsync(new ConfirmRequest(
            "Dlg.Confirm",
            $"dlg.confirm.{area}.title",
            $"dlg.confirm.{area}.msg:{subject}",
            DialogButton.Cancel,
            $"dlg.confirm.{area}.btn"));
}

public sealed record ScheduleRowDto(int FromMinute, int ToMinute, int? DimPercent);

public sealed record DeviceSettingsDto(
    string Name,
    int Brightness,
    bool SleepMode,
    int SleepDelayMin,
    int Rotation,
    int Flip,
    int StartMode,
    int OfflineMode,
    string? ActiveThemeId,
    IReadOnlyList<ScheduleRowDto> Schedule,
    bool HideData = false, bool OfflineClock = true, bool BurnPrevent = true, bool RandomThemeAtStart = false);

public interface IDeviceSettingsStore
{
    DeviceSettingsDto Load(string stableId);
    void Save(string stableId, DeviceSettingsDto settings);
}

public interface ILiveDeviceSink
{
    void ApplyBrightness(string id, int percent);
    void ApplyDisplay(string id, int rotation, int flip);
    void ApplyModes(string id, int startMode, int offlineMode);
    void ApplyTheme(string id, string? themeId);
    void ApplyHideData(string id, bool hideData) { } // default no-op; real sink is the next task
    void ApplyBurnPrevent(string id, bool burnPrevent) { } // RED compile stub (S09 RO8); default no-op until GREEN
    void Reboot(string id) { } // S20: S01 op 132; default no-op until the real sink is wired
    bool ApplyPersistentConfig(string id, int brightness, int startMode, int flip, int sleepMin) => false; // S20: S01 op 125
    bool StartRun(string id) => false; // default member; the session sink drives DeviceSessionManager
    void StopRun(string id) { } // default no-op
    bool IsRunning(string id) => false;
    bool ApplyBackground(string id, string themeId, byte[] png) => false; // T795: override held for this theme
    bool ApplyBackgroundVideo(string id, string themeId, string fileName, byte[] video, byte[] still) => false; // T796a stub
    byte[]? BackgroundOf(string id, string themeId) => null;
}

// S09 6.1 Thm.Apply seam (RED stub): applies a library theme to one device as a manual choice (S08 SCOPE4).
public interface IThemeDeviceApplier
{
    void ApplyManual(string deviceId, string themeId);
}

// Debounce clock seam: callback runs after delayMs on the owner's clock (fake clock in tests).
public interface IDebounceScheduler
{
    void Schedule(int delayMs, Action callback);
}

public sealed class DeviceRowViewModel : INotifyPropertyChanged
{
    private string _name;

    public DeviceRowViewModel(DeviceInfo info, string? nameOverride = null)
    {
        Id = info.Id;
        _name = !string.IsNullOrWhiteSpace(nameOverride) ? nameOverride : info.Name;
        StateKey = "dev.state." + info.State.ToString().ToLowerInvariant();
        ControlsEnabled = info.State == DeviceConnectionState.Connected;
    }

    private DeviceRowViewModel(string stateKey)
    {
        Id = "companion-only";
        _name = "TURZX";
        StateKey = stateKey;
        ControlsEnabled = false;
    }

    internal static DeviceRowViewModel CompanionOnly() => new("dev.state.companionOnly");

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; }
    public string Name => _name;
    public string StateKey { get; }
    public bool ControlsEnabled { get; }

    internal void SetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == _name) return;
        _name = name;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
    }
}

// S18: minimal ICommand for the device page buttons.
public sealed class DelegateCommand : System.Windows.Input.ICommand
{
    private readonly Action _run;
    private readonly Func<bool>? _can;
    public DelegateCommand(Action run, Func<bool>? can = null) { _run = run; _can = can; }
    public event EventHandler? CanExecuteChanged;
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    public bool CanExecute(object? parameter) => _can?.Invoke() ?? true;
    public void Execute(object? parameter) => _run();
}

public sealed class DeviceDetailViewModel : INotifyPropertyChanged
{
    private const int BrightnessDebounceMs = 100;
    private const int MinutesPerDay = 1440;

    private readonly IDialogService _dialogs;
    private readonly string _id;
    private string _panelName;
    private string? _deviceCode;
    private bool _isDesktopCapable;
    private bool _isDesktopMode;
    // Device name as reported by the panel (caption of the preview card); independent of the editable display name.
    public string PanelName => _panelName;
    private readonly IDeviceSettingsStore? _store;
    private readonly ILiveDeviceSink? _sink;
    private readonly IDebounceScheduler? _debounce;
    private readonly IDeviceSource? _devices;
    private DevicePanelBusy? _panelBusy;
    private string _name;
    private int _rotation;
    private int _brightness;
    private bool _sleepMode;
    private int _sleepDelayMin;
    private int _flip;
    private int _startMode;
    private int _offlineMode;
    private string? _activeThemeId;
    private bool _hideData;
    private bool _offlineClock = true;
    private bool _burnPrevent = true;
    private bool _randomThemeAtStart;
    private IReadOnlyList<ScheduleRowDto> _schedule = Array.Empty<ScheduleRowDto>();

    internal DeviceDetailViewModel(DeviceInfo info, IDialogService dialogs)
    {
        _id = info.Id;
        _panelName = info.PanelName ?? info.Name;
        _deviceCode = info.Code;
        _isDesktopCapable = info.IsDesktopCapable;
        _isDesktopMode = info.IsDesktopMode;
        _name = info.Name;
        _rotation = info.Rotation;
        _dialogs = dialogs;
        DeviceAttached = info.State is not (DeviceConnectionState.Off or DeviceConnectionState.Disconnected);
        ToggleRunCommand = new DelegateCommand(ToggleRun, () => _panelBusy?.IsBusy(_id) != true);
        RefreshCommand = new DelegateCommand(Reload);
        BackgroundCommand = new DelegateCommand(() => BackgroundRequested?.Invoke(this, EventArgs.Empty));
        ToggleDesktopModeCommand = new DelegateCommand(() => _ = ToggleDesktopModeAsync());
        ExportDesktopLogsCommand = new DelegateCommand(() => ExportDesktopLogsRequested?.Invoke());
    }

    // T795: picked background for the active theme. The theme id is read fresh from the store
    // (_activeThemeId is stale after a theme is applied from the library).
    public bool ApplyBackground(byte[] png)
    {
        if (_sink is null || _store is null || png is not { Length: > 0 }) return false;
        string? themeId = _store.Load(_id).ActiveThemeId;
        return !string.IsNullOrEmpty(themeId) && _sink.ApplyBackground(_id, themeId, png);
    }

    // T796a: video background layer, same guards as ApplyBackground.
    public bool ApplyBackgroundVideo(string fileName, byte[] video, byte[] still)
    {
        if (_sink is null || _store is null) return false;
        if (string.IsNullOrEmpty(fileName) || video is not { Length: > 0 } || still is not { Length: > 0 }) return false;
        string? themeId = _store.Load(_id).ActiveThemeId;
        return !string.IsNullOrEmpty(themeId) && _sink.ApplyBackgroundVideo(_id, themeId, fileName, video, still);
    }

    public byte[]? CurrentBackground()
    {
        if (_sink is null || _store is null) return null;
        string? themeId = _store.Load(_id).ActiveThemeId;
        return string.IsNullOrEmpty(themeId) ? null : _sink.BackgroundOf(_id, themeId);
    }

    // S18 sec 3: device-attached flag (Zarizeni button), theme run state (Zastavit/Spustit; only clear cache is locked while running).
    public bool DeviceAttached { get; private set; }

    // Device list refresh: connect/disconnect or model change updates the dependent flags.
    internal void UpdateInfo(DeviceInfo info)
    {
        DeviceAttached = info.State is not (DeviceConnectionState.Off or DeviceConnectionState.Disconnected);
        _panelName = info.PanelName ?? info.Name;
        _deviceCode = info.Code;
        _isDesktopCapable = info.IsDesktopCapable;
        _isDesktopMode = info.IsDesktopMode;
        Raise(nameof(PanelName), nameof(DeviceAttached), nameof(DeviceEditable), nameof(ClearCacheEnabled), nameof(BurnPreventVisible), nameof(OfflineClockVisible), nameof(UiSwitchVisible), nameof(RotationChoices), nameof(Rotation), nameof(DesktopModeVisible), nameof(DesktopModeEnabled), nameof(DesktopModeIsOn), nameof(RotationAndBrightnessVisible));
    }
    // Run/Stop: the flag follows the sink; a failed start leaves it false. A start attempt ends in an OK-only tip box,
    // and further toggles are ignored while it is open. No sink (mockups): flag only, no tip.
    private bool _runNoticeOpen;
    private async void ToggleRun()
    {
        if (_runNoticeOpen || _panelBusy?.IsBusy(_id) == true) return;
        if (_themeRunning || _sink is null)
        {
            if (_themeRunning) _sink?.StopRun(_id);
            ThemeRunning = !_themeRunning;
            return;
        }
        bool started;
        try { started = _sink.StartRun(_id); }
        catch (Exception) { started = false; }
        if (started) ThemeRunning = true;
        _runNoticeOpen = true;
        try
        {
            await _dialogs.ConfirmAsync(started
                ? new ConfirmRequest("Dlg.Notice", "dev.run.tip.title", "dev.run.tip.msg", DialogButton.Ok)
                : new ConfirmRequest("Dlg.Notice", "dev.run.fail.title", "dev.run.fail.msg", DialogButton.Ok));
        }
        finally { _runNoticeOpen = false; }
    }

    private bool _themeRunning;
    public bool ThemeRunning
    {
        get => _themeRunning;
        set
        {
            if (_themeRunning == value) return;
            _themeRunning = value;
            Raise(nameof(ThemeRunning), nameof(BackgroundEnabled), nameof(ControlsEditable), nameof(DeviceEditable), nameof(ClearCacheEnabled), nameof(DesktopModeEnabled));
        }
    }
    public bool BackgroundEnabled => true;
    public bool ControlsEditable => true;
    public bool DeviceEditable => DeviceAttached;
    public bool ClearCacheEnabled => !_themeRunning && DeviceAttached && _panelBusy?.IsBusy(_id) != true;

    // Run/Stop and clear cache are locked while a file operation runs on this panel.
    internal void Watch(DevicePanelBusy busy)
    {
        _panelBusy = busy;
        busy.Changed += id =>
        {
            if (id != _id) return;
            Raise(nameof(ClearCacheEnabled));
            (ToggleRunCommand as DelegateCommand)?.RaiseCanExecuteChanged();
        };
    }
    // S18 sec 7: UI toggle is hidden for 6.8-inch models.
    public bool UiSwitchVisible => !BurnPreventVisible;
    public System.Windows.Input.ICommand ToggleRunCommand { get; }
    public System.Windows.Input.ICommand RefreshCommand { get; }
    public System.Windows.Input.ICommand BackgroundCommand { get; }
    public bool DesktopModeVisible => _isDesktopCapable || _isDesktopMode;
    public bool DesktopModeEnabled => !_themeRunning && DeviceAttached;
    public bool DesktopModeIsOn => _isDesktopMode;
    public bool RotationAndBrightnessVisible => !_isDesktopMode;
    public System.Windows.Input.ICommand ToggleDesktopModeCommand { get; }
    public System.Windows.Input.ICommand ExportDesktopLogsCommand { get; }
    public Func<Task<bool>>? WarnBeforeEnableRequested { get; set; }
    public Func<Task<bool>>? DriverInstallPromptRequested { get; set; }
    public Func<bool>? IsDriverPresentProbe { get; set; }
    public Func<bool>? SwitchToDesktopAction { get; set; }
    public Func<Task<bool>>? Confirm20sRequested { get; set; }
    public Func<bool>? SwitchToMonitorAction { get; set; }
    public Func<Task<bool>>? FailedReturnDialogRequested { get; set; }
    public Action? ExportDesktopLogsRequested { get; set; }

    public async Task ToggleDesktopModeAsync()
    {
        if (!DesktopModeEnabled) return;
        if (!_isDesktopMode)
        {
            if (WarnBeforeEnableRequested is not null && !await WarnBeforeEnableRequested().ConfigureAwait(true))
                return;
            if (IsDriverPresentProbe is not null && !IsDriverPresentProbe())
            {
                if (DriverInstallPromptRequested is null || !await DriverInstallPromptRequested().ConfigureAwait(true))
                    return;
            }
            if (SwitchToDesktopAction is not null && !SwitchToDesktopAction())
                return;
            SetDesktopModeState(true);
            if (Confirm20sRequested is not null && !await Confirm20sRequested().ConfigureAwait(true))
                await RevertToMonitorAsync().ConfigureAwait(true);
        }
        else
        {
            await RevertToMonitorAsync().ConfigureAwait(true);
        }
    }

    private async Task RevertToMonitorAsync()
    {
        while (SwitchToMonitorAction is not null && !SwitchToMonitorAction())
        {
            if (FailedReturnDialogRequested is null || !await FailedReturnDialogRequested().ConfigureAwait(true))
                return;
        }
        SetDesktopModeState(false);
    }

    private void SetDesktopModeState(bool on)
    {
        _isDesktopMode = on;
        Raise(nameof(DesktopModeIsOn), nameof(DesktopModeVisible), nameof(RotationAndBrightnessVisible));
    }
    public event EventHandler? BackgroundRequested;

    // S09 DevDetail rows 98-108 + ruling DD1: loads from the store, saves per edit, live-applies via the sink.
    public DeviceDetailViewModel(DeviceInfo info, IDialogService dialogs, IDeviceSettingsStore store,
        ILiveDeviceSink sink, IDebounceScheduler debounce, IDeviceSource devices)
        : this(info, dialogs)
    {
        _store = store;
        _sink = sink;
        _debounce = debounce;
        _devices = devices;
        try { _themeRunning = _sink?.IsRunning(_id) ?? false; }
        catch (Exception) { _themeRunning = false; /* unknown run state = stopped */ }
        Reload();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // Re-reads the stored values (device re-selected); never saves.
    public void Reload()
    {
        if (_store is null) return;
        var s = _store.Load(_id);
        _name = s.Name;
        _brightness = s.Brightness;
        _sleepMode = s.SleepMode;
        _sleepDelayMin = s.SleepDelayMin;
        _rotation = s.Rotation;
        _flip = s.Flip;
        _startMode = s.StartMode;
        _offlineMode = s.OfflineMode;
        _activeThemeId = s.ActiveThemeId;
        _schedule = s.Schedule;
        _hideData = s.HideData;
        _offlineClock = s.OfflineClock;
        _burnPrevent = s.BurnPrevent;
        _randomThemeAtStart = s.RandomThemeAtStart;
        Raise(nameof(HideData), nameof(ShowUi), nameof(OfflineClock), nameof(BurnPrevent), nameof(RandomThemeAtStart),
            nameof(Name), nameof(Brightness), nameof(SleepMode), nameof(SleepDelayMin), nameof(SleepDelayEnabled),
            nameof(Rotation), nameof(Flip), nameof(StartMode), nameof(OfflineMode), nameof(ActiveThemeId),
            nameof(Schedule), nameof(ScheduleText));
    }

    public string Name
    {
        get => _name;
        set
        {
            var v = (value ?? string.Empty).Trim();
            if (v.Length == 0)
            {
                Raise(nameof(Name));
                ShowNameNotice("dev.detail.name.empty");
                return;
            }
            var taken = _devices is not null && _devices.Devices.Any(d => d.Id != _id && d.Name == v);
            if (v.Length > 40 || taken)
            {
                Raise(nameof(Name));
                ShowNameNotice("dev.detail.name.error");
                return;
            }
            if (v == _name) return;
            _name = v;
            Raise(nameof(Name));
            Save();
        }
    }

    private bool _nameNoticeOpen;

    // A rejected rename shows one OK-only notice (A-022/023); re-entrant rejections while it is open are ignored.
    private void ShowNameNotice(string messageKey)
    {
        if (_nameNoticeOpen) return;
        _nameNoticeOpen = true;
        _ = ShowNameNoticeAsync(messageKey);
    }

    private async Task ShowNameNoticeAsync(string messageKey)
    {
        try
        {
            await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Notice", "dev.detail.name.label", messageKey, DialogButton.Ok));
        }
        catch (Exception ex)
        {
            // T380: observe faults of the fire-and-forget notice task (no empty catch); the VM has no logger seam yet (NEXT).
            System.Diagnostics.Debug.WriteLine("device: name notice failed: " + ex);
        }
        finally
        {
            _nameNoticeOpen = false;
        }
    }

    public int Rotation => _rotation;

    // PM A-043: 90/270 only on square screens; unknown models count as non-square.
    public static IReadOnlyList<int> RotationOptions(string modelName) =>
        DisplayModelTable.ByName(modelName) is { } m && m.Width == m.Height ? new[] { 0, 90, 180, 270 } : new[] { 0, 180 };

    public IReadOnlyList<int> RotationChoices => RotationOptions(_panelName);

    public int Brightness
    {
        get => _brightness;
        set
        {
            var v = Math.Clamp(value, 0, 100);
            if (v == _brightness) return;
            _brightness = v;
            _brightnessEdited = true;
            Raise(nameof(Brightness));
        }
    }

    private bool _brightnessNoticeOpen;
    private bool _brightnessEdited;

    public void ReleaseBrightness()
    {
        var edited = _brightnessEdited;
        _brightnessEdited = false;
        _sink?.ApplyBrightness(_id, _brightness);
        Save();
        if (edited && _sink is not null && !DeviceAttached) ShowBrightnessNotice();
    }

    // A-044: a release while the display is not attached shows one OK-only notice; none stack while it is open.
    private async void ShowBrightnessNotice()
    {
        if (_brightnessNoticeOpen) return;
        _brightnessNoticeOpen = true;
        try
        {
            await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Notice", "dev.detail.brightness.label", "dev.detail.brightness.fail.msg", DialogButton.Ok));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("device: brightness notice failed: " + ex);
        }
        finally
        {
            _brightnessNoticeOpen = false;
        }
    }

    public bool SleepMode
    {
        get => _sleepMode;
        set
        {
            if (_sleepMode == value) return;
            _sleepMode = value;
            Raise(nameof(SleepMode), nameof(SleepDelayEnabled));
            Save();
        }
    }

    // DD1: 0..255 (one wire byte).
    public int SleepDelayMin
    {
        get => _sleepDelayMin;
        set
        {
            var v = Math.Clamp(value, 0, 255);
            if (v == _sleepDelayMin) return;
            _sleepDelayMin = v;
            Raise(nameof(SleepDelayMin));
            Save();
        }
    }

    public bool SleepDelayEnabled => _sleepMode;

    public int Flip
    {
        get => _flip;
        set
        {
            if (_flip == value) return;
            _flip = value;
            Raise(nameof(Flip));
            Save();
            _sink?.ApplyDisplay(_id, _rotation, _flip);
        }
    }

    public int StartMode
    {
        get => _startMode;
        set
        {
            if (_startMode == value) return;
            _startMode = value;
            Raise(nameof(StartMode));
            Save();
            _sink?.ApplyModes(_id, _startMode, _offlineMode);
        }
    }

    public int OfflineMode
    {
        get => _offlineMode;
        set
        {
            if (_offlineMode == value) return;
            _offlineMode = value;
            Raise(nameof(OfflineMode));
            Save();
            _sink?.ApplyModes(_id, _startMode, _offlineMode);
        }
    }

    public string? ActiveThemeId
    {
        get => _activeThemeId;
        set
        {
            if (_activeThemeId == value) return;
            _activeThemeId = value;
            Raise(nameof(ActiveThemeId));
            Save();
            _sink?.ApplyTheme(_id, _activeThemeId);
        }
    }


    /// <summary>UI switch: ON = UI shown on the display = !HideData.</summary>
    public bool ShowUi { get => !HideData; set => HideData = !value; }

    public bool HideData
    {
        get => _hideData;
        set
        {
            if (_hideData == value) return;
            _hideData = value;
            Raise(nameof(HideData), nameof(ShowUi));
            Save();
            _sink?.ApplyHideData(_id, _hideData);
        }
    }

    public bool OfflineClock
    {
        get => _offlineClock;
        set
        {
            if (_offlineClock == value) return;
            _offlineClock = value;
            Raise(nameof(OfflineClock));
            Save();
        }
    }

    public bool BurnPrevent
    {
        get => _burnPrevent;
        set
        {
            if (_burnPrevent == value) return;
            _burnPrevent = value;
            Raise(nameof(BurnPrevent));
            Save();
            _sink?.ApplyBurnPrevent(_id, _burnPrevent);
        }
    }

    public bool RandomThemeAtStart
    {
        get => _randomThemeAtStart;
        set
        {
            if (_randomThemeAtStart == value) return;
            _randomThemeAtStart = value;
            Raise(nameof(RandomThemeAtStart));
            Save();
        }
    }

    // S08 RO7/RO9: OfflineClock is a 46inch-family option, BurnPrevent a 68inch one.
    public bool OfflineClockVisible => _panelName.Contains("46inch", StringComparison.OrdinalIgnoreCase);

    // USB VID/PID codes of the 6.8inch panel family (S01); the name match covers sources that supply no code.
    public bool Is68InchCode => _deviceCode?.Trim().ToUpperInvariant()
        is "VID_1D6B&PID_A068" or "VID_1CBE&PID_0068" or "VID_1CBE&PID_A068";

    public bool BurnPreventVisible => Is68InchCode || _panelName.Contains("68inch", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ScheduleRowDto> Schedule => _schedule;

    public IReadOnlyList<string> ScheduleText => _schedule.Select(r =>
        $"{r.FromMinute / 60:00}:{r.FromMinute % 60:00}-{r.ToMinute / 60:00}:{r.ToMinute % 60:00}" +
        (r.DimPercent is { } d ? $" {d}%" : string.Empty)).ToList();

    // Rows are validated (S09 DevDetail.Schedule, S02 sec 4) and then added to the schedule; error is a lang key.
    public bool TrySetSchedule(IReadOnlyList<ScheduleRowDto> rows, out string? error)
    {
        error = null;
        if (_store is null)
        {
            error = "dev.error.schedule.unavailable";
            return false;
        }
        foreach (var r in rows)
        {
            if (r.FromMinute < 0 || r.FromMinute >= MinutesPerDay || r.ToMinute < 0 || r.ToMinute >= MinutesPerDay ||
                r.FromMinute == r.ToMinute)
            {
                error = "dev.error.schedule.window";
                return false;
            }
            if (r.DimPercent is < 0 or > 100)
            {
                error = "dev.error.schedule.dim";
                return false;
            }
        }
        var all = _schedule.Concat(rows).ToList();
        for (int i = 0; i < all.Count; i++)
        {
            for (int j = i + 1; j < all.Count; j++)
            {
                if (Overlaps(all[i], all[j]))
                {
                    error = "dev.error.schedule.overlap";
                    return false;
                }
            }
        }
        _schedule = all;
        Raise(nameof(Schedule), nameof(ScheduleText));
        Save();
        return true;
    }

    private static IEnumerable<(int From, int To)> Segments(ScheduleRowDto r) =>
        r.FromMinute < r.ToMinute
            ? new[] { (r.FromMinute, r.ToMinute) }
            : new[] { (r.FromMinute, MinutesPerDay), (0, r.ToMinute) };

    private static bool Overlaps(ScheduleRowDto a, ScheduleRowDto b) =>
        Segments(a).Any(x => Segments(b).Any(y => x.From < y.To && y.From < x.To));

    public void SetRotation(int degrees)
    {
        if (_rotation == degrees) return;
        if (_store is not null && (degrees is not (0 or 90 or 180 or 270) || !RotationChoices.Contains(degrees)))
        {
            Raise(nameof(Rotation));
            return;
        }
        _rotation = degrees;
        Raise(nameof(Rotation));
        if (_store is null) return;
        Save();
        _sink?.ApplyDisplay(_id, _rotation, _flip);
    }

    public async Task<bool> ApplyFirmwareAsync(string path)
    {
        return await ConfirmDestructiveFirmware(path);
    }

    private Task<bool> ConfirmDestructiveFirmware(string path) =>
        ConfirmDialogs.ConfirmDestructiveAsync(_dialogs, "firmware", path);

    private void Save() =>
        _store?.Save(_id, new DeviceSettingsDto(_name, _brightness, _sleepMode, _sleepDelayMin, _rotation, _flip,
            _startMode, _offlineMode, _activeThemeId, _schedule,
            _hideData, _offlineClock, _burnPrevent, _randomThemeAtStart));

    private void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

// S19 sec 4: per-device Motivy list (filtered by panel, natural-sorted, numbered); built by the App layer from Core.
public sealed record DeviceThemeItem(string Key, string Name, int Number, string Label);

public sealed record DeviceThemeList(IReadOnlyList<DeviceThemeItem> Items, string? SelectedKey)
{
    public bool IsEmpty => Items.Count == 0;
}

public interface IDeviceThemeLists
{
    // null = the device panel is unknown (not connected): the caller falls back to the unfiltered library list.
    DeviceThemeList? Get(string deviceId);
    // Persists the user's choice (theme id) so the list re-selects it on the next build.
    void Remember(string deviceId, string themeKey);
}

public sealed class DeviceListViewModel : INotifyPropertyChanged
{
    private readonly IDeviceSource _devices;
    private readonly IDialogService _dialogs;
    private readonly Dictionary<string, DeviceDetailViewModel> _details = new();
    private readonly DevicePanelBusy _panelBusy = new();
    private IReadOnlyList<DeviceRowViewModel> _rows = Array.Empty<DeviceRowViewModel>();
    private DeviceDetailViewModel? _detail;
    private string? _selectedId;

    private IDeviceSettingsStore? _settings;
    private ILiveDeviceSink? _sink;
    private IDebounceScheduler? _debounce;

    public DeviceListViewModel(IDeviceSource devices, IDialogService dialogs)
    {
        _devices = devices;
        _dialogs = dialogs;
        Rebuild();
        _devices.Changed += (_, _) => Rebuild();
    }

    public DeviceListViewModel(IDeviceSource devices, IDialogService dialogs,
        IDeviceSettingsStore settings, ILiveDeviceSink sink, IDebounceScheduler debounce)
        : this(devices, dialogs)
    {
        _settings = settings;
        _sink = sink;
        _debounce = debounce;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<DeviceRowViewModel> Rows => _rows;
    public bool EmptyVisible => _rows.Count == 0;
    public bool NotConnectedLinkVisible => _devices.Devices.Count == 0;
    public bool NotConnectedHelpVisible { get; private set; }
    private System.Windows.Input.ICommand? _showNotConnectedHelpCmd;
    public System.Windows.Input.ICommand ShowNotConnectedHelpCommand => _showNotConnectedHelpCmd ??= new DelegateCommand(ShowNotConnectedHelp);
    public bool RefreshEnabled => true;
    public DeviceDetailViewModel? Detail => _detail;
    public bool DetailVisible => _detail is not null;

    // S20: device sub-page for the selected device; null without a selection or settings seams.
    // Host-supplied upload file dialog (S20 sec 5); null = cancelled-only placeholder.
    public IDeviceFilePicker? FilePicker { get; set; }
    public IDeviceFileOps? FileOps { get; set; }
    public IImageFitter? ImageFitter { get; set; }

    public DeviceSubPageViewModel? CreateSubPage(Func<string, string> text)
    {
        var info = _devices.Devices.FirstOrDefault(d => d.Id == _selectedId);
        if (info is null || _settings is null || _sink is null) return null;
        return new DeviceSubPageViewModel(info, _devices, _settings, _sink, FileOps ?? new NullDeviceFileOps(), FilePicker ?? new NullDeviceFilePicker(), _dialogs, text, fitter: ImageFitter, busy: _panelBusy);
    }
    public string? SelectedDeviceId => _selectedId;

    // S14 U12: active theme of the selected device; with exactly one device, that device's theme; else null (no device[0] fallback with 2+ displays).
    public string? ActiveThemeIdForGallery
    {
        get
        {
            if (_detail is not null) return _detail.ActiveThemeId;
            return _devices.Devices.Count == 1 && _settings is not null
                ? _settings.Load(_devices.Devices[0].Id).ActiveThemeId : null;
        }
    }

    public void Select(int index)
    {
        var devices = _devices.Devices;
        if (index < 0 || index >= devices.Count)
        {
            _selectedId = null;
            _detail = null;
        }
        else
        {
            var info = devices[index];
            _selectedId = info.Id;
            if (!_details.TryGetValue(info.Id, out var detail))
            {
                detail = _settings is null || _sink is null || _debounce is null
                    ? new DeviceDetailViewModel(info, _dialogs)
                    : new DeviceDetailViewModel(info, _dialogs, _settings, _sink, _debounce, _devices);
                detail.Watch(_panelBusy);
                _details[info.Id] = detail;
            }
            else detail.Reload();
            _detail = detail;
            CloseNotConnectedHelp();
        }
        Raise(nameof(Detail));
        Raise(nameof(DetailVisible));
    }

    public void ShowNotConnectedHelp()
    {
        Select(-1);
        NotConnectedHelpVisible = true;
        Raise(nameof(NotConnectedHelpVisible));
    }

    public void CloseNotConnectedHelp()
    {
        NotConnectedHelpVisible = false;
        Raise(nameof(NotConnectedHelpVisible));
    }

    public async Task<bool> ForgetAsync(int index)
    {
        var devices = _devices.Devices;
        if (index < 0 || index >= devices.Count) return false;
        var info = devices[index];
        if (!await ConfirmDialogs.ConfirmDestructiveAsync(_dialogs, "forget", info.Name)) return false;
        return _devices.Forget(info.Id);
    }

    public void UpdateSelectedDeviceName(string name)
    {
        if (_selectedId is null) return;
        var row = _rows.FirstOrDefault(r => r.Id == _selectedId);
        row?.SetName(name);
    }

    private void Rebuild()
    {
        var rows = _devices.Devices.Select(d =>
        {
            var saved = _settings?.Load(d.Id).Name;
            return new DeviceRowViewModel(d, saved);
        }).ToList();
        if (_devices.CompanionOnly && rows.Count == 0) rows.Add(DeviceRowViewModel.CompanionOnly());
        _rows = rows;
        if (_selectedId is not null && _devices.Devices.All(d => d.Id != _selectedId))
        {
            _details.Remove(_selectedId);
            _selectedId = null;
            _detail = null;
            Raise(nameof(Detail));
        }
        foreach (var d in _devices.Devices)
        {
            if (_details.TryGetValue(d.Id, out var det)) det.UpdateInfo(d);
        }
        if (_devices.Devices.Count > 0) CloseNotConnectedHelp();
        Raise(nameof(Rows));
        Raise(nameof(EmptyVisible));
        Raise(nameof(NotConnectedLinkVisible));
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ThemeLibraryViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private readonly IDeviceSource _devices;
    private readonly IThemeLibrary _themes;
    private readonly IDialogService _dialogs;
    private int _selected = -1;
    private string? _target;

    private readonly IAppSettingsStore? _settings;
    private readonly IThemeFilePicker? _picker;

    public ThemeLibraryViewModel(IDeviceSource devices, IThemeLibrary themes, IDialogService dialogs)
        : this(devices, themes, dialogs, null, null)
    {
    }

    // S09 6.1/6.2: settings store holds themes.likes; picker is the file seam for Import/Export.
    public ThemeLibraryViewModel(IDeviceSource devices, IThemeLibrary themes, IDialogService dialogs,
        IAppSettingsStore? settings, IThemeFilePicker? picker)
    {
        _devices = devices;
        _themes = themes;
        _dialogs = dialogs;
        _settings = settings;
        _picker = picker;
    }

    private readonly IImportWindowOpener? _importWindow;

    // S09 Thm.Import (Imp): opens the Imp window via the window factory seam instead of the direct picker.
    public ThemeLibraryViewModel(IDeviceSource devices, IThemeLibrary themes, IDialogService dialogs,
        IAppSettingsStore? settings, IThemeFilePicker? picker, IImportWindowOpener? importWindow)
        : this(devices, themes, dialogs, settings, picker)
    {
        _importWindow = importWindow;
    }

    // S09 Thm.Import: opens the Imp window through the opener seam (no direct picker).
    public void OpenImport() => _importWindow?.ShowImport();

    private readonly IEditorWindowOpener? _editorWindow;

    // S11 E5 Thm.Edit / Thm.New: editor window opened through the seam .
    public ThemeLibraryViewModel(IDeviceSource devices, IThemeLibrary themes, IDialogService dialogs,
        IAppSettingsStore? settings, IThemeFilePicker? picker, IImportWindowOpener? importWindow,
        IEditorWindowOpener? editorWindow)
        : this(devices, themes, dialogs, settings, picker, importWindow)
    {
        _editorWindow = editorWindow;
    }

    private IThemeDeviceApplier? _applier;

    // S09 6.1 Thm.Apply (RED stub): applier seam for the manual apply; no-op until GREEN.
    public ThemeLibraryViewModel(IDeviceSource devices, IThemeLibrary themes, IDialogService dialogs,
        IAppSettingsStore? settings, IThemeFilePicker? picker, IImportWindowOpener? importWindow,
        IEditorWindowOpener? editorWindow, IThemeDeviceApplier? applier)
        : this(devices, themes, dialogs, settings, picker, importWindow, editorWindow)
    {
        _applier = applier;
    }

    // S09 6.1 Thm.Apply (RED stub): GREEN applies the selected theme to the target device via _applier.
    public void Apply()
    {
        if (!ApplyEnabled || _applier is null) return;
        string? id = _devices.Devices.Count(d => d.State != DeviceConnectionState.Off) == 1
            ? _devices.Devices.First(d => d.State != DeviceConnectionState.Off).Id
            : _target;
        if (id is null) return;
        string key = CurrentKeys[_selected];
        _applier.ApplyManual(id, key);
        _deviceLists?.Remember(id, key);
    }

    // S11 E5 Thm.Edit: opens the editor for the selected theme (one window per theme, reused by the opener).
    public void EditTheme()
    {
        if (_selected >= 0 && _selected < CurrentKeys.Count)
        {
            _editorWindow?.OpenTheme(CurrentKeys[_selected]);
        }
    }

    // S11 E5 Thm.New: opens the editor on an empty, unsaved document.
    public void NewTheme() => _editorWindow?.OpenNew();

    public void NewTheme(string name, int width, int height) => _editorWindow?.OpenNew(name, width, height, "#FF202020");

    private static readonly string[] BlockedExt = { ".exe", ".dll", ".bat", ".cmd", ".com", ".scr", ".msi", ".ps1", ".vbs", ".js", ".lnk" };

    public IReadOnlyList<string> VisibleNames => CurrentKeys.Select(_themes.DisplayName).ToList();

    // S09 Thm.Duplicate: library Duplicate once, list refreshed, new item selected. Returns new index.
    public Task<int> DuplicateAsync(int index)
    {
        var keys = CurrentKeys;
        if (index < 0 || index >= keys.Count) return Task.FromResult(-1);
        var newKey = _themes.Duplicate(keys[index]);
        RefreshList();
        int ni = CurrentKeys.ToList().IndexOf(newKey);
        if (ni >= 0) SelectTheme(ni);
        return Task.FromResult(ni);
    }

    // S09 Thm.Export -> Dlg.Export; warnings are the library/converter loss texts.
    public Task<ThemeExportResult> ExportAsync(int index)
    {
        var none = Array.Empty<string>();
        if (_picker is null || index < 0 || index >= CurrentKeys.Count)
            return Task.FromResult(new ThemeExportResult(false, none));
        var key = CurrentKeys[index];
        var target = _picker.PickExportTarget(_themes.DisplayName(key));
        if (target is null) return Task.FromResult(new ThemeExportResult(false, none));
        if (target.Format == ThemeExportFormat.Turtheme)
        {
            var warnings = _themes.ExportTurtheme(key, target.Path, target.Version ?? string.Empty);
            return Task.FromResult(new ThemeExportResult(true, warnings));
        }
        _themes.ExportOpenFormat(key, target.Path);
        return Task.FromResult(new ThemeExportResult(true, none));
    }

    // S09 Imp.Start: per-file import with duplicate policy asked via dialog (default skip); .exe rejected.
    public async Task<ThemeImportSummary> ImportAsync()
    {
        var errors = new List<string>();
        if (_picker is null) return new ThemeImportSummary(0, 0, errors);
        int imported = 0, skipped = 0;
        foreach (var path in _picker.PickImportFiles())
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (BlockedExt.Contains(ext))
            {
                errors.Add($"{System.IO.Path.GetFileName(path)}: executable files cannot be imported");
                continue;
            }
            var outcome = _themes.ImportFile(path, DuplicatePolicy.Skip);
            if (outcome.Status == ThemeImportStatus.Duplicate)
            {
                bool copy = await _dialogs.ConfirmAsync(new ConfirmRequest(
                    "Dlg.Confirm", "dlg.confirm.import.title",
                    $"dlg.confirm.import.msg:{System.IO.Path.GetFileName(path)}", DialogButton.Cancel));
                if (!copy) { skipped++; continue; }
                outcome = _themes.ImportFile(path, DuplicatePolicy.ImportAsCopy);
            }
            if (outcome.Status == ThemeImportStatus.Imported) imported++;
            else errors.Add($"{System.IO.Path.GetFileName(path)}: {outcome.Error ?? "import failed"}");
        }
        if (imported > 0) RefreshList();
        return new ThemeImportSummary(imported, skipped, errors);
    }

    // S09 Imp.Folder: manufacturer folder -> library ImportFile (adapter maps folder to ImportManufacturerFolder).
    public async Task<ThemeImportSummary> ImportFolderAsync()
    {
        var errors = new List<string>();
        var folder = _picker?.PickImportFolder();
        if (folder is null) return new ThemeImportSummary(0, 0, errors);
        int imported = 0, skipped = 0;
        var name = System.IO.Path.GetFileName(folder.TrimEnd((char)92, '/'));
        var outcome = _themes.ImportFile(folder, DuplicatePolicy.Skip);
        if (outcome.Status == ThemeImportStatus.Duplicate)
        {
            bool copy = await _dialogs.ConfirmAsync(new ConfirmRequest(
                "Dlg.Confirm", "dlg.confirm.import.title",
                $"dlg.confirm.import.msg:{name}", DialogButton.Cancel));
            if (!copy) return new ThemeImportSummary(0, 1, errors);
            outcome = _themes.ImportFile(folder, DuplicatePolicy.ImportAsCopy);
        }
        if (outcome.Status == ThemeImportStatus.Imported) imported++;
        else errors.Add($"{name}: {outcome.Error ?? "import failed"}");
        if (imported > 0) RefreshList();
        return new ThemeImportSummary(imported, skipped, errors);
    }

    private int DeviceCount => _devices.Devices.Count(d => d.State != DeviceConnectionState.Off);

    public bool TargetDeviceVisible => DeviceCount > 1;
    public bool TargetDeviceRequired => DeviceCount > 1;

    private bool TargetLive => _devices.Devices.Any(d => d.Id == _target && d.State != DeviceConnectionState.Off);

    // A chosen target that went Off/was removed disables Apply; with no chosen target a single live device is the implicit one.
    private bool TargetOk => _target is null ? DeviceCount == 1 : TargetLive;

    public bool ApplyEnabled => _selected >= 0 && _selected < CurrentKeys.Count && TargetOk;

    public string ApplyDisabledReason =>
        DeviceCount == 0 ? "thm.apply.disabled.nodevice" :
        _selected < 0 ? "thm.apply.disabled.notheme" :
        !TargetOk ? "thm.apply.disabled.target" : string.Empty;

    public string PreviewLiveStateKey => DeviceCount == 0 ? "thm.preview.state.nodevice" : "thm.preview.state.live";

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Raise(params string[] names)
    {
        foreach (var n in names)
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));
        }
    }

    // S19 sec 4: with a selected device whose panel is known, every list below is that device's filtered list.
    private IDeviceThemeLists? _deviceLists;
    private string? _listDevice;
    private DeviceThemeList? _deviceList;

    public IDeviceThemeLists? DeviceLists { get => _deviceLists; set { _deviceLists = value; RefreshList(); } }

    private IReadOnlyList<string> CurrentKeys => (_deviceList is { } l ? l.Items.Select(i => i.Key) : _themes.Themes).Where(Matches).ToList();

    private string _searchText = string.Empty;

    private bool Matches(string key) => _themes.DisplayName(key).Contains(_searchText, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gallery search: case-insensitive substring of the display name; every list index follows the filtered order.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (_searchText == value) return;
            var keys = CurrentKeys;
            var selectedKey = _selected >= 0 && _selected < keys.Count ? keys[_selected] : null;
            _searchText = value;
            _selected = selectedKey is null ? -1 : CurrentKeys.ToList().IndexOf(selectedKey);
            Raise(nameof(SearchText), nameof(Names), nameof(Keys), nameof(Labels), nameof(VisibleNames), nameof(SelectedIndex), nameof(ApplyEnabled), nameof(ApplyDisabledReason));
        }
    }

    /// <summary>Selects whose list the Motivy combo shows (null = unfiltered library).</summary>
    public void SetListDevice(string? deviceId)
    {
        if (_listDevice == deviceId && _deviceList is not null) return;
        _listDevice = deviceId;
        RefreshList();
    }

    /// <summary>Rebuilds the list (after import, rescan, folder switch).</summary>
    public void RefreshList()
    {
        _deviceList = _listDevice is null ? null : _deviceLists?.Get(_listDevice);
        if (_deviceList is not null) _selected = _deviceList.SelectedKey is { } k ? CurrentKeys.ToList().IndexOf(k) : -1;
        else if (_selected >= CurrentKeys.Count) _selected = -1;
        Raise(nameof(Names), nameof(Keys), nameof(Labels), nameof(IsEmpty), nameof(VisibleNames), nameof(SelectedIndex), nameof(ApplyEnabled), nameof(ApplyDisabledReason));
    }

    /// <summary>S19 4.2: true when the device's filtered list has no theme (UI shows the hint and disables the combo).</summary>
    public bool IsEmpty => _deviceList?.IsEmpty ?? _themes.Themes.Count == 0;

    public IReadOnlyList<string> Names => _deviceList is { } l ? l.Items.Where(i => Matches(i.Key)).Select(i => i.Name).ToList() : VisibleNames;

    // S19 4.3 "<n>.<name>" labels (list order); equals Names when no per-device list applies.
    public IReadOnlyList<string> Labels => _deviceList is { } l ? l.Items.Where(i => Matches(i.Key)).Select(i => i.Label).ToList() : Names;

    // Opaque theme keys in list order (S14 U12 gallery thumbnails and active marker).
    public IReadOnlyList<string> Keys => CurrentKeys.ToList();

    // S08 4.2 themes.likes: one global JSON string array (not per device).
    private static readonly string LikesKey = "themes.likes";

    public System.Collections.Generic.HashSet<string> LikedKeys()
    {
        var set = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        var json = _settings?.Read(LikesKey);
        if (string.IsNullOrEmpty(json)) return set;
        try
        {
            if (System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) is { } list)
                foreach (var k in list) set.Add(k);
        }
        catch (System.Text.Json.JsonException) { }
        return set;
    }

    public bool IsLiked(int index)
    {
        var keys = Keys;
        if (_settings is null || index < 0 || index >= keys.Count) return false;
        var json = _settings.Read(LikesKey);
        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json)?.Contains(keys[index]) ?? false;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    public void ToggleLike(int index)
    {
        var keys = Keys;
        if (_settings is null || index < 0 || index >= keys.Count) return;
        var json = _settings.Read(LikesKey);
        List<string>? likes = null;
        if (!string.IsNullOrEmpty(json))
        {
            try
            {
                likes = System.Text.Json.JsonSerializer.Deserialize<List<string>>(json);
            }
            catch (System.Text.Json.JsonException)
            {
                likes = null; // S08 4.2: invalid value means the default []
            }
        }

        likes ??= new List<string>();
        if (!likes.Remove(keys[index])) likes.Add(keys[index]);
        _settings.Write(LikesKey, System.Text.Json.JsonSerializer.Serialize(likes));
        Raise(nameof(IsLiked));
    }

    public int SelectedIndex => _selected;

    // S18 sec 5: two-way target of the Motivy combo; choosing a theme selects and applies it.
    public int ActiveIndex
    {
        get => _selected;
        set
        {
            if (value < 0 || value == _selected) return;
            SelectTheme(value);
            Apply();
        }
    }

    // S18 sec 4: editor-icon menu (open state is two-way bound to the popup).
    private bool _editMenuOpen;
    public bool EditMenuOpen
    {
        get => _editMenuOpen;
        set { if (_editMenuOpen == value) return; _editMenuOpen = value; Raise(nameof(EditMenuOpen)); }
    }
    private System.Windows.Input.ICommand? _toggleEditMenuCmd;
    public System.Windows.Input.ICommand ToggleEditMenuCommand => _toggleEditMenuCmd ??= new DelegateCommand(() => EditMenuOpen = !EditMenuOpen);
    private System.Windows.Input.ICommand? _menuNewCmd;
    public System.Windows.Input.ICommand MenuNewCommand => _menuNewCmd ??= new DelegateCommand(() => { EditMenuOpen = false; NewNameRequested?.Invoke(); });
    private System.Windows.Input.ICommand? _menuEditCmd;
    public System.Windows.Input.ICommand MenuEditCommand => _menuEditCmd ??= new DelegateCommand(() => { EditMenuOpen = false; EditTheme(); });
    private System.Windows.Input.ICommand? _menuOpenCmd;
    public System.Windows.Input.ICommand MenuOpenCommand => _menuOpenCmd ??= new DelegateCommand(() => { EditMenuOpen = false; EditorListRequested?.Invoke(); });

    // S18 sec 8: "Nový motiv" asks the name first; "Otevřít motiv..." shows the shared drop-list. The view answers both.
    public event Action? NewNameRequested;
    public event Action? EditorListRequested;

    /// <summary>Opens the theme at list index in the editor (editor-icon "Otevřít motiv..." pick).</summary>
    public void EditThemeAt(int index)
    {
        if (index >= 0 && index < CurrentKeys.Count) _editorWindow?.OpenTheme(CurrentKeys[index]);
    }

    /// <summary>S18 sec 8 name rules; returns a lang key for the error or null when valid. Name is not trimmed.</summary>
    public static string? CheckNewName(string name, IEnumerable<string> existing)
    {
        if (string.IsNullOrWhiteSpace(name)) return "edt.dlg.newtheme.err.name.empty";
        var stem = name.Split('.')[0].TrimEnd();
        var reserved = new[] { "CON", "PRN", "AUX", "NUL" }.Contains(stem, StringComparer.OrdinalIgnoreCase)
            || System.Text.RegularExpressions.Regex.IsMatch(stem, "^(COM|LPT)[1-9]$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.EndsWith(' ') || reserved)
            return "edt.dlg.newtheme.err.name.invalid";
        return existing.Contains(name, StringComparer.OrdinalIgnoreCase) ? "edt.dlg.newtheme.err.name.exists" : null;
    }

    public void SelectTheme(int index)
    {
        _selected = index;
        Raise(nameof(SelectedIndex), nameof(ApplyEnabled), nameof(ApplyDisabledReason));
    }

    public void SetTargetDevice(string? deviceId)
    {
        _target = deviceId;
        Raise(nameof(ApplyEnabled), nameof(ApplyDisabledReason), nameof(TargetDeviceVisible), nameof(TargetDeviceRequired));
    }
}
