// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenTurzx.App.ViewModels;

// S09 sec 4 (settings), 5 (weather), 7.4 (dialogs).
public sealed class SettingsViewModel : System.ComponentModel.INotifyPropertyChanged
{
    // T381 (D12, USER 2026-12-13): vendor 8.8/9.2 inch theme pack download; browser opens it, the app never fetches it.
    public const string VendorThemePackUrl = "https://www.turzx.com/en/2023/03/02/%E7%9B%B4%E9%93%BE%E4%B8%8B%E8%BD%BDdirectdownload/";

    private static readonly Dictionary<string, string> BoolKeys = new()
    {
        ["Set.General.Autostart"] = "shell.autostart",
        ["Set.General.MsgOnBoot"] = "shell.msgOnBoot",
        ["Set.General.Compat"] = "shell.compatStart",
        ["Set.Sensors.HideDisks"] = "telemetry.hideDisks",
        ["Set.Update.Enabled"] = "update.checkEnabled",
        ["Set.Display.ShortNames"] = "info.shortNames",
        ["Set.General.Animations"] = "ui.animations",
    };

    // S21 sec 1: sensor rows; first three reuse S08 keys, the rest are the new telemetry.sensor.<row> keys (default auto).
    private static readonly Dictionary<string, string> SensorKeys = new()
    {
        ["Set.Sensors.Netcard"] = "telemetry.netcard",
        ["Set.Sensors.CpuTemp"] = "telemetry.cpuTempSensor",
        ["Set.Sensors.CpuUsage"] = "telemetry.cpuUsageSource",
        ["Set.Sensors.CpuVolt"] = "telemetry.sensor.cpuVolt",
        ["Set.Sensors.Gpu"] = "telemetry.sensor.gpu",
        ["Set.Sensors.CpuFan"] = "telemetry.sensor.cpuFan",
        ["Set.Sensors.Pump"] = "telemetry.sensor.pump",
        ["Set.Sensors.CpuOpt"] = "telemetry.sensor.cpuOpt",
        ["Set.Sensors.CaseFan1"] = "telemetry.sensor.caseFan1",
        ["Set.Sensors.CaseFan2"] = "telemetry.sensor.caseFan2",
    };

    private static readonly Dictionary<string, string> ValueKeys = BuildValueKeys();

    private static readonly Dictionary<string, string> Defaults = BuildDefaults();

    private static Dictionary<string, string> BuildValueKeys()
    {
        var d = new Dictionary<string, string>(BoolKeys)
        {
            ["Set.General.AutostartDelay"] = "shell.autostartDelaySec",
            ["Set.General.Theme"] = "ui.theme",
            ["Set.General.FontWeight"] = "ui.fontWeight",
            ["Set.Display.Units"] = "display.units",
            ["Set.Display.RefreshMs"] = "display.refreshMs",
            ["Set.General.Language"] = "language",
            ["Set.Model.Cpu"] = "telemetry.modelOverride.cpu",
            ["Set.Model.Gpu"] = "telemetry.modelOverride.gpu",
            ["Set.Model.Ram"] = "telemetry.modelOverride.ram",
        };
        foreach (var kv in SensorKeys) d[kv.Key] = kv.Value;
        return d;
    }

    private static Dictionary<string, string> BuildDefaults()
    {
        var d = new Dictionary<string, string>();
        foreach (var id in BoolKeys.Keys)
        {
            d[id] = "false";
        }
        foreach (var id in SensorKeys.Keys) d[id] = "auto";
        d["Set.General.Theme"] = "system";
        d["Set.General.FontWeight"] = "2";
        d["Set.Display.Units"] = "metric";
        d["Set.Display.RefreshMs"] = "250";
        d["Set.General.Language"] = "auto";
        d["Set.General.AutostartDelay"] = "0";
        return d;
    }

    private readonly Func<string, string?>? _autoName;
    private static readonly HashSet<string> RestartKeys = new() { "telemetry.sensor.gpu" };
    private readonly IDialogService _dialogs;
    private readonly IAppRestarter? _restarter;
    private int _askingRestart;
    private Task<bool>? _exitInFlight;
    private readonly IAppSettingsStore _store;
    public IAppSettingsStore Store => _store;
    private readonly IFpsStatusSource _fps;
    private readonly IShellActions? _shell;
    private readonly IAutostartController? _autostart;
    private readonly ISensorOptionsSource? _sensors;
    private readonly Dictionary<string, string> _form = new(); // S21: values pending until Save, by store key
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _pending = new();

    // S08 settings debounce: scheduler for the 500 ms trailing save (S08 line 115).
    public IDebounceScheduler? SaveScheduler { get; set; }
    private int _saveGen;

    public SettingsViewModel(IAppSettingsStore store, IFpsStatusSource fps, IDialogService dialogs)
        : this(store, fps, dialogs, null)
    {
    }

    public SettingsViewModel(IAppSettingsStore store, IFpsStatusSource fps, IDialogService dialogs, ISensorHelperLauncher? helper)
        : this(store, fps, dialogs, helper, null)
    {
    }

    public SettingsViewModel(IAppSettingsStore store, IFpsStatusSource fps, IDialogService dialogs, ISensorHelperLauncher? helper, IShellActions? shell)
        : this(store, fps, dialogs, helper, shell, null)
    {
    }

    public SettingsViewModel(IAppSettingsStore store, IFpsStatusSource fps, IDialogService dialogs, ISensorHelperLauncher? helper, IShellActions? shell, IAutostartController? autostart, ISensorOptionsSource? sensors = null, Func<string, string?>? autoName = null, IAppRestarter? restarter = null)
    {
        _dialogs = dialogs;
        _restarter = restarter;
        _sensors = sensors;
        _autoName = autoName;
        SaveCommand = new ActionCommand(Save);
        SearchCityCommand = new ActionCommand(() => _ = SearchCityAsync());
        LangWeatherCommand = new ActionCommand(() => _shell?.OpenWeather());
        // S33: Galerie = no-op until the themes gallery (S32 D) exists.
        GalleryCommand = new ActionCommand(() => OpenImport?.Invoke());
        DownloadLogCommand = new ActionCommand(() => _shell?.DownloadLog());
        CreateEditorShortcutCommand = new ActionCommand(() => _shell?.CreateEditorShortcut());
        ClearCacheCommand = new ActionCommand(() => _shell?.ClearCache());
        _autostart = autostart;
        _store = store;
        _fps = fps;
        _shell = shell;
        _netUnitMode = NetUnitFromText(store.Read("net.unitMode"));
    }

    // net.unitMode texts; missing or unknown = bytes.
    private static OpenTurzx.Core.Telemetry.NetUnitMode NetUnitFromText(string? text) => text?.ToLowerInvariant() switch
    {
        "bits" => OpenTurzx.Core.Telemetry.NetUnitMode.Bits,
        "bits1024" => OpenTurzx.Core.Telemetry.NetUnitMode.Bits1024,
        "bytes1000" => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes1000,
        _ => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes,
    };

    private static string NetUnitText(OpenTurzx.Core.Telemetry.NetUnitMode mode) => mode switch
    {
        OpenTurzx.Core.Telemetry.NetUnitMode.Bits => "bits",
        OpenTurzx.Core.Telemetry.NetUnitMode.Bits1024 => "bits1024",
        OpenTurzx.Core.Telemetry.NetUnitMode.Bytes1000 => "bytes1000",
        _ => "bytes",
    };

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    // TH2: raised once per real ui.theme change so the shell can reapply the palette live.
    public event EventHandler? UiThemeChanged;

    // T1049: raised once per real ui.fontWeight change.
    public event EventHandler? FontWeightChanged;

    // Returns pending/stored value (or spec default) for a sec 4 control with a key.
    public string? GetValue(string controlId)
    {
        var raw = GetRaw(controlId);
        // S24 rule 4: Auto shows the effective auto name (composed by the App).
        if (_autoName is not null && IsModelCpuGpu(controlId) && string.IsNullOrWhiteSpace(raw))
        {
            return _autoName(controlId) ?? raw;
        }
        return raw;
    }

    private static bool IsModelCpuGpu(string id) => id is "Set.Model.Cpu" or "Set.Model.Gpu" or "Set.Model.Ram";

    // S24 rule 4: uncheck = prefill override with the effective name; recheck = clear it.
    public void SetModelAuto(string controlId, bool auto)
    {
        if (!IsModelCpuGpu(controlId) || !ValueKeys.TryGetValue(controlId, out var key)) return;
        var value = auto ? string.Empty : GetValue(controlId) ?? string.Empty;
        lock (_gate) { _form[key] = value; }
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
    }

    private string? GetRaw(string controlId)
    {
        if (!ValueKeys.TryGetValue(controlId, out var key))
        {
            return null;
        }
        lock (_gate)
        {
            if (_form.TryGetValue(key, out var f))
            {
                return f;
            }
            if (_pending.TryGetValue(key, out var p))
            {
                return p;
            }
        }
        var stored = _store.Read(key);
        if (controlId == "Set.General.Theme" && stored is not ("system" or "dark" or "light"))
        {
            return "system";
        }
        if (controlId == "Set.Display.Units" && stored is not ("metric" or "imperial"))
        {
            return "metric";
        }
        if (controlId == "Set.Display.RefreshMs" && stored is not ("1000" or "250"))
        {
            return "250";
        }
        if (controlId == "Set.General.FontWeight" && stored is not ("1" or "2" or "3" or "4"))
        {
            return "2";
        }
        return stored ?? (Defaults.TryGetValue(controlId, out var d) ? d : IsExtraFan(controlId) ? "auto" : null);
    }

    // Enabled rules from sec 4 ("enabled only if" / "enabled when").
    public bool IsEnabled(string controlId) => controlId switch
    {
        "Set.Model.Cpu" or "Set.Model.Gpu" or "Set.Model.Ram" when _autoName is not null => !IsModelAuto(controlId),
        _ => true, // S21 GAP-6: delay stays enabled
    };

    // Dispatches a sec 4 button action to exactly one IShellActions call.
    public void ExecuteAction(string controlId)
    {
        switch (controlId)
        {
            case "Abt.Link.VendorThemes": _shell?.OpenVendorThemePack(); break;
            case "Abt.Link.Project": _shell?.OpenProjectPage(); break;
            case "Abt.Link.PawnIo": _shell?.OpenPawnIoPage(); break;
        }
    }

    private bool IsOn(string controlId) => string.Equals(GetValue(controlId), "true", StringComparison.Ordinal);


    private OpenTurzx.Core.Telemetry.NetUnitMode _netUnitMode;
    public OpenTurzx.Core.Telemetry.NetUnitMode NetUnitMode
    {
        get => _netUnitMode;
        set
        {
            if (_netUnitMode == value) return;
            _netUnitMode = value;
            Queue("net.unitMode", NetUnitText(value));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(NetUnitMode)));
        }
    }

    public InputResult TrySet(string controlId, string value)
    {
        value ??= string.Empty;
        string? key;
        switch (controlId)
        {
            case "Set.General.AutostartDelay":
                return SetPending(controlId, value); // A-095: waits for Save
            case "Set.General.Theme":
                if (value is not ("system" or "dark" or "light")) return Reject("set.error.choice");
                key = "ui.theme";
                break;
            case "Set.General.FontWeight":
                if (value is not ("1" or "2" or "3" or "4")) return Reject("set.error.choice");
                key = "ui.fontWeight";
                break;
            case "Set.Display.Units":
                if (value is not ("metric" or "imperial")) return Reject("set.error.choice");
                key = "display.units";
                break;
            case "Set.Display.RefreshMs":
                if (value is not ("1000" or "250")) return Reject("set.error.choice");
                key = "display.refreshMs";
                break;
            case "Set.General.Language":
                if (value is not ("auto" or "cs" or "de" or "en" or "fr" or "hu" or "it" or "ja" or "ko" or "pl" or "sk" or "ua" or "zh-Hans" or "zh-Hant")) return Reject("set.error.choice");
                key = "language";
                break;
            default:
                if (SensorKeys.TryGetValue(controlId, out key) || TryExtraFanKey(controlId, out key))
                {
                    if (string.IsNullOrWhiteSpace(value)) return Reject("set.error.choice");
                    if (RestartKeys.Contains(key)) return SetPending(controlId, value);
                    break;
                }
                if (!BoolKeys.TryGetValue(controlId, out key)) return Reject("set.error.unknown");
                if (value is not ("true" or "false")) return Reject("set.error.bool");
                break;
        }
        if (controlId == "Set.General.Autostart") // A-095: applied on Save, not on toggle
        {
            lock (_gate) { _form[key] = value; }
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            return new InputResult(true, null);
        }
        var themeChanged = controlId == "Set.General.Theme" && GetValue(controlId) != value;
        var fontWeightChanged = controlId == "Set.General.FontWeight" && GetValue(controlId) != value;
        Queue(key, value);
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        if (themeChanged)
        {
            UiThemeChanged?.Invoke(this, EventArgs.Empty);
        }
        if (fontWeightChanged)
        {
            FontWeightChanged?.Invoke(this, EventArgs.Empty);
        }
        return new InputResult(true, null);
    }

    // S26: SYS #3..N fan roles persist as telemetry.sensor.caseFan<N> next to the legacy keys.
    private static bool TryExtraFanKey(string controlId, out string key)
    {
        key = string.Empty;
        const string prefix = "Set.Sensors.CaseFan";
        if (controlId.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(controlId.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 3)
        {
            key = "telemetry.sensor.caseFan" + n.ToString(CultureInfo.InvariantCulture);
            return true;
        }
        return false;
    }

    private static bool IsExtraFan(string controlId) => TryExtraFanKey(controlId, out _);

    /// <summary>S26: detected fan sensor keys for the role popup (read-only list).</summary>
    public IReadOnlyList<string> FanSensors() => _sensors?.Entries("Set.Fans") ?? Array.Empty<string>();

    /// <summary>S26: display names for detected fan sensors (same order as FanSensors).</summary>
    public IReadOnlyList<string> FanSensorNames() => _sensors?.Entries("Set.Fans.Names") ?? Array.Empty<string>();

    // S21: sensor-row entries, Auto first; the source (telemetry) is optional.
    public IReadOnlyList<string> SensorOptions(string controlId) =>
        new[] { "auto" }.Concat(_sensors?.Entries(controlId) ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    // S21 sec 4: checkbox over display.units (checked = imperial), live.
    public bool Fahrenheit
    {
        get => GetValue("Set.Display.Units") == "imperial";
        set => TrySet("Set.Display.Units", value ? "imperial" : "metric");
    }

    public bool IsModelAuto(string controlId) => string.IsNullOrWhiteSpace(GetRaw(controlId));

    // S21 sec 2/5/6: delay, theme mode and model texts wait for Save; empty model text = auto.
    public InputResult SetPending(string controlId, string value)
    {
        value ??= string.Empty;
        if (controlId == "Set.General.AutostartDelay" && !ParseDelay(value, out _)) return Reject("set.error.range");
        if (controlId == "Set.General.Theme" && value is not ("system" or "dark" or "light")) return Reject("set.error.choice");
        if (controlId == "Set.General.FontWeight" && value is not ("1" or "2" or "3" or "4")) return Reject("set.error.choice");
        if (controlId == "Set.General.Language" && Array.IndexOf(WeatherViewModel.LanguageCodes, value) < 0) return Reject("set.error.choice");
        if (!ValueKeys.TryGetValue(controlId, out var key) || controlId is not ("Set.General.AutostartDelay" or "Set.General.Theme" or "Set.General.FontWeight" or "Set.General.Language" or "Set.Model.Cpu" or "Set.Model.Gpu" or "Set.Model.Ram" or "Set.Sensors.Gpu"))
        {
            return Reject("set.error.unknown");
        }
        if (_autoName is not null && IsModelCpuGpu(controlId) && IsModelAuto(controlId) && value.Length > 0) return Reject("set.error.unknown");
        lock (_gate) { _form[key] = value; }
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        if (RestartKeys.Contains(key)) PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasPendingRestart)));
        return new InputResult(true, null);
    }

    public string? SaveMessage { get; private set; }
    public System.Windows.Input.ICommand SaveCommand { get; }
    public System.Windows.Input.ICommand LangWeatherCommand { get; }
    public System.Windows.Input.ICommand GalleryCommand { get; }
    public Action? OpenImport { get; set; }
    public System.Windows.Input.ICommand DownloadLogCommand { get; }
    public System.Windows.Input.ICommand CreateEditorShortcutCommand { get; }
    public System.Windows.Input.ICommand ClearCacheCommand { get; }

    public const string StandbyNotInstalledReason = "standby-not-installed";

    // Autostart apply goes first: it is the only step that can refuse, so a refusal leaves nothing queued.
    private void Save()
    {
        KeyValuePair<string, string>[] form;
        lock (_gate) { form = _form.ToArray(); }
        var toggled = form.Any(kv => kv.Key == "shell.autostart");
        var on = IsOn("Set.General.Autostart");
        var applied = _autostart is not null && (toggled || (on && form.Any(kv => kv.Key == "shell.autostartDelaySec")))
            ? _autostart.Apply(on, CurrentDelay(null)) : null;
        if (applied is { Succeeded: false })
        {
            if (toggled) { lock (_gate) { _form.Remove("shell.autostart"); } } // refused toggle reverts
            SaveMessage = toggled ? "set.error.autostart" : "Set.General.AutostartDelay.Error";
            Notify();
            return;
        }
        if (toggled && on && applied?.Reason == StandbyNotInstalledReason) _ = ShowStandbyFailedAsync();
        string? restartKey = null, restartValue = null;
        try
        {
            foreach (var (key, value) in form)
            {
                if (RestartKeys.Contains(key) && value != (_store.Read(key) ?? "auto"))
                {
                    restartKey = key; restartValue = value; // stays in _form until the user confirms the restart
                    continue;
                }
                if (key is "ui.theme" or "ui.fontWeight")
                {
                    lock (_gate) { _form.Remove(key); } // TrySet compares against the stored value
                    var r = TrySet(key == "ui.theme" ? "Set.General.Theme" : "Set.General.FontWeight", value);
                    if (!r.Accepted) { lock (_gate) { _form[key] = value; } SaveMessage = r.ErrorKey; Notify(); return; }
                }
                else
                {
                    Queue(key, value.Length == 0 && key.StartsWith("telemetry.modelOverride.") ? null! : value); // empty model = Auto = cleared
                }
                lock (_gate) { _form.Remove(key); }
            }
            FlushAsync().GetAwaiter().GetResult();
            if (!_store.SaveIfPending()) { SaveMessage = "set.error.save"; Notify(); return; }
            if (_cityDirty && _selectedCity is { } city) SaveCity(city);
            SaveMessage = "set.saved";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveMessage = "set.error.save";
            Notify();
            return;
        }
        Notify();
        if (restartKey is not null && Interlocked.CompareExchange(ref _askingRestart, 1, 0) == 0)
        {
            _ = AskRestartAsync(restartKey, restartValue!);
        }
    }

    // T697 city picker: search state; the chosen city is stored by Save through the weather settings sink.
    private ICitySearch? _citySearch;
    private IWeatherSettingsSink? _citySink;
    private Func<string>? _uiLanguage;
    private string _citySearchText = string.Empty;
    private CityResult? _selectedCity;
    private bool _cityDirty;
    private bool _citySearching;

    public void AttachCitySearch(ICitySearch search, IWeatherSettingsSink sink, Func<string> uiLanguage)
    {
        _citySearch = search;
        _citySink = sink;
        _uiLanguage = uiLanguage;
        RefreshCityState();
    }

    public System.Windows.Input.ICommand SearchCityCommand { get; }

    public string CitySearchText
    {
        get => _citySearchText;
        set { _citySearchText = value ?? string.Empty; Raise(nameof(CitySearchText)); }
    }

    public IReadOnlyList<CityResult> CityResults { get; private set; } = Array.Empty<CityResult>();

    public CityResult? SelectedCity
    {
        get => _selectedCity;
        set
        {
            if (value is not null && !CityResults.Contains(value)) return;
            _selectedCity = value;
            _cityDirty = value is not null;
            Raise(nameof(SelectedCity));
        }
    }

    public string CurrentCityLabel => _citySink?.SavedCityLabel ?? string.Empty;

    public bool HasApiKey => _citySink?.HasKey ?? false;

    public void RefreshCityState()
    {
        Raise(nameof(HasApiKey));
        Raise(nameof(CurrentCityLabel));
    }

    public async Task SearchCityAsync()
    {
        var text = CitySearchText.Trim();
        if (_citySearch is null || _citySearching || text.Length == 0) return;
        if (!HasApiKey) { Raise(nameof(HasApiKey)); return; }
        _citySearching = true;
        try
        {
            CitySearchOutcome outcome;
            try
            {
                outcome = await _citySearch.SearchAsync(text, _uiLanguage!(), CancellationToken.None);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                outcome = new CitySearchOutcome(CitySearchStatus.Offline, Array.Empty<CityResult>());
            }
            await ShowCityOutcomeAsync(outcome);
        }
        finally
        {
            _citySearching = false;
        }
    }

    private async Task ShowCityOutcomeAsync(CitySearchOutcome outcome)
    {
        CityResults = outcome.Status == CitySearchStatus.Found ? outcome.Cities : Array.Empty<CityResult>();
        Raise(nameof(CityResults));
        SelectedCity = CityResults.Count == 1 ? CityResults[0] : null;
        if (outcome.Status == CitySearchStatus.NoApiKey) { Raise(nameof(HasApiKey)); return; }
        if (CityResults.Count > 0) return;
        var message = outcome.Status == CitySearchStatus.Offline ? "err.weather.offline.msg" : "err.weather.city-not-found.msg";
        try
        {
            await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Notice", "wx.title", message, DialogButton.Ok, "common.close.btn"));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private void SaveCity(CityResult city)
    {
        _citySink!.SaveSettings(_citySink.LoadKey(), _store.Read("display.units") ?? "metric", city.Lat, city.Lon, city.Label);
        _cityDirty = false;
        Raise(nameof(CurrentCityLabel));
    }

    private void Raise(string property) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));

    public bool HasPendingRestart
    {
        get { lock (_gate) { return RestartKeys.Any(k => _form.TryGetValue(k, out var v) && v != (_store.Read(k) ?? "auto")); } }
    }

    public bool HasUnsaved
    {
        get
        {
            lock (_gate)
            {
                // A model box on Auto holds "" while a never written override reads null: the same state.
                return _cityDirty || _form.Any(kv => kv.Value != (_store.Read(kv.Key)
                    ?? (kv.Key.StartsWith("telemetry.modelOverride.", StringComparison.Ordinal) ? string.Empty : null)));
            }
        }
    }

    private async Task ShowStandbyFailedAsync()
    {
        try
        {
            await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.Notice", "set.general.autostart.label", "set.error.standby", DialogButton.Ok, "common.close.btn"));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    public async Task<bool> ConfirmExitAsync()
    {
        if (!HasUnsaved) return true;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = Interlocked.CompareExchange(ref _exitInFlight, done.Task, null);
        if (running != null) return await running;
        try
        {
            var yes = await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.ExitUnsaved", "set.exit.unsaved.title", "set.exit.unsaved.msg", DialogButton.Ok, "dlg.btn.yes", "dlg.btn.no"));
            KeyValuePair<string, string>[] items;
            bool on;
            int delay;
            CityResult? city;
            lock (_gate) { items = _form.ToArray(); on = IsOn("Set.General.Autostart"); delay = CurrentDelay(null); _form.Clear(); city = _cityDirty ? _selectedCity : null; _cityDirty = false; }
            if (yes)
            {
                // Yes is a Save: a held autostart change is applied too; a refused one is not stored.
                var toggled = items.Any(kv => kv.Key == "shell.autostart");
                var applied = _autostart is not null && (toggled || (on && items.Any(kv => kv.Key == "shell.autostartDelaySec")))
                    ? _autostart.Apply(on, delay) : null;
                var standbyFailed = toggled && on && applied?.Reason == StandbyNotInstalledReason;
                if (applied is { Succeeded: false })
                {
                    var refused = toggled ? "shell.autostart" : "shell.autostartDelaySec";
                    items = items.Where(kv => kv.Key != refused).ToArray();
                }
                foreach (var kv in items) Queue(kv.Key, kv.Value);
                await FlushAsync();
                if (city is not null) SaveCity(city);
                SaveMessage = _store.SaveIfPending() ? "set.saved" : "set.error.save";
                if (standbyFailed) await ShowStandbyFailedAsync();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"exit save failed: {ex.GetType().Name}");
            SaveMessage = "set.error.save"; // exit proceeds regardless
        }
        finally
        {
            _ = Interlocked.Exchange(ref _exitInFlight, null);
            done.SetResult(true);
            Notify();
        }
        return true;
    }

    private async Task AskRestartAsync(string key, string value)
    {
        try
        {
            var yes = await _dialogs.ConfirmAsync(new ConfirmRequest("Dlg.RestartConfirm", "set.restart.title", "set.restart.msg", DialogButton.Ok, "dlg.btn.yes", "dlg.btn.no"));
            if (!yes) { SaveMessage = "set.saved.partial"; return; }
            string current;
            lock (_gate)
            {
                if (!_form.TryGetValue(key, out current!) || current == (_store.Read(key) ?? "auto")) return; // reverted or cleared while the dialog was open
            }
            Queue(key, current);
            await FlushAsync();
            if (!_store.SaveIfPending()) { SaveMessage = "set.error.save"; return; }
            lock (_gate) { if (_form.TryGetValue(key, out var now) && now == current) _form.Remove(key); }
            SaveMessage = "set.saved";
            if (_restarter is not null)
            {
                try { await _restarter.RestartAsync(); }
                catch (Exception) { SaveMessage = "set.error.restart"; }
            }
        }
        catch (Exception)
        {
            SaveMessage = "set.error.save"; // dialog, queue or flush failure: no restart
        }
        finally
        {
            Interlocked.Exchange(ref _askingRestart, 0);
            Notify();
        }
    }

    public void Post(string messageKey) { SaveMessage = messageKey; Notify(); }

    private void Notify()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(SaveMessage)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasPendingRestart)));
    }

    private sealed class ActionCommand(Action run) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }

    private int CurrentDelay(string? candidate) =>
        int.TryParse(candidate ?? GetValue("Set.General.AutostartDelay"), out var d) ? d : 0;

    public Task FlushAsync()
    {
        KeyValuePair<string, string>[] items;
        lock (_gate)
        {
            items = _pending.ToArray();
            _pending.Clear();
        }
        foreach (var kv in items)
        {
            _store.Write(kv.Key, kv.Value);
        }
        return Task.CompletedTask;
    }

    private static bool ParseDelay(string value, out int seconds) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds); // failure leaves 0

    private static InputResult Reject(string errorKey) => new(false, errorKey);

    private void Queue(string key, string value)
    {
        lock (_gate)
        {
            _pending[key] = value;
        }
        var scheduler = SaveScheduler;
        if (scheduler is null) return;
        var gen = System.Threading.Interlocked.Increment(ref _saveGen);
        scheduler.Schedule(500, () =>
        {
            if (System.Threading.Volatile.Read(ref _saveGen) == gen) FlushAsync().GetAwaiter().GetResult();
        });
    }
}

public sealed class WeatherViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private const string KeyName = "weather.apiKey";
    private readonly IWeatherStateSource _weather;
    private readonly IAppSettingsStore _store;
    private readonly IDialogService _dialogs;
    private readonly IWeatherSettingsSink? _sink;
    private bool _hasKey;
    private int _refreshMinutes = 30;
    private readonly Func<string, CancellationToken, Task<OpenTurzx.Core.Weather.KeyTestResult>>? _keyTester;
    private readonly Action<string>? _openUrl;
    private string _statusText = string.Empty;

    public WeatherViewModel(IWeatherStateSource weather, IAppSettingsStore store, IDialogService dialogs)
        : this(weather, store, dialogs, null)
    {
    }

    // RED seam: sink is the WeatherStorage-backed persistence used by the Wx window.
    public WeatherViewModel(IWeatherStateSource weather, IAppSettingsStore store, IDialogService dialogs, IWeatherSettingsSink? sink,
        Func<string, CancellationToken, Task<OpenTurzx.Core.Weather.KeyTestResult>>? keyTester = null, Action<string>? openUrl = null)
    {
        _keyTester = keyTester;
        _openUrl = openUrl;
        _weather = weather;
        _store = store;
        _dialogs = dialogs;
        _sink = sink;
        _hasKey = !string.IsNullOrEmpty(store.Read(KeyName));
        if (sink is not null)
        {
            // One-time migration of a legacy plaintext key out of the settings store.
            string legacy = store.Read(KeyName) ?? string.Empty;
            if (legacy.Length != 0)
            {
                try
                {
                    sink.SaveKey(legacy);
                    store.Write(KeyName, string.Empty);
                }
                catch (Exception)
                {
                }
            }
            _hasKey = _hasKey || sink.HasKey;
            _refreshMinutes = SnapRefresh(sink.RefreshMinutes);
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            _statusText = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(StatusText)));
        }
    }

    public async Task TestKeyAsync(string typedKey)
    {
        if (_keyTester is null)
        {
            return;
        }
        string key = string.IsNullOrEmpty(typedKey) ? _sink?.LoadKey() ?? string.Empty : typedKey;
        var result = await _keyTester(key, CancellationToken.None);
        StatusText = result switch
        {
            OpenTurzx.Core.Weather.KeyTestResult.Valid => "wx.key.test.ok",
            OpenTurzx.Core.Weather.KeyTestResult.Invalid => "wx.key.test.invalid",
            _ => "wx.key.test.unverified",
        };
    }

    public void OpenKeyLink() => _openUrl?.Invoke("https://openweathermap.org/appid");

    public IReadOnlyList<int> RefreshChoices { get; } = new[] { 10, 15, 30, 60, 120, 180, 360, 720 };

    public int RefreshMinutes => _refreshMinutes;

    public string TextMode => _sink?.TextMode ?? "short";

    public InputResult SaveTextMode(string mode)
    {
        if (_sink is null)
        {
            return new InputResult(false, null);
        }
        _sink.SaveTextMode(mode);
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(TextMode)));
        return new InputResult(true, null);
    }

    private static int SnapRefresh(int minutes)
    {
        int[] choices = { 10, 15, 30, 60, 120, 180, 360, 720 };
        int clamped = Math.Clamp(minutes, 10, 720);
        int best = choices[0];
        foreach (int c in choices)
        {
            if (Math.Abs(c - clamped) < Math.Abs(best - clamped))
            {
                best = c;
            }
        }
        return best;
    }

    public InputResult SetRefreshMinutes(int minutes)
    {
        int snapped = SnapRefresh(minutes);
        _sink?.SaveRefreshMinutes(snapped);
        _refreshMinutes = snapped;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(RefreshMinutes)));
        return new InputResult(true, null);
    }

    public InputResult SaveSettings(string apiKey, string units, double lat, double lon, string label)
    {
        apiKey ??= string.Empty;
        if (apiKey.Length != 0 && (apiKey.Length < 16 || apiKey.Length > 64))
        {
            return new InputResult(false, "wx.error.key-length");
        }
        if (_sink is null)
        {
            return new InputResult(false, "wx.error.key-length");
        }
        _sink.SaveSettings(apiKey, units, lat, lon, label);
        _hasKey = apiKey.Length != 0;
        return new InputResult(true, null);
    }

    public string StatusKey => "wx.state." + _weather.State switch
    {
        WeatherState.NoKey => "no-key",
        WeatherState.NoLocation => "no-location",
        WeatherState.InvalidKey => "invalid-key",
        WeatherState.RateLimited => "rate-limited",
        WeatherState.Offline => "offline",
        WeatherState.BadResponse => "bad-response",
        WeatherState.Stale => "stale",
        _ => "ok",
    };

    public string KeyDisplay => _hasKey ? "set" : "none";

    // App language key and codes; chosen on Settings (T1048/T1056), weather follows it.
    public const string LanguageKey = "language";
    internal static readonly string[] LanguageCodes = { "auto", "cs", "de", "en", "fr", "hu", "it", "ja", "ko", "pl", "sk", "ua", "zh-Hans", "zh-Hant" };

    public InputResult SetKeyInput(string text)
    {
        text ??= string.Empty;
        if (text.Length != 0 && (text.Length < 16 || text.Length > 64))
        {
            return new InputResult(false, "wx.error.key-length");
        }
        if (_sink is not null)
        {
            _sink.SaveKey(text);
        }
        else
        {
            _store.Write(KeyName, text);
        }
        _hasKey = text.Length != 0;
        return new InputResult(true, null);
    }

    public async Task<bool> ClearKeyAsync()
    {
        if (!await ConfirmDialogs.ConfirmDestructiveAsync(_dialogs, "wxkey", "key"))
        {
            return false;
        }
        _store.Write(KeyName, string.Empty);
        _sink?.SaveKey(string.Empty);
        _hasKey = false;
        return true;
    }
}
