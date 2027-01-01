// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using EditorWindow = OpenTurzx.App.Views.EditorWindow;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.App.Shell;

// S08 PM1 real adapters. WPF and WinForms share type names, so UI types are fully qualified here.

internal static class ShellPaths
{
    public static string DefaultSettingsDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTURZX");

    public static LocalizationOptions LocalizationFor(string settingsDir, string setting) => new()
    {
        ShippedDir = Path.Combine(AppContext.BaseDirectory, "lang"),
        UserDir = Path.Combine(settingsDir, "lang"),
        Setting = setting,
        OsUiLanguages = new[] { CultureInfo.CurrentUICulture.Name },
    };
}

// sec 2.3 / PM4: creates the settings folder, loads settings.json and writes the defaults file when absent.
internal sealed class SettingsBootstrap : ISettingsBootstrap
{
    public string? ResolvedDir { get; private set; }
    public SettingsStore? Store { get; private set; }

    public bool Load(string? settingsDir)
    {
        var dir = string.IsNullOrWhiteSpace(settingsDir) ? ShellPaths.DefaultSettingsDir() : settingsDir;
        try
        {
            Directory.CreateDirectory(dir);
            var store = new SettingsStore(dir);
            store.Load();
            if (!File.Exists(Path.Combine(dir, "settings.json"))) store.Save();
            ResolvedDir = dir;
            Store = store;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public string Language() =>
        Store?.Model.Get("language") is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s) ? s : "auto";
}

// T328: app UI language (settings.json "language") as neutral pack tag + render culture, re-read when the file changes.
internal sealed class UiLanguage
{
    private readonly string _dir;
    private readonly object _gate = new();
    private DateTime _stamp = DateTime.MinValue;
    private string _tag = "en";

    public UiLanguage(string settingsDir) => _dir = settingsDir;

    public string Tag()
    {
        lock (_gate)
        {
            var path = Path.Combine(_dir, "settings.json");
            var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (stamp == _stamp && _stamp != DateTime.MinValue) return _tag;
            var boot = new SettingsBootstrap();
            var setting = boot.Load(_dir) ? boot.Language() : "auto";
            _tag = new LocalizationService(ShellPaths.LocalizationFor(_dir, setting)).ResolvedTag; // AllowPseudo off: never a pseudo tag
            _stamp = stamp;
            return _tag;
        }
    }

    public CultureInfo Culture()
    {
        var tag = Tag();
        var name = tag switch { "zh-Hans" => "zh-CN", "zh-Hant" => "zh-TW", _ => tag };
        try { return CultureInfo.GetCultureInfo(name); }
        catch (CultureNotFoundException) { return CultureInfo.GetCultureInfo("en-US"); }
    }
}

internal sealed class NullDeviceRuntime : IDeviceRuntime
{
    public void StartDiscovery() { }
    public void StopPipeline() { }
    public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    // T341: never ready on its own; BootstrapOverrides.SensorReadyGateFactory drives readiness in tests.
    public Task<bool> WaitSensorReadyAsync(TimeSpan timeout) => Task.FromResult(false);
}

internal sealed class NullHelperHost : IHelperHost
{
    private readonly Action? _afterStop;
    public NullHelperHost(Action? afterStop) => _afterStop = afterStop;
    public void Stop() => _afterStop?.Invoke();
}

internal static class UiThread
{
    public static void Run(Action a)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) a(); else d.Invoke(a);
    }
}

// sec 2.5 tray icon bound to TrayMenuViewModel.
internal sealed class TrayHost : ITrayHost, OpenTurzx.App.ViewModels.IBalloonSink
{
    private readonly TrayMenuViewModel _vm;
    private System.Windows.Forms.NotifyIcon? _icon;
    private System.Drawing.Icon? _appIcon;
    private System.Windows.Controls.ContextMenu? _wpfMenu;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public TrayHost(TrayMenuViewModel vm) => _vm = vm;

    // T768: tray icon from the embedded app.ico, scaled to the small tray size; caller owns the icon.
    internal static System.Drawing.Icon LoadTrayIcon()
    {
        var info = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/OpenTURZX;component/Assets/app.ico"));
        using var stream = info.Stream;
        return new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
    }

    public void Start() => UiThread.Run(() =>
    {
        if (_icon is not null) return;
        var wpfMenu = new System.Windows.Controls.ContextMenu
        {
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
        };
        foreach (var item in _vm.Items)
        {
            if (!item.Visible) continue;
            var id = item.Id;
            var mi = new System.Windows.Controls.MenuItem { Header = item.Text, Tag = id };
            mi.Click += (_, _) => _vm.Invoke(id);
            wpfMenu.Items.Add(mi);
        }
        _wpfMenu = wpfMenu;
        _appIcon = LoadTrayIcon();
        _icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _appIcon,
            Text = _vm.Tooltip.Length > 63 ? _vm.Tooltip[..63] : _vm.Tooltip,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => HandleClick(e.Button, e.Clicks);
        _icon.MouseDoubleClick += (_, e) => HandleDoubleClick(e.Button);
        _icon.MouseUp += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Right) ShowContextMenu(); };
        SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
    });

    internal void ShowContextMenu()
    {
        if (_wpfMenu is null) return;
        _wpfMenu.IsOpen = true;
        if (System.Windows.PresentationSource.FromVisual(_wpfMenu) is System.Windows.Interop.HwndSource src)
        {
            SetForegroundWindow(src.Handle);
        }
    }

    // T1057: the view model text delegate is bound to the start-up pack, so menu texts are set from the keys.
    private static readonly Dictionary<string, string> MenuKeys = new()
    {
        ["Tray.Show"] = "tray.show.label",
        ["Tray.TurnOn"] = "tray.turnon.label",
        ["Tray.Exit"] = "tray.exit.label",
        ["Tray.ExitOff"] = "tray.exitoff.label",
    };

    private void OnLanguageChanged(SettingsStoreAdapter sender, LocalizationService loc) => UiThread.Run(() =>
    {
        if (_wpfMenu is { } wpfMenu)
        {
            foreach (var obj in wpfMenu.Items)
            {
                if (obj is System.Windows.Controls.MenuItem mi && mi.Tag is string id && MenuKeys.TryGetValue(id, out var key))
                {
                    mi.Header = loc.Get(key);
                }
            }
        }
    });

    // Each item's Text is its localization key; entries are found by Name = item id.
    internal static void Relabel(System.Windows.Forms.ContextMenuStrip menu, IReadOnlyList<TrayItem> items, Func<string, string> text)
    {
        foreach (var item in items)
        {
            if (menu.Items[item.Id] is { } entry) entry.Text = text(item.Text);
        }
    }

    private long _lastLeftClickTick;

    // Single left click opens; the second click of a double click is ignored so Show runs once.
    internal void HandleClick(System.Windows.Forms.MouseButtons button, int clicks)
    {
        if (button == System.Windows.Forms.MouseButtons.Left && clicks < 2)
        {
            _lastLeftClickTick = Environment.TickCount64;
            _vm.Invoke("Tray.Show");
        }
    }

    internal void HandleDoubleClick(System.Windows.Forms.MouseButtons button)
    {
        if (button == System.Windows.Forms.MouseButtons.Left)
        {
            if (_lastLeftClickTick != 0 && Environment.TickCount64 - _lastLeftClickTick < 350) return;
            _vm.Invoke("Tray.Show");
        }
    }

    public void Remove() => UiThread.Run(() =>
    {
        if (_icon is null) return;
        SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;
        if (_wpfMenu is not null) { _wpfMenu.IsOpen = false; _wpfMenu = null; }
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        _icon = null;
        _appIcon?.Dispose();
        _appIcon = null;
    });

    public void NotifyBoot(bool b) => _vm.NotifyBoot(b);

    public void Show(string kind, string text) => UiThread.Run(() =>
        _icon?.ShowBalloonTip(5000, "Open TURZX", text, System.Windows.Forms.ToolTipIcon.Info));
}

internal sealed class MainWindowHost : IMainWindowHost
{
    private readonly string _dir;
    private readonly string _language;
    private readonly bool _noActivate;
    private readonly bool _useRealLibrary;
    private readonly OpenTurzx.App.ViewModels.IAutostartController? _autostart;
    private readonly IDeviceSource _deviceSource;
    private MainWindow? _window;
    private bool _creating;
    private bool _sensorLoading;

    // T658: kept here so a window created later starts in the current state.
    internal void SetSensorLoading(bool loading) => UiThread.Run(() =>
    {
        _sensorLoading = loading;
        _window?.SetLoading(loading);
    });

    // T079: editor shortcut result as themed Notice; {0} in the text is replaced by the reason (empty when none).
    internal static Action<string, string?> BuildEditorNotice(LocalizationService loc, Action<string, string> showNotice)
        => (key, reason) => showNotice(loc.Get("set.editorshortcut.label"), FormatNotice(loc.Get(key), reason));

    private static string FormatNotice(string text, string? reason)
        => reason is not null
            ? text.Replace("{error}", reason)
            : System.Text.RegularExpressions.Regex.Replace(text, @"\s*[:：]?\s*\{error\}", "").TrimEnd();

    private void ShowEditorNotice(string title, string message, LocalizationService loc)
    {
        var d = _window?.Dispatcher ?? System.Windows.Application.Current?.Dispatcher;
        void Show()
        {
            var dlg = OpenTurzx.App.Dialogs.DialogWindow.CreateNotice(title, message, loc, _theme?.Current ?? ThemeMode.Light);
            if (_window is not null) dlg.Owner = _window;
            dlg.ShowDialog();
        }
        if (d is null || d.CheckAccess()) Show(); else d.Invoke(Show);
    }
    private SettingsViewModel? _settingsVm;
    private bool _openEditor;
    private ThemeController? _theme;
    private static int _fontStep;
    private static bool _fontHooked;

    // Windows opened later (editor, dialogs) load fresh style dictionaries and need the current step too.
    private static void HookNewWindows()
    {
        if (_fontHooked) return;
        _fontHooked = true;
        System.Windows.EventManager.RegisterClassHandler(typeof(System.Windows.Window), System.Windows.FrameworkElement.LoadedEvent,
            new System.Windows.RoutedEventHandler((s, _) => FontWeightManager.Apply(_fontStep, (System.Windows.DependencyObject)s)));
    }
    private DeviceSessionManager? _sessions;
    private DeviceSessionConfigProvider? _configProvider;
    private IDeviceFileOps? _fileOps;
    private Action<System.Windows.ReasonSessionEnding>? _noteSessionEnding;
    private OpenTurzx.Core.Logging.RollingLog? _appLog;
    private IDisposable? _unitsWire;
    private OpenTurzx.App.ViewModels.IDebounceScheduler? _settingsDebounce;

    private readonly IFpsStatusSource? _fpsStatus;
    private readonly IWeatherStateSource _weatherSource;
    private readonly OpenTurzx.Core.Weather.WeatherService? _weatherService;

    // T1072: refetch in the new language. RefreshForLanguage blocks on HTTP and the signal arrives on the UI thread.
    private void OnWeatherLanguageChanged(SettingsStoreAdapter sender, LocalizationService loc) =>
        System.Threading.Tasks.Task.Run(() =>
        {
            if (_weatherService is { } svc)
            {
                try
                {
                    var settingsPath = System.IO.Path.Combine(_dir, "weather-settings.json");
                    if (System.IO.File.Exists(settingsPath))
                    {
                        var st = new OpenTurzx.Core.Weather.WeatherStorage(_dir, new DpapiSecretProtector());
                        var cur = st.LoadSettings();
                        if (!string.IsNullOrWhiteSpace(cur.ApiKey) && !string.Equals(cur.TextMode, "localized", StringComparison.Ordinal))
                        {
                            var next = cur with { TextMode = "localized" };
                            st.SaveSettings(next);
                            svc.ApplySettings(next);
                        }
                    }
                }
                catch { }
                svc.RefreshForLanguage();
            }
        });

    // DD3 seam: the composed DevDetail adapters (null in test mode / without a device runtime).
    internal IDeviceSettingsStore? DetailStore { get; }
    internal ILiveDeviceSink? DetailSink { get; }
    // S08 HLP-I6: launcher handed to SettingsViewModel; null in test mode.
    internal OpenTurzx.App.ViewModels.ISensorHelperLauncher? SettingsLauncher { get; }
    // S14 U7 seam: telemetry-fed source behind the Info dashboard (em dashes when no engine is composed).
    internal OpenTurzx.App.ViewModels.IInfoTelemetrySource InfoTelemetrySource { get; }

    // Production composition: real runtime -> devices.json store + session sink (DD3); otherwise plain host.
    internal static MainWindowHost Compose(string settingsDir, string language, bool noActivate,
        OpenTurzx.App.ViewModels.IAutostartController? autostart, ComposedDevices? devices, bool useRealLibrary, OpenTurzx.App.ViewModels.IDebounceScheduler? settingsDebounce = null, bool openEditor = false, OpenTurzx.App.ViewModels.IAppRestarter? restarter = null)
        => new MainWindowHost(settingsDir, language, noActivate, autostart,
            devices is null ? null : new RuntimeDeviceSource(devices.Runtime,
                forget: id => { var store = new OpenTurzx.Core.Settings.SettingsStore(settingsDir); return store.ForgetDevice(id) && !store.HasPendingChanges; },
                known: () => new OpenTurzx.Core.Settings.SettingsStore(settingsDir).KnownDevices()), useRealLibrary, devices?.FpsStatus,
            devices is null ? null : new DevicesJsonDeviceSettingsStore(settingsDir, devices.ConfigProvider),
            devices is null ? null : new SessionLiveDeviceSink(devices.Runtime, devices.Sessions, settingsDir, devices.Log),
            devices?.Weather?.Source, devices?.Weather?.Service, devices?.HelperLauncher,
            new EngineInfoSource(devices?.Engine)) { _fileOps = devices is null ? null : new DeviceFileOpsAdapter(id => devices.Runtime.TryGetLink(id, out OpenTurzx.Core.Frames.IDeviceLink l) ? OpenTurzx.Core.Frames.LinkSeams.Find<OpenTurzx.Core.Transports.IDeviceFileLink>(l) : null, devices.Sessions.GuardManualUpload), _configProvider = devices?.ConfigProvider, _sessions = devices?.Sessions, _appLog = devices?.Log, _settingsDebounce = settingsDebounce, _openEditor = openEditor, _devices = devices, _restarter = restarter, _noteSessionEnding = devices is null ? null : devices.NoteSessionEnding };

    public MainWindowHost(string settingsDir, string language, bool noActivate, OpenTurzx.App.ViewModels.IAutostartController? autostart = null, IDeviceSource? deviceSource = null, bool useRealLibrary = false, IFpsStatusSource? fpsStatus = null,
        IDeviceSettingsStore? detailStore = null, ILiveDeviceSink? detailSink = null, IWeatherStateSource? weatherSource = null,
        OpenTurzx.Core.Weather.WeatherService? weatherService = null, OpenTurzx.App.ViewModels.ISensorHelperLauncher? helperLauncher = null,
        OpenTurzx.App.ViewModels.IInfoTelemetrySource? infoSource = null)
    {
        InfoTelemetrySource = infoSource ?? new EngineInfoSource(null);
        SettingsLauncher = helperLauncher;
        _weatherService = weatherService;
        _weatherSource = weatherSource ?? new FixedWeather();
        DetailStore = detailStore;
        DetailSink = detailSink;
        _fpsStatus = fpsStatus;
        _autostart = autostart;
        _deviceSource = deviceSource ?? new EmptyDeviceSource();
        _dir = settingsDir;
        _language = language;
        _noActivate = noActivate;
        _useRealLibrary = useRealLibrary;
        AutoUpdateCheck = e => _update?.CheckAutoAsync(e) ?? Task.CompletedTask;
        if (useRealLibrary)
        {
            var update = new UpdateCoordinator(CreateUpdateSteps());
            UpdateOpenRequested += (_, _) => _ = update.OpenAsync();
        }
    }

    // Window and update check are read at each call, because both are replaced when the window is rebuilt.
    private UpdateSteps CreateUpdateSteps() => UpdateStepsFactory.Create(
        check: () => _update ?? throw new InvalidOperationException("The main window has not been created."),
        launcher: new ExternalLauncher(),
        settingsDir: _dir,
        createWindow: CreateUpdateWindow,
        show: w =>
        {
            w.Show();
            if (!_noActivate) ActivateWindow(w);
        },
        bringForward: BringForward,
        hasOpenEditors: () => _window?.EditorOpener is { HasOpenEditors: true },
        confirmExit: ConfirmExitAsync,
        exit: static () => AppBootstrap.Lifecycle?.ExitAsync() ?? throw new InvalidOperationException("The app has not been started."));

    private OpenTurzx.App.Dialogs.UpdateWindow CreateUpdateWindow()
    {
        var w = new OpenTurzx.App.Dialogs.UpdateWindow { Owner = _window };
        if (_noActivate)
        {
            w.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            w.Left = w.Top = -32000;
        }
        _theme?.Track(w);
        return w;
    }

    private void BringForward(System.Windows.Window window)
    {
        if (window.WindowState == System.Windows.WindowState.Minimized)
        {
            if (_noActivate) RestoreWindowNoActivate(window);
            else window.WindowState = System.Windows.WindowState.Normal;
        }
        if (!_noActivate) ActivateWindow(window);
    }

    private UpdateCheckSeam? _update;

    // Posted into the banner list when the window is first created, then cleared so it appears only once.
    internal BannerItem? StartupBanner { get; set; }

    // Raised when the new version link in the side bar is clicked.
    internal event EventHandler? UpdateOpenRequested;

    // T348: test seam; a second start must bring the existing window to the foreground.
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    internal Action<System.Windows.Window> ActivateWindow { get; set; } = static w =>
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        if (hwnd != IntPtr.Zero) SetForegroundWindow(hwnd);
        w.Activate();
    };

    // T674: test seam; WindowState=Normal restores with SW_RESTORE, which activates the window.
    internal Action<System.Windows.Window> RestoreWindowNoActivate { get; set; } =
        static w => ShowWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle, SW_SHOWNOACTIVATE);

    private const int SW_SHOWNOACTIVATE = 4;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    // T12a: test seam; default runs the real seam created with the window.
    internal Func<bool, Task> AutoUpdateCheck { get; set; }

    // T12a: reads update.checkEnabled (JSON bool) from settings.json; absent/false/string -> disabled.
    internal void RunAutoUpdateCheck()
    {
        bool enabled = false;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "settings.json")))?["update"]?["checkEnabled"] is JsonValue v
                && v.TryGetValue<bool>(out var b)) enabled = b;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { /* unreadable settings -> disabled */ }
        _ = AutoUpdateCheck(enabled);
    }

    public void Show()
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is not null && !d.CheckAccess())
        {
            _ = d.BeginInvoke(new Action(ShowCore));
            return;
        }
        ShowCore();
    }

    private void ShowCore()
    {
        if (_window?.EditorOpener is { HasOpenEditors: true } opener)
        {
            _window.Dispatcher.BeginInvoke(new Action(() => { if (opener.RequestCloseAll()) ShowWindowNow(); }));
            return;
        }
        ShowWindowNow();
    }

    private void ShowWindowNow()
    {
        if (_creating) return;
        if (_window is null)
        {
            _creating = true;
            try { _window = Create(); }
            finally { _creating = false; }
        }
        _window.SetLoading(_sensorLoading);
        if (_useRealLibrary) RunAutoUpdateCheck();
        if (!_window.IsVisible) _window.Show();
        BringForward(_window);
    }

    public void Hide() => UiThread.Run(() => _window?.Hide());

    public void OpenEditor() => UiThread.Run(() =>
    {
        if (_window?.EditorOpener is { } opener)
        {
            if (_useRealLibrary && opener.RecoveryFolder is null)
                opener.RecoveryFolder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTURZX", "recovery");
            opener.OpenNew();
        }
    });

    public void ShowSettings() => UiThread.Run(() => _window?.ShowSettings());

    public bool ApplyTheme(string path)
    {
        if (_window is not { Dispatcher: { } d }) return false;
        return d.Invoke(() => EditorWindow.LibraryReload is { } reload && reload(path) is null);
    }

    // Tray Exit only: asks the settings page about unsaved work; no window/VM/dispatcher -> no dialog.
    public Task<bool> ConfirmExitAsync()
    {
        var vm = _settingsVm;
        var w = _window;
        var d = w?.Dispatcher;
        if (vm is null || d is null) return Task.FromResult(true);
        return d.InvokeAsync(async () =>
        {
            if (!await vm.ConfirmExitAsync().ConfigureAwait(true)) return false;
            if (w!.EditorOpener is { HasOpenEditors: true } opener && !opener.RequestCloseAll()) return false;
            return true;
        }).Task.Unwrap();
    }

    /// <summary>Test seam: replaces the Windows manufacturer probes (registry, processes, drives).</summary>
    private ComposedDevices? _devices;
    private OpenTurzx.App.ViewModels.IAppRestarter? _restarter;

    internal Func<OpenTurzx.Core.Library.IManufacturerThemeLocator>? LocatorFactory { get; set; }

    // T035: test seam for the first-run legacy-import picker; null + no real library -> import skipped (no OS dialog in tests).
    internal Func<IFilePicker>? FilePickerFactory { get; set; }

    internal Func<bool>? PawnIoProbe { get; set; }

    internal Action<string>? PawnIoPromptOverride { get; set; }

    internal bool TryRunPawnIoFirstRunPrompt(OpenTurzx.Core.Settings.SettingsStore settings, LocalizationService loc, Action<string> openUrl)
    {
        if (!settings.FirstRun) return false;
        if ((PawnIoProbe ?? DeviceRuntimeComposer.PawnIoInstalled)()) return false;
        settings.Save();
        if (PawnIoPromptOverride is { } ov) { ov(ShellActions.PawnIoUrl); return true; }
        if (_useRealLibrary && _window is { } w)
        {
            w.Dispatcher.BeginInvoke(new Action(() =>
            {
                var dlg = OpenTurzx.App.Dialogs.DialogWindow.CreatePawnIoFirstRun(loc);
                dlg.Owner = w;
                dlg.ShowDialog();
                if (dlg.Result == DialogButton.Ok) openUrl(ShellActions.PawnIoUrl);
            }));
            return true;
        }
        return false;
    }

    internal static string[] FilterWholeCpuVolts(IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.VoltSensor>? volts)
    {
        if (volts is null || volts.Count == 0) return Array.Empty<string>();
        static bool IsWholeCpuVolt(OpenTurzx.Core.Telemetry.Providers.VoltSensor v)
        {
            string n = v.Name ?? "";
            string id = v.Id ?? "";
            if (id.StartsWith("/gpu", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("/ram", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("/psu", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("/battery", StringComparison.OrdinalIgnoreCase)) return false;
            if (n.Contains("#", StringComparison.Ordinal)) return false; // exclude per-core Core #1..N VID
            if (n.Contains("Vcore", StringComparison.OrdinalIgnoreCase)
                || n.Contains("CPU Core", StringComparison.OrdinalIgnoreCase)
                || n.Contains("CPU Package", StringComparison.OrdinalIgnoreCase)
                || n.Contains("VSOC", StringComparison.OrdinalIgnoreCase)
                || n.Contains("VDDCR", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        return volts.Where(IsWholeCpuVolt).Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private MainWindow Create()
    {
        var comp = new AppComposition(_dir, ShellPaths.LocalizationFor(_dir, _language));
        comp.Settings.Load();
        OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = comp.Localization.Get;
        ModelFilterBinding.Bind(comp.Settings.Model);
        (InfoTelemetrySource as EngineInfoSource)?.BindUnits(() =>
            OpenTurzx.Core.Settings.SettingsScope.ReadUnits(comp.Settings.Model.Get("display.units")) == "imperial");
        var dialogs = new WindowDialogService(comp.Localization);
        var devices = _deviceSource;
        var store = new SettingsStoreAdapter(comp.Settings,
            tag => new LocalizationService(ShellPaths.LocalizationFor(_dir, tag)));
        if (System.Windows.Application.Current is { } appRes) { var os0 = new WindowsOsThemeSource(); _theme ??= new ThemeController(os0, () => store.Read("ui.theme") ?? "system", appRes.Resources); }
        SettingsStoreAdapter.LanguageChanged -= OnWeatherLanguageChanged;
        SettingsStoreAdapter.LanguageChanged += OnWeatherLanguageChanged;
        var launcher = new ExternalLauncher();
        var weatherVm = WeatherWiring.Build(_weatherSource, store, dialogs,
            new OpenTurzx.Core.Weather.WeatherStorage(_dir, new DpapiSecretProtector()), _weatherService, launcher);
        var banners = new BannerViewModel(new NullBalloonSink(), () => DateTimeOffset.UtcNow);
        var update = _update = new UpdateCheckSeam(launcher, _dir, banners);
        if (StartupBanner is { } start)
        {
            banners.Post(start.Kind, start.TextKey, start.Detail);
            StartupBanner = null;
        }
        Action<string>? post = null;
        var windows = new WindowFactory(comp.Localization, weatherVm, () => _window);
        var shell = new ShellActions(
            FilePickerFactory?.Invoke() ?? new WpfFilePicker(() => _window),
            launcher,
            windows,
            update,
            new LegacyImportSource(comp.Settings, () => _deviceSource.Devices.Select(d => d.Id).ToList()),
            _dir,
            Path.Combine(_dir, "logs"),
            notify: key => post?.Invoke(key),
            shortcuts: new OpenTurzx.Core.Shell.Windows.ShellLinkCreator(),
            notice: BuildEditorNotice(comp.Localization, (t, m) => ShowEditorNotice(t, m, comp.Localization)));
        string libRoot = LibraryPaths.Resolve(comp.Settings);
        var realLib = _useRealLibrary ? new OpenTurzx.Core.Library.ThemeLibrary(libRoot) : null;
        if (realLib is not null)
        {
            realLib.Videos = new OpenTurzx.Core.Library.ThemeVideoLocalizer(Path.Combine(_dir, "video"),
                () => OpenTurzx.Core.Library.ManufacturerVideoLocator.FindVideoRoots(OpenTurzx.Core.Library.ManufacturerProbes.Windows()));
            _ = Task.Run(() => DeviceRuntimeComposer.LocalizeVideos(() => realLib.Videos.LocalizeAll(realLib)));
        }
        // Buffer size of the selected device (import target, editor); null = no selection or unknown.
        DeviceListViewModel? selection = null;
        (int Width, int Height)? SelectedSize() =>
            selection?.SelectedDeviceId is { } id ? _configProvider?.BufferSizeLookup?.Invoke(id) : null;
        var importSource = realLib is null ? null : new LibraryThemeSource(realLib, libRoot, SelectedSize);
        if (_useRealLibrary) ThemeThumbnails.FolderOf = key => OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(realLib!.Root, key);
        var settingsVm = new SettingsViewModel(store, _fpsStatus ?? new FixedFps(), dialogs, SettingsLauncher, shell, _autostart,
            new SensorOptionsSource(() => (InfoTelemetrySource as EngineInfoSource)?.Engine?.AvailableProviders ?? Array.Empty<OpenTurzx.Core.Telemetry.ITelemetryProvider>(),
                () => _devices?.GpuAdapters ?? Array.Empty<OpenTurzx.Core.Telemetry.Providers.IGpuAdapter>(),
                () => new OpenTurzx.Core.Telemetry.Providers.Windows.WindowsNetInterfaces().Interfaces.Where(i => i.IsUp && !i.IsLoopback && !i.IsTunnel).Select(i => i.Name).ToArray(),
                () => FilterWholeCpuVolts(_devices?.FanSensors?.Current.Volts),
                () => OpenTurzx.Core.Telemetry.TelemetryCatalogue.CpuTempSources,
                () => _devices?.FanSensors?.Current is { Status: OpenTurzx.Core.Telemetry.Providers.FanStatus.Ok } s ? s.Fans : Array.Empty<OpenTurzx.Core.Telemetry.Providers.FanSensor>()),
            id => SettingsModelNames.AutoName(k => InfoTelemetrySource.Get(k), store.Read("info.shortNames") == "true", id), restarter: _restarter);
        _settingsVm = settingsVm;
        WeatherLiveComposer.AttachCitySearch(settingsVm,
            _weatherService is null ? null : new OpenTurzx.Core.Weather.WeatherStorage(_dir, new DpapiSecretProtector()),
            _weatherService, new UiLanguage(_dir).Tag);
        if (_devices is not null) _devices.NetUnitSource = () => settingsVm.NetUnitMode;
        post = settingsVm.Post;
        LibraryFolderService? folders = null;
        settingsVm.SaveScheduler = _settingsDebounce ?? new BackgroundDebounceScheduler();
        var lateEditor = new LateEditorOpener();
        var importOpener = new ImportWindowOpener(comp.Localization, new WpfThemeFilePicker(() => _window),
            new LibraryImportAdapter(importSource!, LibraryImportAdapter.FontCheck(() => _window)), () => _window);
        settingsVm.OpenImport = importOpener.ShowImport;
        var themesVm = _useRealLibrary
            ? new ThemeLibraryViewModel(devices, importSource!,
                dialogs, store, new WpfThemeFilePicker(() => _window),
                importOpener, lateEditor,
                DetailStore is { } ads && DetailSink is { } adk ? new ThemeDeviceApplier(ads, adk, _configProvider) : null)
            : new ThemeLibraryViewModel(devices, new EmptyThemeLibrary(), dialogs);
        // S19 4: per-device list needs the panel size, known only with a live runtime (provider lookup).
        if (_useRealLibrary && _configProvider is { } cp)
            themesVm.DeviceLists = new DeviceThemeLists(_dir, () => realLib?.Root ?? libRoot, id => cp.BufferSizeLookup?.Invoke(id));
        if (realLib is not null)
        {
            folders = new LibraryFolderService(realLib, comp.Settings,
                LocatorFactory?.Invoke() ?? new OpenTurzx.Core.Library.ManufacturerThemeLocator(OpenTurzx.Core.Library.ManufacturerProbes.Windows()),
                new WpfThemeFilePicker(() => _window), () => Task.FromResult(OpenTurzx.App.Dialogs.DialogWindow.AskLibraryCopy(comp.Localization)),
                themesVm.RefreshList,
                Path.Combine(AppContext.BaseDirectory, "themes"),
                OpenTurzx.Core.Library.LibraryFolders.DefaultThemesDir, store.IoLock);
        }
        var deviceList = DetailStore is { } ds && DetailSink is { } dk
            ? new DeviceListViewModel(devices, dialogs, ds, dk, new DispatcherDebounceScheduler())
            : new DeviceListViewModel(devices, dialogs);
        selection = deviceList;
        deviceList.FilePicker = new DeviceUploadFilePicker(new WpfFilePicker(() => _window));
        deviceList.FileOps = _fileOps;
        deviceList.ImageFitter = new OpenTurzx.App.Imaging.WicImageFitter();
        var w = new MainWindow(
            deviceList,
            themesVm,
            settingsVm,
            weatherVm,
            banners,
            comp.Localization);
        _window = w;
        _unitsWire?.Dispose();
        _unitsWire = DisplayUnitsLive.Wire(settingsVm, _sessions, _weatherService);
        // S08 exit flush: window Closed plus every app exit path (Application Exit, SessionEnding, ProcessExit for tray Exit).
        void FlushNow()
        {
            try { settingsVm.FlushAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"settings flush failed: {ex.GetType().Name}"); }
            store.SaveIfPending(); // a change that failed earlier (locked file) must not be lost at exit
        }
        EventHandler onProcessExit = (_, _) => FlushNow();
        System.Windows.ExitEventHandler onAppExit = (_, _) => FlushNow();
        System.Windows.SessionEndingCancelEventHandler onSessionEnd = (_, e) => { _noteSessionEnding?.Invoke(e.ReasonSessionEnding); FlushNow(); OpenTurzx.App.App.CloseAllEditorsOnExit(w); OpenTurzx.App.AppBootstrap.SessionEndExit(OpenTurzx.App.AppBootstrap.Lifecycle, System.TimeSpan.FromSeconds(3)); };
        AppDomain.CurrentDomain.ProcessExit += onProcessExit;
        var app = System.Windows.Application.Current;
        if (app is not null) { app.Exit += onAppExit; app.SessionEnding += onSessionEnd; }
        w.Closing += (_, _) => FlushNow(); // S32: X only hides the window, so flush here too
        w.Closed += (_, _) =>
        {
            FlushNow();
            AppDomain.CurrentDomain.ProcessExit -= onProcessExit;
            if (app is not null) { app.Exit -= onAppExit; app.SessionEnding -= onSessionEnd; }
            _unitsWire?.Dispose(); _unitsWire = null;
            dialogs.Detach();
            windows.Detach();
            SettingsStoreAdapter.LanguageChanged -= OnWeatherLanguageChanged;
            importOpener.Detach();
            EditorWindow.LibrarySave = null;
            EditorWindow.LibraryReload = null;
            EditorWindow.LibraryAdd = null;
            EditorWindow.LibraryFreeName = null;
            EditorWindow.PreviewRefresh = null;
        };
        lateEditor.Target = w.EditorOpener;
        // T730: names for the editor's disk sub list; index = PhysicalDrive number (sub 1 = drive 0), unknown = "".
        if (_devices is not null && w.EditorOpener is { } editorOpener)
            editorOpener.DiskNamesSource = () =>
            {
                var models = new SortedDictionary<int, string>();
                System.IO.DriveInfo[] drives;
                try { drives = System.IO.DriveInfo.GetDrives(); }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
                foreach (var drive in drives.Where(d => d.DriveType == System.IO.DriveType.Fixed))
                {
                    try
                    {
                        foreach (var disk in new OpenTurzx.Core.Telemetry.Providers.Windows.WindowsDriveCandidate(drive).ResolveDisks())
                            models[disk.Number] = disk.Model;
                    }
                    catch (Exception) { continue; } // unreadable volume: its disk stays number-only, the editor must open
                }
                return models.Count == 0 ? Array.Empty<string>()
                    : Enumerable.Range(0, models.Keys.Last() + 1).Select(n => models.GetValueOrDefault(n, "")).ToArray();
            };
        // T975: the editor's binding picker offers the composed extra sensors; null source = empty list.
        if (_devices is not null && w.EditorOpener is { } opener)
        {
            opener.ExtraSensorsSource = () => _devices.ExtraSensors?.Sensors ?? Array.Empty<OpenTurzx.Core.Telemetry.Providers.ExtraSensor>();
            opener.ExtraSensorValueLookup = id => _devices.FormatExtraSensorValue(id);
            opener.SupportedHardwareKeysSource = () => _devices.HardwareSensors?.GetPresentKeys();
        }
        // T600: panel name and buffer size of the selected device for the editor; null = no selection or unknown.
        if (_devices is { } composed && _configProvider is not null && w.EditorOpener is { } targetOpener)
            targetOpener.TargetDisplayLookup = () =>
                deviceList.SelectedDeviceId is { } id && composed.Runtime.TryGetLink(id, out IDeviceLink l)
                && (l as IDeviceIdentity)?.PanelName is { } panel && SelectedSize() is { } size
                    ? (panel, size.Width, size.Height) : null;
        if (_openEditor) { _openEditor = false; w.Dispatcher.BeginInvoke(new Action(() => w.EditorOpener?.OpenNew())); }
        // S19 2 / 3: first-start import in the background, throttled rescan on activation; both rebuild the per-device lists.
        if (realLib is not null)
        {
            var maint = new LibraryMaintenance(comp.Settings, realLib,
                LocatorFactory?.Invoke() ?? new OpenTurzx.Core.Library.ManufacturerThemeLocator(OpenTurzx.Core.Library.ManufacturerProbes.Windows()),
                () => UiThread.Run(themesVm.RefreshList), ioLock: store.IoLock);
            maint.HintReady += r => UiThread.Run(() => w.SetAutoImportHint(r));
            w.Activated += (_, _) => _ = Task.Run(maint.OnActivated); // rescan hashes files: off the UI thread
            _ = maint.RunFirstStartAsync();
        }
        if (comp.Settings.FirstRun && (FilePickerFactory is not null || _useRealLibrary))
        {
            comp.Settings.Save(); // first start creates settings.json even when the import is cancelled
            w.Dispatcher.BeginInvoke(new Action(shell.ImportOld));
        }
        TryRunPawnIoFirstRunPrompt(comp.Settings, comp.Localization, url => shell.OpenPawnIoPage());
        w.ThemesRoot = libRoot;
        if (folders is not null) folders.RootChanged += r => UiThread.Run(() => w.ThemesRoot = r);
        EditorWindow.PreviewRefresh = RefreshPreview;
        // T403: the editor's File.Apply writes the library folder, then reloads every device running that theme.
        EditorWindow.LibrarySave = (id, model) =>
        {
            // T721: the editor still holds the name without the suffix the library entry got when it was added.
            string name = model.Name;
            var entries = OpenTurzx.Core.Library.ThemeEntryReader.Read(w.ThemesRoot ?? string.Empty);
            string? current = entries.FirstOrDefault(e => string.Equals(e.ThemeId, id, StringComparison.OrdinalIgnoreCase))?.Name;
            if (current is not null && HasNumberSuffix(current) && string.Equals(current[..^4], name, StringComparison.OrdinalIgnoreCase)
                && entries.Any(e => !string.Equals(e.ThemeId, id, StringComparison.OrdinalIgnoreCase) && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
                model.Name = current;
            string? error;
            try { error = SaveLibraryTheme(w.ThemesRoot, id, model); }
            finally { model.Name = name; }
            if (error is null) UiThread.Run(themesVm.RefreshList); // T711: the gallery reloads its thumbnails
            return error;
        };
        // T801: a library theme's restore copy is one archive of its folder under <root>/.restore.
        EditorWindow.LibraryKeepRestoreCopy = id => KeepLibraryRestoreCopy(w.ThemesRoot, id);
        EditorWindow.LibraryHasRestoreCopy = id => HasLibraryRestoreCopy(w.ThemesRoot, id);
        EditorWindow.LibraryRestore = id =>
        {
            var result = RestoreLibraryTheme(w.ThemesRoot, id);
            if (result.Model is not null) UiThread.Run(themesVm.RefreshList);
            return result;
        };
        // T719: a saved new theme is imported into the library as its own entry.
        EditorWindow.LibraryAdd = path =>
        {
            if (string.IsNullOrEmpty(w.ThemesRoot)) return (null, "theme library folder is not set");
            var lib = realLib ?? new OpenTurzx.Core.Library.ThemeLibrary(w.ThemesRoot!);
            var size = SelectedSize();
            var result = lib.ImportArchive(path, OpenTurzx.Core.Library.DuplicatePolicy.ImportAsCopy, size?.Width, size?.Height);
            if (result.ThemeIds.Count == 0) return (null, result.Errors[0].Message);
            string id = result.ThemeIds[0];
            // T721: a name already in the library keeps both entries; the new one gets a suffix.
            // Core stores the import under its resolution folder.
            string parent = Path.GetDirectoryName(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(w.ThemesRoot!, id)) ?? w.ThemesRoot!;
            var doc = OpenTurzx.Core.OpenTheme.OpenThemeLoader.LoadFolder(Path.Combine(parent, id));
            string unique = UniqueThemeName(w.ThemesRoot!, doc.Name, id);
            string? error = null;
            if (unique != doc.Name)
            {
                doc.Name = unique;
                error = SaveLibraryTheme(parent, id, doc);
            }
            UiThread.Run(themesVm.RefreshList);
            return (id, error);
        };
        EditorWindow.LibraryFreeName = name =>
            string.IsNullOrEmpty(w.ThemesRoot) || string.IsNullOrEmpty(name) ? name : UniqueThemeName(w.ThemesRoot!, name, "");
        EditorWindow.LibraryReload = id =>
        {
            if (DetailStore is not { } settings || DetailSink is not { } sink) return null;
            try
            {
                foreach (var d in _deviceSource.Devices)
                    if (string.Equals(settings.Load(d.Id).ActiveThemeId, id, StringComparison.OrdinalIgnoreCase)) sink.ApplyTheme(d.Id, id);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        };
        w.AttachUpdate(update, shell.CheckUpdateNow, () => UpdateOpenRequested?.Invoke(this, EventArgs.Empty));
        w.DeviceVisibilityStore = store;
        w.AttachInfo(InfoTelemetrySource, new DispatcherUiTick(), settingsVm);
        // TH1: palette from ui.theme + OS (fixed fake source in test mode: no registry reads).
        IOsThemeSource os = _useRealLibrary ? new WindowsOsThemeSource() : new FixedOsThemeSource();
        _theme ??= new ThemeController(os, () => store.Read("ui.theme") ?? "system",
            System.Windows.Application.Current?.Resources ?? w.Resources);
        if (System.Windows.Application.Current is null) ThemeManager.Apply(_theme.Current, w.Resources);
        _theme.Track(w);
        // TH2: persist the pending ui.theme first (ThemeController reads the store), then reapply live.
        settingsVm.UiThemeChanged += (_, _) =>
        {
            settingsVm.FlushAsync().GetAwaiter().GetResult();
            _theme?.Reapply();
        };
        // T1050: font step on the application and every open window; applied now, before the first window shows.
        var fontLanguage = comp.Localization.ResolvedTag;
        void ApplyFontStep()
        {
            var stored = int.TryParse(store.Read("ui.fontWeight"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
            var step = FontWeightManager.EffectiveStep(stored, fontLanguage);
            var app = System.Windows.Application.Current;
            if (app is not null) FontWeightManager.Apply(step, app.Resources);
            foreach (var window in (app?.Windows.Cast<System.Windows.Window>() ?? Enumerable.Empty<System.Windows.Window>()).Append(w).Distinct())
                FontWeightManager.Apply(step, (System.Windows.DependencyObject)window);
            _fontStep = step;
        }
        ApplyFontStep();
        HookNewWindows();
        settingsVm.FontWeightChanged += (_, _) =>
        {
            settingsVm.FlushAsync().GetAwaiter().GetResult();
            ApplyFontStep();
        };
        void OnFontLanguageChanged(SettingsStoreAdapter sender, LocalizationService loc) => UiThread.Run(() =>
        {
            if (sender != store) return;
            fontLanguage = loc.ResolvedTag;
            ApplyFontStep();
        });
        SettingsStoreAdapter.LanguageChanged += OnFontLanguageChanged;
        w.Closed += (_, _) => SettingsStoreAdapter.LanguageChanged -= OnFontLanguageChanged;
        w.ThemeChangedHook = () => _theme?.Reapply();
        w.AppLog = _appLog;
        if (_noActivate)
        {
            w.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
            w.Left = -32000;
            w.Top = -32000;
            w.ShowActivated = false;
        }
        return w;
    }

    // T722: renders the content into the theme preview before a save; a failed render or encode keeps the old one.
    private static void RefreshPreview(OpenTurzx.Core.OpenTheme.OpenThemeDocument model)
    {
        if (string.IsNullOrEmpty(model.Preview)) return;
        string extension = Path.GetExtension(model.Preview).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg")) return;
        int width = model.Canvas.Width, height = model.Canvas.Height;
        using var rasterizer = new OpenTurzx.App.Imaging.WpfTextRasterizer();
        var renderer = new OpenTurzx.App.Imaging.ThemeThumbnailRenderer(
            new OpenThemeRenderer(new OpenTurzx.App.Imaging.WicImageDecoder(), rasterizer),
            new OpenTurzx.Editor.TelemetrySampleSource(OpenTurzx.Editor.TelemetrySourceMode.Fake), DateTime.Now);
        var image = renderer.Get(model, width, height);
        if (image.Pixels.AsSpan().SequenceEqual(OpenTurzx.App.Imaging.ThemeThumbnailRenderer.Placeholder(width, height).Pixels)) return;
        byte[] bytes;
        try
        {
            bytes = extension == ".png" ? new OpenTurzx.App.Imaging.WicPngEncoder().Encode(image)
                : new OpenTurzx.App.Imaging.WicJpegEncoder().Encode(image, 95);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return; } // the save continues with the old preview
        string path = model.Preview;
        // The import dedupes by content, so the preview can be an element's own image: never overwrite that one.
        if (ReferencedAssets(string.Empty, model, includePreview: false).Contains(Path.GetFullPath(path)))
        {
            string type = extension == ".png" ? ".png" : ".jpg";
            path = "preview" + type;
            for (int n = 2; model.Assets.Keys.Contains(path, StringComparer.OrdinalIgnoreCase); n++) path = "preview-" + n + type;
        }
        model.Assets = new Dictionary<string, byte[]>(model.Assets, StringComparer.Ordinal) { [path] = bytes };
        model.Preview = path;
    }

    // T721: the name itself when no other library entry has it, else the first free <base>_NNN.
    private static string UniqueThemeName(string root, string name, string selfId)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in OpenTurzx.Core.Library.ThemeEntryReader.Read(root))
            if (!string.Equals(entry.ThemeId, selfId, StringComparison.OrdinalIgnoreCase)) taken.Add(entry.Name);
        if (!taken.Contains(name)) return name;
        string stem = HasNumberSuffix(name) && taken.Contains(name[..^4]) ? name[..^4] : name;
        for (int n = 1; ; n++)
        {
            string candidate = stem + "_" + n.ToString("D3", CultureInfo.InvariantCulture);
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    // T721: ends with an underscore and three digits.
    private static bool HasNumberSuffix(string name) =>
        name.Length > 4 && name[^4] == '_' && char.IsAsciiDigit(name[^3]) && char.IsAsciiDigit(name[^2]) && char.IsAsciiDigit(name[^1]);

    // T403: writes the edited theme back into its folder (theme.json last). Returns null on success, else the error text.
    private static string? SaveLibraryTheme(string? root, string themeId, OpenTurzx.Core.OpenTheme.OpenThemeDocument model)
    {
        string dir = Path.GetFullPath(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(root ?? string.Empty, themeId));
        string manifest = Path.Combine(dir, "theme.json");
        if (string.IsNullOrEmpty(root) || !File.Exists(manifest)) return "theme.json not found: " + manifest;
        try
        {
            // T709: must be read before theme.json is overwritten.
            HashSet<string> previous;
            try { previous = ReferencedAssets(dir, OpenTurzx.Core.OpenTheme.OpenThemeLoader.LoadFolder(dir)); }
            catch (OpenTurzx.Core.OpenTheme.OpenThemeLoadException) { previous = new(); } // unreadable old theme: no file is known to be its asset, so none is deleted
            using var package = new MemoryStream();
            OpenTurzx.Core.OpenTheme.OpenThemeWriter.Save(model, package);
            package.Position = 0;
            using var zip = new ZipArchive(package, ZipArchiveMode.Read);
            string prefix = dir + Path.DirectorySeparatorChar;
            var files = new List<ZipArchiveEntry>();
            foreach (var e in zip.Entries)
                if (!e.FullName.EndsWith('/')) files.Add(e);
            files.Sort((x, y) => (x.FullName == "theme.json").CompareTo(y.FullName == "theme.json"));
            foreach (var e in files)
            {
                string target = Path.GetFullPath(Path.Combine(dir, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("entry outside folder");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string temp = target + ".tmp";
                try
                {
                    using (var o = File.Create(temp))
                    using (var i = e.Open())
                        i.CopyTo(o);
                    File.Move(temp, target, true);
                }
                finally { File.Delete(temp); }
            }
            // T708: the folder no longer matches the imported original: drop its dedupe hash and source copy.
            File.Delete(Path.Combine(dir, "content.sha256"));
            string source = Path.Combine(dir, "source");
            if (Directory.Exists(source)) Directory.Delete(source, recursive: true);
            // T709: drop the assets the old theme.json referenced and the new one does not; other files stay.
            previous.ExceptWith(ReferencedAssets(dir, model));
            foreach (string path in previous)
            {
                string name = Path.GetFileName(path);
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)
                    || name.Equals("theme.json", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("preview.", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".hash", StringComparison.OrdinalIgnoreCase)) continue;
                File.Delete(path);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return ex.Message; }
    }

    // T801: outside the theme folder, so neither a load nor an export picks it up; '.' folders are never listed.
    private static string RestoreCopyPath(string root, string themeId) => Path.Combine(root, ".restore", themeId + ".otheme");

    // T801: ids are reused after delete + reimport: a copy older than the folder belongs to the previous theme.
    private static bool HasLibraryRestoreCopy(string? root, string themeId)
    {
        if (string.IsNullOrEmpty(root)) return false;
        string dir = OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(root, themeId);
        var copy = new FileInfo(RestoreCopyPath(root, themeId));
        return File.Exists(Path.Combine(dir, "theme.json")) && copy.Exists && copy.LastWriteTimeUtc >= Directory.GetCreationTimeUtc(dir);
    }

    // T801: snapshot of the just saved folder. Returns null on success or without a theme there, else the error text.
    private static string? KeepLibraryRestoreCopy(string? root, string themeId)
    {
        if (string.IsNullOrEmpty(root)) return null;
        string dir = OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(root, themeId);
        if (!File.Exists(Path.Combine(dir, "theme.json"))) return null;
        string copy = RestoreCopyPath(root, themeId);
        string temp = copy + ".tmp";
        try
        {
            var model = OpenTurzx.Core.OpenTheme.OpenThemeLoader.LoadFolder(dir);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            try
            {
                using (var o = File.Create(temp)) OpenTurzx.Core.OpenTheme.OpenThemeWriter.Save(model, o);
                File.Move(temp, copy, true);
            }
            finally { File.Delete(temp); }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or OpenTurzx.Core.OpenTheme.OpenThemeLoadException) { return ex.Message; }
    }

    // T801: writes the copy back over the theme folder. (null, null) = no usable copy, the folder is untouched.
    private static (OpenTurzx.Core.OpenTheme.OpenThemeDocument? Model, string? Error) RestoreLibraryTheme(string? root, string themeId)
    {
        if (string.IsNullOrEmpty(root) || !HasLibraryRestoreCopy(root, themeId)) return (null, null);
        OpenTurzx.Core.OpenTheme.OpenThemeDocument model;
        try
        {
            using var copy = File.OpenRead(RestoreCopyPath(root, themeId));
            model = OpenTurzx.Core.OpenTheme.OpenThemeLoader.Load(copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or OpenTurzx.Core.OpenTheme.OpenThemeLoadException) { return (null, null); }
        if (SaveLibraryTheme(root, themeId, model) is { } error) return (null, error);
        return (model, null);
    }

    // T709: full paths of the files the document's preview and elements point to.
    private static HashSet<string> ReferencedAssets(string dir, OpenTurzx.Core.OpenTheme.OpenThemeDocument document, bool includePreview = true)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? reference)
        {
            if (!string.IsNullOrEmpty(reference)) paths.Add(Path.GetFullPath(Path.Combine(dir, reference)));
        }
        if (includePreview) Add(document.Preview);
        foreach (var element in document.Elements)
        {
            switch (element)
            {
                case OpenTurzx.Core.OpenTheme.OpenImageElement image: Add(image.Source); break;
                case OpenTurzx.Core.OpenTheme.OpenHandElement hand: Add(hand.Source); break;
                case OpenTurzx.Core.OpenTheme.OpenVideoElement video: Add(video.Source); Add(video.Still); break;
                case OpenTurzx.Core.OpenTheme.OpenLabelElement label: Add(label.Font.FontAsset); break;
                case OpenTurzx.Core.OpenTheme.OpenDateTimeElement time: Add(time.Font.FontAsset); break;
                case OpenTurzx.Core.OpenTheme.OpenWeatherElement weather: Add(weather.Font.FontAsset); break;
            }
        }
        return paths;
    }
}

// Trailing delay on the thread pool: the debounced settings write never runs on the UI thread.
internal sealed class BackgroundDebounceScheduler : OpenTurzx.App.ViewModels.IDebounceScheduler
{
    public void Schedule(int delayMs, Action callback) =>
        _ = Task.Delay(delayMs).ContinueWith(_ => { try { callback(); } catch (Exception) { } }, TaskScheduler.Default);
}

internal sealed class EmptyDeviceSource : IDeviceSource
{
    public IReadOnlyList<DeviceInfo> Devices { get; } = Array.Empty<DeviceInfo>();
    public event EventHandler? Changed { add { } remove { } }
    public bool Forget(string id) => false;
}

internal sealed class EmptyThemeLibrary : IThemeLibrary
{
    public IReadOnlyList<string> Themes { get; } = Array.Empty<string>();
}

internal sealed class FixedFps : IFpsStatusSource
{
    public FpsState State => FpsState.Off;
    public event EventHandler? Changed { add { } remove { } }
}

internal sealed class FixedWeather : IWeatherStateSource
{
    public WeatherState State => WeatherState.NoKey;
    public event EventHandler? Changed { add { } remove { } }
}

internal sealed class WindowDialogService : IDialogService
{
    private LocalizationService _loc;
    public WindowDialogService(LocalizationService loc)
    {
        _loc = loc;
        SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
    }

    // T1070: follows the live language; only the field changes, so no UI marshaling is needed.
    internal void Detach() => SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;

    private void OnLanguageChanged(SettingsStoreAdapter sender, LocalizationService loc) => _loc = loc;

    // Test seam: replaces the modal show.
    internal Action<System.Windows.Window>? ShowOverride { get; init; }

    public Task<bool> ConfirmAsync(ConfirmRequest request)
    {
        var dlg = OpenTurzx.App.Dialogs.DialogWindow.Create(request, _loc);
        var app = System.Windows.Application.Current;
        // IsVisible excludes never-shown, hidden and closed windows, which WPF rejects as Owner.
        var owner = app?.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w != dlg && w.IsActive && w.IsVisible)
            ?? (app?.MainWindow is { IsVisible: true } main && main != dlg ? main : null);
        if (owner is not null) dlg.Owner = owner;
        dlg.WindowStartupLocation = owner is null
            ? System.Windows.WindowStartupLocation.CenterScreen
            : System.Windows.WindowStartupLocation.CenterOwner;
        if (ShowOverride is null) dlg.ShowDialog();
        else ShowOverride(dlg);
        return Task.FromResult(dlg.Result == DialogButton.Ok);
    }
}

internal sealed class SettingsStoreAdapter : IAppSettingsStore
{
    private readonly SettingsStore _store;
    private readonly Func<string, LocalizationService>? _localizationFor;
    public SettingsStoreAdapter(SettingsStore store, Func<string, LocalizationService>? localizationFor = null)
    {
        _store = store;
        _localizationFor = localizationFor;
    }

    // T1057: raised after the stored language really changed; handlers marshal to their own UI thread.
    internal static event Action<SettingsStoreAdapter, LocalizationService>? LanguageChanged;
    public int WriteCount { get; private set; }

    private readonly object _io = new();
    internal object IoLock => _io;

    // False when pending changes could not be saved.
    public bool SaveIfPending()
    {
        try { lock (_io) return !_store.HasPendingChanges || _store.Save(); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"settings not saved: {ex.GetType().Name}");
            return false;
        }
    }

    public string? Read(string key)
    {
        lock (_io) return ReadCore(key);
    }

    private string? ReadCore(string key)
    {
        var n = _store.Model.Get(key);
        if (n is null) return null;
        return n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString();
    }

    public void Write(string key, string value)
    {
        string? changedTag = null;
        lock (_io)
        {
            var before = key == "language" ? ReadCore(key) : null;
            WriteCore(key, value);
            if (key == "language" && ReadCore(key) is { } after && after != before) changedTag = after;
        }

        // Outside the lock: handlers invoke onto UI threads that may themselves wait for _io.
        if (changedTag is not null && _localizationFor is not null) LanguageChanged?.Invoke(this, _localizationFor(changedTag));
    }

    private void WriteCore(string key, string value)
    {
        JsonNode? node;
        try { node = value is null ? null : JsonNode.Parse(value); }
        catch (System.Text.Json.JsonException) { node = null; }
        _store.Model.Set(key, node is JsonValue or JsonArray ? node : JsonValue.Create(value ?? string.Empty));
        _store.Save();
        WriteCount++;
    }
}

// S01 0 / S08 2.3 production device wiring. Test mode composes NullDeviceRuntime instead (AppBootstrap).
internal static class DeviceRuntimeComposer
{
    // The start-up video pass runs unobserved: a failure that ends it is traced, never thrown.
    internal static void LocalizeVideos(Func<int> pass)
    {
        try { pass(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"theme videos not localized: {ex.GetType().Name}"); }
    }

    // T126: OPENTURZX_LOG_LEVEL -> log level (error|warn|info|debug, case-insensitive, trimmed); anything else -> Info.
    internal static OpenTurzx.Core.Logging.LogLevel ParseLogLevel(string? v) => v?.Trim().ToLowerInvariant() switch
    {
        "error" => OpenTurzx.Core.Logging.LogLevel.Error,
        "warn" => OpenTurzx.Core.Logging.LogLevel.Warn,
        "debug" => OpenTurzx.Core.Logging.LogLevel.Debug,
        _ => OpenTurzx.Core.Logging.LogLevel.Info,
    };

    // S26 B4 / T283: helper demand = any cpu.fan / fan.* / cpu.temp / cpu.power binding.
    private static bool IsFanKey(string k) => k.Equals("cpu.fan", StringComparison.OrdinalIgnoreCase) || k.StartsWith("fan.", StringComparison.OrdinalIgnoreCase)
        || k.Equals("cpu.temp", StringComparison.OrdinalIgnoreCase) || k.Equals("cpu.power", StringComparison.OrdinalIgnoreCase);

    // S26 B4: read-only PawnIO probe (HKLM Uninstall\PawnIO DisplayVersion, 64-bit view); never throws.
    internal static bool PawnIoInstalled()
    {
        try
        {
            using var hklm = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
            using var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO", false);
            return k?.GetValue("DisplayVersion") is not null;
        }
        catch (Exception) { return false; }
    }

    // S26 B4: telemetry.sensor.<role> reader (read-only parse, keeps last good value; missing file -> null).
    private static Func<string, string?> SensorSettingReader(string settingsDir)
    {
        var path = Path.Combine(settingsDir, "settings.json");
        var gate = new object();
        (DateTime, long)? stamp = null;
        JsonNode? last = null;
        return key =>
        {
            lock (gate)
            {
                switch (SettingsFileRead.Read(path, ref stamp, out var root))
                {
                    case SettingsReadResult.Missing: last = null; break;
                    case SettingsReadResult.Ok: last = root; break;
                }
                return SettingsModel.Resolve(last, key) is not JsonValue v ? null : v.TryGetValue(out string? s) ? s : v.TryGetValue(out bool b) ? (b ? "true" : "false") : null;
            }
        };
    }

    private sealed class MissingFans : OpenTurzx.Core.Telemetry.Providers.IFanSensors
    {
        public static readonly MissingFans Instance = new();
        private static readonly OpenTurzx.Core.Telemetry.Providers.FanSnapshot Snap = new(OpenTurzx.Core.Telemetry.Providers.FanStatus.Missing, Array.Empty<OpenTurzx.Core.Telemetry.Providers.FanSensor>());
        public OpenTurzx.Core.Telemetry.Providers.FanSnapshot Current => Snap;
    }

    private sealed class EmptyExtraSource : OpenTurzx.Core.Telemetry.Providers.IExtraSensorSource
    {
        public static readonly EmptyExtraSource Instance = new();
        public IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.ExtraSensor> Sensors => Array.Empty<OpenTurzx.Core.Telemetry.Providers.ExtraSensor>();
    }

    private static readonly HashSet<string> FpsDemandKeys = new(StringComparer.OrdinalIgnoreCase)
        { "fps", "fps.low1", "fps.frametime", "fps.mode", "fps.target" };

    private static void WakeCompanionPorts(ComposeOptions options, ISerialPortEnumerator serial)
    {
        if (!OperatingSystem.IsWindows()) return;
        var line = new SerialPortSettings(115200, 8, SerialParity.None, 1, true, true);
        foreach (var s in serial.Enumerate())
        {
            if (s.PnpDeviceId is null || s.PnpDeviceId.IndexOf("VID_1A86&PID_CA88", StringComparison.OrdinalIgnoreCase) < 0) continue;
            var port = options.SerialPortFactory(s.PortName);
            try
            {
                if (!port.Open(line)) continue;
                port.Write(new byte[] { 0, 0, 0, 0, 0, 0xC9 }, 5000);
                options.Log?.Write(OpenTurzx.Core.Logging.LogLevel.Info, "device", "companion wake sent (op 201) on " + s.PortName);
            }
            catch (Exception ex)
            {
                options.Log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "device", "companion wake failed on " + s.PortName + ": " + ex.Message);
            }
            finally
            {
                try { port.Close(); } catch (Exception) { }
            }
        }
    }

    private static ISerialPort CompanionPort(ComposeOptions options, OpenTurzx.Core.Transports.DeviceCandidate candidate)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return new UnavailableSerialPort();
            var ports = new OpenTurzx.Core.Transports.Windows.SerialLocationEnumerator().Enumerate();
            string? name = CompanionLocator.FindCompanion(ports, candidate.Address);
            return name is null ? new UnavailableSerialPort() : options.SerialPortFactory(name);
        }
        catch (Exception ex)
        {
            try { options.Log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "device", "companion port lookup failed: " + ex.GetType().Name + ": " + ex.Message); } catch (Exception) { }
            return new UnavailableSerialPort();
        }
    }

    private static string NewNonce() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private static string CurrentUserSid()
    {
        try { return System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "unknown"; }
        catch (Exception) { return "unknown"; }
    }

    // HLP-I7b (S13): helper-path fps target. pin -> running pinExe pid or none; auto -> foreground unless ignored browser; off -> none.
    private static string? HashFileOrNull(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
        }
        catch (Exception) { return null; }
    }

    internal static string? AppInformationalVersion() =>
        typeof(DeviceRuntimeComposer).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            is [System.Reflection.AssemblyInformationalVersionAttribute a, ..] ? a.InformationalVersion : null;

    private static int? HelperTargetPid(ComposeOptions options, OpenTurzx.Core.Fps.EtwFpsSource fps, OpenTurzx.Core.Fps.IProcessInfo procInfo)
    {
        var o = options.FpsSettings?.Options ?? new OpenTurzx.Core.Fps.FpsTargetOptions();
        switch (o.Mode)
        {
            case OpenTurzx.Core.Fps.FpsMode.Off:
                return null;
            case OpenTurzx.Core.Fps.FpsMode.Pin:
                if (string.IsNullOrEmpty(o.PinnedExe)) return null;
                if (fps.SelectedTargetPid is int sel && string.Equals(procInfo.ExeName(sel), o.PinnedExe, StringComparison.OrdinalIgnoreCase)) return sel;
                try
                {
                    string stem = System.IO.Path.GetFileNameWithoutExtension(o.PinnedExe);
                    foreach (var pr in System.Diagnostics.Process.GetProcessesByName(stem))
                    {
                        using (pr)
                        {
                            if (string.Equals(procInfo.ExeName(pr.Id), o.PinnedExe, StringComparison.OrdinalIgnoreCase)) return pr.Id;
                        }
                    }
                }
                catch (Exception) { }
                return null;
            default:
                if (options.FpsForeground?.ForegroundPid is not int fg || fg == 0) return null;
                if (o.IgnoreBrowsers && OpenTurzx.Core.Fps.FpsTargetSelector.IsBrowserExe(procInfo.ExeName(fg))) return null;
                return fg;
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(int pid, out int sessionId);

    // null = the session could not be read
    private static int? SessionOf(int pid) => ProcessIdToSessionId(pid, out int session) ? session : null;

    private static IEnumerable<ForeignProcessInfo> ListProcesses()
    {
        var result = new List<ForeignProcessInfo>();
        foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
            {
                result.Add(new ForeignProcessInfo(p.Id, p.ProcessName, null, SessionOf(p.Id)));
            }
        }
        return result;
    }

    public static ComposedDevices Compose(ComposeOptions options)
    {
        var discovery = new DeviceDiscovery(options.UsbEnumerator, options.SerialEnumerator, options.HidEnumerator);
        // T1224: one restarter instance passed as both restarter and panelRestarter.
        var restarter = new UsbDeviceRestarter(new SetupApiDeviceControl());
        var factory = new DeviceLinkFactory(
            path => new LazySerialPort(() => options.SerialPortFactory(path)), // S16-00c: port object created on first Open, never while the panel is foreign-owned
            candidate => CompanionPort(options, candidate), // S01 2.9 A5: sibling COM port in the same USB location group
            options.BulkDeviceFactory ?? (path => new WinUsbBulkDevice(path)), // T502: S01 open point O1 closed for bulk (real WinUSB IO)
            _ => new UnavailableHidDevice(), // TODO: S01 open point O1 (real HID IO)
            new ThreadDelay(),
            restarter,
            new OpenTurzx.App.Imaging.WicJpegEncoder(),
            new OpenTurzx.App.Imaging.WicPngEncoder(),
            new OpenTurzx.Core.Telemetry.Providers.Windows.SystemLocalClock(),
            new OpenTurzx.Core.Frames.FrameDeviceSettings(),
            options.Log,
            restarter);
        var provider = new DeviceSessionConfigProvider(options.SettingsDir, options.LibraryRoot, options.Log);
        var runtime = new DeviceRuntime(discovery.Scan, factory.Create, options.Scheduler,
            new DeviceRuntimeOptions
            {
                SleepModeLookup = provider.SleepModeLookup,
                BrightnessLookup = provider.BrightnessLookup,
                CompatStartLookup = ModelFilterBinding.CompatStart,
                Log = options.Log,
                ForeignOwnerProbe = options.ForeignOwnerProbe ?? new ProcessForeignOwnerProbe(ListProcesses, Environment.ProcessId, SessionOf(Environment.ProcessId) ?? 0),
                MigrateDeviceId = (o, n) => SettingsStore.MigrateDeviceId(options.SettingsDir, o, n),
                WakeCompanion = () => WakeCompanionPorts(options, discovery.Serial),
                NameLookup = id => { try { return new DevicesJsonDeviceSettingsStore(options.SettingsDir, provider).Load(id).Name; } catch { return null; } },
            });
        provider.BufferSizeLookup = id =>
        {
            if (!runtime.TryGetLink(id, out IDeviceLink l)) return null;
            string? panel = (l as IDeviceIdentity)?.PanelName;
            DisplayModel? m = panel is null ? null : DisplayModelTable.ByName(panel);
            return m is null ? null : (m.Width, m.Height);
        };
        // S13 PL4: FPS source only when all seams are supplied (older callers compose without FPS).
        OpenTurzx.Core.Fps.EtwFpsSource? fps = null;
        if (options.FpsSessionFactory is { } fpsFactory && options.FpsSessionRegistry is { } fpsRegistry
            && options.FpsPresentSource is { } fpsPresents && options.FpsProcessInfo is { } fpsProcInfo
            && options.FpsProcessAlive is { } fpsAlive && options.FpsForeground is { } fpsFg && options.FpsClock is { } fpsClock)
        {
            int ownPid = Environment.ProcessId;
            var selector = new OpenTurzx.Core.Fps.FpsTargetSelector((options.FpsSettings?.Options ?? new OpenTurzx.Core.Fps.FpsTargetOptions()) with { OwnPid = ownPid }, fpsProcInfo, fpsFg);
            var controller = new OpenTurzx.Core.Fps.FpsSessionController(fpsFactory, fpsRegistry, fpsAlive, fpsClock, ownPid);
            fps = new OpenTurzx.Core.Fps.EtwFpsSource(fpsPresents, selector, new OpenTurzx.Core.Fps.FpsWindow(), controller, fpsClock);
            fpsFactory.EventsLost += fps.ReportEventsLost;
        }
        // S08 HLP-I6: helper launcher + selector (in-process first, helper on needs-admin). Never in test mode (no seams).
        OpenTurzx.App.Shell.ElevatedHelperLauncher? helper = null;
        OpenTurzx.Core.Fps.FpsSourceSelector? selectorSrc = null;
        HelperLink? helperLink = null;
        if (options.ElevatedLauncher is { } elevated && options.HelperPipeConnector is { } pipeConn)
        {
            string helperDir = options.HelperAppDirectory ?? AppContext.BaseDirectory;
            string userSid = CurrentUserSid();
            // S34: permanent-task path only when every seam is supplied (production); expected hash = local helper exe, lazy, once, never throws.
            if (options.AppBuild is { } appBuild && options.PermanentProbe is { } permProbe && options.PermanentTaskRunner is { } permRun
                && options.ServerIdentity is { } serverId && options.PermanentTargetDir is { } permTarget)
            {
                var localHash = new Lazy<string?>(() => HashFileOrNull(Path.Combine(helperDir, OpenTurzx.Core.Helper.PermanentHelperInstaller.HelperExeName)));
                OpenTurzx.Core.Helper.IElevatedLauncher taskLauncher = new OpenTurzx.App.Shell.PermanentTaskElevatedLauncher(elevated,
                    () => localHash.Value is { } h ? permProbe(h) : new OpenTurzx.Core.Helper.PermanentHelperProbe(false, "local helper hash unavailable"),
                    permRun, OpenTurzx.Core.Helper.PermanentHelperInstaller.TaskPrefix + userSid);
                var verified = new OpenTurzx.App.Shell.VerifiedHelperPipeConnector(pipeConn, serverId,
                    Path.Combine(permTarget, OpenTurzx.Core.Helper.PermanentHelperInstaller.HelperExeName));
                helper = new OpenTurzx.App.Shell.ElevatedHelperLauncher(taskLauncher, verified, helperDir,
                    Environment.ProcessId, userSid, NewNonce, appBuild);
            }
            else
            helper = new OpenTurzx.App.Shell.ElevatedHelperLauncher(elevated, pipeConn,
                helperDir, Environment.ProcessId, userSid, NewNonce);
            if (fps is not null)
            selectorSrc = new OpenTurzx.Core.Fps.FpsSourceSelector(fps, (helperLink = new HelperLink(helper, () => HelperTargetPid(options, fps, options.FpsProcessInfo!))),
                () => options.FpsSettings?.Options.Mode == OpenTurzx.Core.Fps.FpsMode.Off ? "off" : "auto",
                options.FpsLaunchRunner ?? (work => Task.Run(work)));
        }
        OpenTurzx.Core.Telemetry.Providers.IGpuAdapters gpuAdapters = options.GpuAdapters ?? new OpenTurzx.Core.Telemetry.Providers.Windows.DxgiPdhGpuAdapters();
        var gpuSelection = new AppGpuSelection(gpuAdapters, options.GpuSettingRead);
        // Native vendor sources only in production (seam null); tests inject fakes.
        IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.IGpuVendorDevices> vendorDevices = options.GpuVendorDevices
            ?? new OpenTurzx.Core.Telemetry.Providers.IGpuVendorDevices[]
            {
                new OpenTurzx.Core.Telemetry.Providers.Windows.NvmlGpuDevices(),
                new OpenTurzx.Core.Telemetry.Providers.Windows.AdlxGpuDevices(),
            };
        var thermalZone = new OpenTurzx.Core.Telemetry.Providers.Windows.PdhThermalZone();
        var providers = new List<ITelemetryProvider>
        {
            new OpenTurzx.Core.Telemetry.Providers.RamProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.WindowsRamInfo()),
            new OpenTurzx.Core.Telemetry.Providers.RamModelProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.WindowsMemoryModuleInfo()),
            new OpenTurzx.Core.Telemetry.Providers.DiskInfoProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.WindowsDiskVolumes()),
            new OpenTurzx.Core.Telemetry.Providers.NetAdaptersProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.WindowsNetAdapters()),
            new OpenTurzx.Core.Telemetry.Providers.DriveProvider(options.Clock, new OpenTurzx.Core.Telemetry.Providers.Windows.WindowsDriveSource(), SensorSettingReader(options.SettingsDir)),
            new OpenTurzx.Core.Telemetry.Providers.NetProvider(options.Clock, new OpenTurzx.Core.Telemetry.Providers.Windows.WindowsNetInterfaces(), SensorSettingReader(options.SettingsDir)),
            new OpenTurzx.Core.Telemetry.Providers.ClockProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.SystemLocalClock()),
            new OpenTurzx.Core.Telemetry.Providers.CpuModelProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.RegistryProcessorName()),
            new OpenTurzx.Core.Telemetry.Providers.CpuCoreProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.PdhCpuCores(), SensorSettingReader(options.SettingsDir)),
            new OpenTurzx.Core.Telemetry.Providers.PhysicalDiskProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.PdhPhysicalDiskList(new OpenTurzx.Core.Telemetry.Providers.Windows.PdhPhysicalDisk()), SensorSettingReader(options.SettingsDir)),
            new OpenTurzx.Core.Telemetry.Providers.CpuClockProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.PdhCpuClock()),
            new OpenTurzx.Core.Telemetry.Providers.AudioVolumeProvider(new OpenTurzx.Core.Telemetry.Providers.Windows.CoreAudioMasterVolume()),
            new OpenTurzx.Core.Telemetry.Providers.GpuProvider(gpuAdapters, gpuSelection),
            new OpenTurzx.Core.Telemetry.Providers.GpuVendorProvider(gpuAdapters, vendorDevices, gpuSelection),
        };
        bool pawnIo = (options.PawnIoProbe ?? PawnIoInstalled)();
        OpenTurzx.Core.Telemetry.Providers.IFanSensors fanSensors = pawnIo && helper is not null ? helper.Fans : MissingFans.Instance;
        providers.Add(new OpenTurzx.Core.Telemetry.Providers.FanRoleProvider(fanSensors, SensorSettingReader(options.SettingsDir)));
        OpenTurzx.Core.Telemetry.Providers.ExtraSensorProvider extraSensors = new(pawnIo && helper is not null ? helper.Fans : EmptyExtraSource.Instance, null, fanSensors)
        {
            ValuesById = pawnIo && helper is not null ? () => helper.Fans.ExtraValues : null,
        };
        providers.Add(extraSensors);
        var cpuTempSetting = SensorSettingReader(options.SettingsDir);
        OpenTurzx.Core.Telemetry.Providers.HelperHardwareSensorProvider? hwSensors = null;
        if (pawnIo && helper is not null)
        {
            double? ReadCpuTempMode(string? mode)
            {
                if (mode is null) return null;
                if (mode == TelemetryCatalogue.CpuTempDefaultSource) return helper.Fans.CpuTemp;

                var sensors = helper.Fans.Sensors;
                var values = helper.Fans.ExtraValues;
                if (sensors.Count == 0 || values.Count == 0) return helper.Fans.CpuTemp;

                bool wantMax = mode == TelemetryCatalogue.CpuTempCoreMaxSource;
                double sum = 0;
                int count = 0;
                double max = double.MinValue;
                foreach (var s in sensors)
                {
                    if (s.Unit != "°C") continue;
                    if (!s.Id.StartsWith("/amdcpu/", StringComparison.OrdinalIgnoreCase)
                        && !s.Id.StartsWith("/intelcpu/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!values.TryGetValue(s.Id, out double? val) || val is not { } v || !double.IsFinite(v)) continue;

                    if (!wantMax && (s.Name.Equals("Core Average", StringComparison.OrdinalIgnoreCase)
                        || s.Name.Equals("CPU Die (average)", StringComparison.OrdinalIgnoreCase)))
                        return v;
                    if (wantMax && s.Name.Equals("Core Max", StringComparison.OrdinalIgnoreCase))
                        return v;

                    if (s.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase)
                        || s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase)
                        || s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (s.Name.StartsWith("CCD", StringComparison.OrdinalIgnoreCase)
                        || s.Name.StartsWith("Core #", StringComparison.OrdinalIgnoreCase)
                        || s.Name.StartsWith("CPU Core", StringComparison.OrdinalIgnoreCase))
                    {
                        sum += v;
                        count++;
                        if (v > max) max = v;
                    }
                }
                return count > 0 ? (wantMax ? max : sum / count) : helper.Fans.CpuTemp;
            }

            providers.Add(new OpenTurzx.Core.Telemetry.Providers.HelperCpuSensorProvider(
                () => ReadCpuTempMode(TelemetryCatalogue.ResolveCpuTempSource(cpuTempSetting("telemetry.cpuTempSensor"))),
                () => helper.Fans.CpuPower,
                () => ReadCpuTempMode(TelemetryCatalogue.CpuTempDieAverageSource),
                () => ReadCpuTempMode(TelemetryCatalogue.CpuTempCoreMaxSource)));
            hwSensors = new OpenTurzx.Core.Telemetry.Providers.HelperHardwareSensorProvider(helper.Fans, () => helper.Fans.ExtraValues);
            providers.Add(hwSensors);
        }
        if (fps is not null) providers.Add(new OpenTurzx.Core.Telemetry.FpsProvider(selectorSrc is not null ? selectorSrc : fps));
        if (options.AppFontRoot is { } fontRoot) new OpenTurzx.App.Imaging.WpfFontCatalog(fontRoot).RegisterAppFonts();
        var rasterizer = new OpenTurzx.App.Imaging.WpfTextRasterizer();
        ComposedDevices? composedRef = null;
        Func<LocalizationService>? locSource = null;
        if (options.UiLanguage is { } language)
        {
            var windGate = new object();
            LocalizationService? windLoc = null;
            string? windTag = null;
            locSource = () =>
            {
                var tag = language.Tag();
                lock (windGate)
                {
                    if (windLoc is null || tag != windTag)
                    {
                        windLoc = new LocalizationService(ShellPaths.LocalizationFor(options.SettingsDir, tag));
                        windTag = tag;
                    }
                    return windLoc;
                }
            };
        }
        Func<string, string>? windNameSource = locSource is null ? null : code => locSource().WindName(code);
        Func<string>? levelWordSource = locSource is null ? null : () => locSource().Get("data.weather.level.label");
        Func<string, string>? moonNameSource = locSource is null ? null : key => { var v = locSource().Get("data.weather.moon." + key); return v.StartsWith("[!", StringComparison.Ordinal) ? string.Empty : v; };
        Func<string>? feelsWordSource = locSource is null ? null : () => { var v = locSource().Get("weather.feels.short"); return v.StartsWith("[!", StringComparison.Ordinal) ? "Feels" : v; };
        Func<string>? loadingWordSource = locSource is null ? null : () => { var v = locSource().Get("panel.loading"); return v.StartsWith("[!", StringComparison.Ordinal) ? "LOADING ..." : v; };
        if (options.WeatherService is { } weatherSource)
            providers.Add(new OpenTurzx.Core.Telemetry.WeatherProvider(new WeatherServiceAdapter(weatherSource, windNameSource, levelWordSource)));
        // S06: production OS-seam providers (safe-mode class only); remaining providers still TODO.
        var engine = new TelemetryEngine(options.Clock, new TaskReadScheduler(), providers.ToArray(),
            new TelemetryEngineOptions(
                ModelFilter: ModelFilterBinding.Filter,
                ReadTimeoutMs: 2000,
                TimeoutTripThreshold: 3,
                TimeoutBreakerMs: 5000,
                StaleMinMs: 10000));
        var renderer = new OpenThemeRenderer(new OpenTurzx.App.Imaging.WicImageDecoder(), rasterizer) { NetModeSource = () => composedRef?.NetUnitSource() ?? OpenTurzx.Core.Telemetry.NetUnitMode.Bytes, CultureSource = options.UiLanguage is { } ui ? ui.Culture : null, WindNameSource = windNameSource, LevelWordSource = levelWordSource, MoonPhaseNameSource = moonNameSource, FeelsWordSource = feelsWordSource };
        var data = new EngineRenderData(engine, options.WeatherService);
        var fpsSettings = options.FpsSettings;
        bool lastDemand = false;
        bool ModeOff() => fpsSettings?.Options.Mode == OpenTurzx.Core.Fps.FpsMode.Off;
        void SetFpsKeys(bool on)
        {
            lastDemand = on;
            if (helper is not null) helper.Fans.FpsDemand = on && fps is not null;
            if (selectorSrc is not null) selectorSrc.SetDemand(lastDemand); else fps?.SetDemand(lastDemand && !ModeOff());
        }
        // S26 B4: one helper for fans iff fan demand AND PawnIO; declined/missing never re-prompt (launcher _declined).
        void SetFanKeys(bool on)
        {
            if (!pawnIo || helper is null) return;
            helper.Fans.FanDemand = on; // off: stop polling fans; the helper stays alive (no relaunch/UAC on later demand)
            if (!on) return;
            helper.Fans.FpsDemand = lastDemand && fps is not null;
            _ = (options.FpsLaunchRunner ?? (work => Task.Run(work)))(() => helper.RequestElevationAsync());
        }
        int weatherPrimed = 0;
        Action<IReadOnlyCollection<TelemetryBinding>> demandSink = bindings =>
        {
            extraSensors.SetDemandedKeys(bindings.Select(b => b.Key).Where(k => k.StartsWith("extra.", StringComparison.Ordinal)));
            engine.SetDemand(bindings.Concat(EngineInfoSource.Bindings));
            if (options.WeatherService is { } wx)
            {
                bool wantWx = bindings.Any(b => b.Key.StartsWith("weather", StringComparison.OrdinalIgnoreCase));
                wx.Demand = wantWx;
                wx.ForecastDemand = bindings.Any(b => b.Key.Equals("weather.forecast", StringComparison.OrdinalIgnoreCase));
                wx.AirQualityDemand = bindings.Any(b => b.Key.Equals("weather.aqi", StringComparison.OrdinalIgnoreCase) || b.Key.Equals("weather.pm25", StringComparison.OrdinalIgnoreCase));
                // Trigger immediate first weather fetch instead of waiting 15s for the first WeatherLiveComposer tick.
                if (wantWx && Interlocked.Exchange(ref weatherPrimed, 1) == 0)
                    _ = Task.Run(() => { try { wx.Tick(); } catch (Exception) { } });
            }
            SetFpsKeys(bindings.Any(b => FpsDemandKeys.Contains(b.Key)));
            SetFanKeys(bindings.Any(b => IsFanKey(b.Key) || b.Key.StartsWith("extra.", StringComparison.Ordinal)));
        };
        Action? onSettingsChanged = null;
        if (fps is not null && fpsSettings is not null)
        {
            onSettingsChanged = () =>
            {
                fps.SetOptions(fpsSettings.Options with { OwnPid = Environment.ProcessId });
                if (selectorSrc is not null) selectorSrc.SetDemand(lastDemand); else fps.SetDemand(lastDemand && !ModeOff());
            };
            fpsSettings.Changed += onSettingsChanged;
        }
        Lazy<IReadOnlyList<string>> videoRoots = new(() =>
        {
            var roots = new List<string>();
            string localVideo = Path.Combine(options.SettingsDir, "video");
            if (Directory.Exists(localVideo)) roots.Add(localVideo);
            roots.AddRange(OpenTurzx.Core.Library.ManufacturerVideoLocator.FindVideoRoots(
                OpenTurzx.Core.Library.ManufacturerProbes.Windows()));
            return roots;
        });
        int helperPrimedEngine = 0;
        int readySettleTicks = 0;
        long composeStartMs = options.Clock.MonotonicMs;
        Func<bool> isTelemetryReady = () =>
        {
            long elapsed = options.Clock.MonotonicMs - composeStartMs;
            if (engine.Get("cpu.load").Status != TelemetryStatus.Ok) return false;
            if (elapsed < 9000 && engine.Get("gpu.load").Status != TelemetryStatus.Ok) return false;
            if (elapsed < 9000 && engine.Get("gpu.temp").Status == TelemetryStatus.NullNotReady) return false;
            if (elapsed < 3000 && engine.Get("net.down").Status != TelemetryStatus.Ok) return false;
            if (pawnIo && helper is not null)
            {
                var fs = fanSensors.Current.Status;
                bool hwDone = fs is OpenTurzx.Core.Telemetry.Providers.FanStatus.Ok
                    or OpenTurzx.Core.Telemetry.Providers.FanStatus.Missing
                    or OpenTurzx.Core.Telemetry.Providers.FanStatus.Error
                    or OpenTurzx.Core.Telemetry.Providers.FanStatus.Declined;
                if (!hwDone) return false;
                if (fs == OpenTurzx.Core.Telemetry.Providers.FanStatus.Ok)
                {
                    if (Interlocked.Exchange(ref helperPrimedEngine, 1) == 0)
                    {
                        try { engine.Tick(); } catch (Exception) { }
                        return false;
                    }
                    if (elapsed < 5500 && engine.Get("cpu.temp").Status != TelemetryStatus.Ok)
                        return false;
                }
            }
            if (options.WeatherService is { Demand: true, Current: null } && elapsed < 3000)
                return false;
            if (lastDemand && !ModeOff() && selectorSrc is not null && elapsed < 4500)
            {
                if (!selectorSrc.IsRunning) return false;
                var fpsSt = engine.Get("fps").Status;
                if (fpsSt is TelemetryStatus.NullNotReady or TelemetryStatus.NullNeedsAdmin) return false;
            }
            // One extra 250ms settle tick so all async TaskReadScheduler reads finish before switching from LOADING to live.
            return Interlocked.Increment(ref readySettleTicks) >= 2;
        };
        var sessions = new DeviceSessionManager(runtime, provider.Get,
            (doc, opts) => new ThemeFrameSource(doc, renderer, new OptionsRenderData(data, opts), () => DateTime.Now),
            options.Scheduler, options.Clock, demandSink: demandSink, log: options.Log,
            videoResolver: doc => ThemeVideoResolver.Resolve(doc, videoRoots.Value),
            isTelemetryReady: isTelemetryReady,
            loadingFrameFactory: doc => renderer.RenderLoading(doc.Canvas.Width, doc.Canvas.Height, loadingWordSource?.Invoke() ?? "LOADING ..."));
        if (int.TryParse(SensorSettingReader(options.SettingsDir)("display.refreshMs"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int initRefreshMs)
            && initRefreshMs is 250 or 1000)
        {
            sessions.ApplyGlobalRefreshMs(initRefreshMs);
        }
        EtwFpsStatusSource? status = fps is null ? null
            : selectorSrc is not null ? new EtwFpsStatusSource(selectorSrc, () => ModeOff() ? "off" : "auto", selectorSrc)
            : new EtwFpsStatusSource(fps, () => ModeOff() ? "off" : "auto");
        IDisposable? tick = fps is null && helper is null ? null : options.Scheduler.Every(TimeSpan.FromMilliseconds(250), () =>
        {
            if (fps is null) { helper!.Client?.Tick(null); return; } // fan-only: heartbeat + fan poll
            if (selectorSrc is not null) { selectorSrc.Tick(); helperLink?.Heartbeat(); } else fps.Tick();
            status!.Poll();
        });
        // T219: the engine is stepped by the host, not by the (lazily built) main window.
        IDisposable engineTick = options.Scheduler.Every(TimeSpan.FromMilliseconds(250), engine.Tick);
        IDisposable? fpsTick = fps is null ? tick : new CompositeDisposable(tick!, fps);
        var composed = new ComposedDevices(runtime, sessions, engine, fpsTick is null ? engineTick : new CompositeDisposable(engineTick, fpsTick));
        composedRef = composed;
        composed.GpuAdaptersSource = () => gpuAdapters.Adapters;
        composed.FpsStatus = status;
        composed.HelperLauncher = helper;
        composed.PawnIoPresent = pawnIo;
        composed.ConfigProvider = provider;
        // Fast startup warm-up during Splash: prime EngineInfoSource demand + 200ms PDH 2nd sample + immediate Helper launch if PawnIO present.
        engine.SetDemand(EngineInfoSource.Bindings);
        _ = Task.Run(async () =>
        {
            try
            {
                engine.Tick();
                await Task.Delay(220).ConfigureAwait(false);
                engine.Tick();
            }
            catch (Exception) { }
        });
        if (pawnIo && helper is not null)
        {
            helper.Fans.FanDemand = true;
            _ = (options.FpsLaunchRunner ?? (work => Task.Run(work)))(() => helper.RequestElevationAsync());
        }
        composed.FpsSource = selectorSrc;
        composed.FanSensors = fanSensors;
        composed.ExtraSensors = extraSensors;
        composed.HardwareSensors = hwSensors;
        composed.ExtraValuesLookup = pawnIo && helper is not null ? () => helper.Fans.ExtraValues : null;
        composed.ThermalZone = thermalZone;
        composed.FpsKeysHook = SetFpsKeys;
        composed.FanKeysHook = SetFanKeys;
        composed.DemandSink = demandSink;
        composed.Renderer = renderer;
        if (helper is not null) composed.AddCleanup(helper.Stop);
        if (onSettingsChanged is not null) composed.AddCleanup(() => fpsSettings!.Changed -= onSettingsChanged);
        composed.AddCleanup(rasterizer.Dispose);
        if (options.GpuVendorDevices is null)
            foreach (var d in vendorDevices) if (d is IDisposable disp) composed.AddCleanup(disp.Dispose);
        return composed;
    }

    // S08 6.3 / audit cause 5: settings dir -> SettingsDir, LibraryRoot and <dir>\logs.
    public static ComposedDevices Create() => Create(ShellPaths.DefaultSettingsDir());

    // A compose override is a test seam: it must not pick up the real user font folder.
    internal static string? ProductionFontRoot(Func<ComposeOptions, ComposedDevices>? compose) =>
        compose is null ? OpenTurzx.App.Views.MissingFontsWindow.DefaultFontsRoot : null;

    public static ComposedDevices Create(string settingsDir, Func<ComposeOptions, ComposedDevices>? compose = null,
        string? appFontRoot = null)
    {
        OpenTurzx.Core.Logging.RollingLog? log = null;
        try
        {
            log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions
            {
                Directory = Path.Combine(settingsDir, "logs"),
                MinLevel = ParseLogLevel(Environment.GetEnvironmentVariable("OPENTURZX_LOG_LEVEL")),
            });
        }
        catch (Exception) { }
        log?.Write(OpenTurzx.Core.Logging.LogLevel.Info, "app", "app start");
        bool startedLocked = compose is null && BootServiceClient.IsServiceAvailable() && BootServiceClient.IsWorkstationLocked();
        if (compose is null && !startedLocked) BootServiceClient.Claim();
        var etw = new OpenTurzx.Core.Fps.Windows.EtwTraceSessionFactory();
        var procs = new OpenTurzx.Core.Fps.Windows.WindowsProcessInfo();
        var fpsSettings = new FpsSettingsAdapter(settingsDir);
        var clock = new SystemTimeSource();
        var scheduler = new TimerScheduler(log);
        var uiLanguage = new UiLanguage(settingsDir);
        var weather = WeatherLiveComposer.Compose(settingsDir, false, new DpapiSecretProtector(),
            OpenTurzx.Core.Shell.NetworkPolicy.CreateDefaultTransport(), clock, scheduler, new RollingWeatherLog(log), uiLanguage.Tag);
        var devices = (compose ?? Compose)(new ComposeOptions
        {
        AppFontRoot = appFontRoot ?? ProductionFontRoot(compose),
        ElevatedLauncher = new OpenTurzx.Core.Helper.Windows.ShellExecuteElevatedLauncher(),
        HelperPipeConnector = new OpenTurzx.Core.Helper.Windows.NamedPipeHelperConnector(),
        HelperAppDirectory = AppContext.BaseDirectory,
        AppBuild = AppInformationalVersion(),
        PermanentTargetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenTURZX", "Helper"),
        PermanentProbe = hash => new OpenTurzx.Core.Helper.PermanentHelperInstaller(new OpenTurzx.Core.Helper.Windows.WindowsPermanentFileSystem(),
            new OpenTurzx.Core.Helper.Windows.WindowsPermanentTasks(), new OpenTurzx.Core.Helper.Windows.WindowsPermanentAcl(),
            new OpenTurzx.Core.Helper.Windows.WindowsPermanentIdentity())
            .Probe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenTURZX", "Helper"),
                OpenTurzx.Core.Helper.PermanentHelperInstaller.HelperExeName, hash),
        PermanentTaskRunner = OpenTurzx.App.Shell.RegisteredTaskRunner.Run,
        ServerIdentity = OpenTurzx.App.Shell.WindowsServerIdentity.IsElevatedProgramFilesHelper,
        WeatherService = weather.Service,
        UiLanguage = uiLanguage,
        UsbEnumerator = new OpenTurzx.Core.Transports.Windows.UsbDeviceEnumerator(),
        SerialEnumerator = new OpenTurzx.Core.Transports.Windows.SerialPortEnumerator(),
        HidEnumerator = new OpenTurzx.Core.Transports.Windows.HidEnumerator(),
        SerialPortFactory = port => new OpenTurzx.Core.Transports.Windows.SerialPortAdapter(port),
        SettingsDir = settingsDir,
        LibraryRoot = LibraryPaths.Resolve(settingsDir),
        Log = log,
        Scheduler = scheduler,
        Clock = clock,
        FpsSessionFactory = etw,
        FpsSessionRegistry = new OpenTurzx.Core.Fps.Windows.EtwTraceSessionRegistry(),
        FpsPresentSource = etw.Presents,
        FpsProcessInfo = procs,
        FpsProcessAlive = procs,
        FpsForeground = new OpenTurzx.Core.Fps.Windows.WindowsForegroundInfo(),
        FpsClock = new OpenTurzx.Core.Fps.Windows.WindowsFpsClock(),
        FpsSettings = fpsSettings,
        GpuSettingRead = AppGpuSelection.SettingsReader(settingsDir),
        });
        devices.Weather = weather;
        if (compose is null)
        {
            devices.EnableBootServiceHandoff = true;
            devices.SetStartedLocked(startedLocked);
            var (rot, br) = BootServiceClient.ReadSavedDisplaySettings(settingsDir);
            BootServiceClient.SyncDisplayAsync(rotation: rot, brightness: br, language: uiLanguage.Tag());
        }
        devices.Log = log;
        devices.AddCleanup(weather.Dispose);
        // S13 sec 5: Environment.Exit skips Dispose; stop the ETW session on ProcessExit, unhook on dispose.
        EventHandler onExit = (_, _) => { try { devices.Finish(); } catch (Exception) { } try { etw.Dispose(); } catch (Exception) { } };
        AppDomain.CurrentDomain.ProcessExit += onExit;
        devices.AddCleanup(() => { log?.Write(OpenTurzx.Core.Logging.LogLevel.Info, "app", "app stop"); log?.Dispose(); fpsSettings.Dispose(); AppDomain.CurrentDomain.ProcessExit -= onExit; try { etw.Dispose(); } catch (Exception) { } });
        return devices;
    }
}

internal sealed class CompositeDisposable : IDisposable
{
    private readonly IDisposable[] _items;
    public CompositeDisposable(params IDisposable[] items) => _items = items;
    public void Dispose()
    {
        foreach (var d in _items) { try { d.Dispose(); } catch (Exception) { } }
    }
}

internal sealed class TaskReadScheduler : IReadScheduler
{
    private sealed class Ticket : IReadTicket
    {
        private readonly Task<object?> _task;
        public Ticket(Task<object?> task) => _task = task;
        public bool IsCompleted => _task.IsCompleted;
        public object? Value => _task.Status == TaskStatus.RanToCompletion ? _task.Result : null;
        public Exception? Fault => _task.IsFaulted ? _task.Exception!.GetBaseException() : null;
    }

    public IReadTicket Start(ITelemetryProvider provider, string key, string sub) =>
        new Ticket(Task.Run(() => provider.Read(key, sub)));
}

internal sealed class SystemTimeSource : ITimeSource { public long MonotonicMs => Environment.TickCount64; }

internal sealed class TimerScheduler : IDeviceScheduler
{
    private readonly OpenTurzx.Core.Logging.RollingLog? _log;
    public TimerScheduler(OpenTurzx.Core.Logging.RollingLog? log = null) => _log = log;

    public System.Threading.Tasks.Task RunFirst(Action work) => System.Threading.Tasks.Task.Run(work);

    public IDisposable Every(TimeSpan period, Action tick)
    {
        int inFlight = 0;
        return new Timer(_ =>
        {
            if (Interlocked.Exchange(ref inFlight, 1) != 0) return;
            try { tick(); }
            catch (Exception ex)
            {
                try { _log?.Write(OpenTurzx.Core.Logging.LogLevel.Error, "device", "scheduled tick failed: " + ex.GetType().Name + ": " + ex.Message); } catch (Exception) { }
            }
            finally { Volatile.Write(ref inFlight, 0); }
        }, null, period, period);
    }
}

internal sealed class ThreadDelay : IDelay { public void Sleep(int ms) => Thread.Sleep(ms); }
internal interface ISetupDiDeviceControl
{
    IReadOnlyList<string> PresentUsbInstanceIds();
    bool Disable(string instanceId);
    bool Enable(string instanceId);
}

// UD:7 real USB restart. Matches present USB parent devices of known panels by VID/PID (IUsbDeviceRestarter carries no device argument).
internal sealed class UsbDeviceRestarter : IUsbDeviceRestarter, OpenTurzx.Core.Transports.IPanelUsbRestarter
{
    private static readonly System.Text.RegularExpressions.Regex VidPid = new(
        @"^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?!&MI_)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // A device that is still starting after a replug rejects Enable for a while (Code 22 if we give up).
    private const int EnableTries = 10;
    private const int EnableRetryMs = 500;

    private readonly ISetupDiDeviceControl _control;
    private readonly Action<int> _sleep;
    private readonly Action<string>? _log;

    public UsbDeviceRestarter(ISetupDiDeviceControl control, Action<int>? sleep = null, Action<string>? log = null)
    {
        _control = control;
        _sleep = sleep ?? Thread.Sleep;
        _log = log;
    }

    public bool Restart()
    {
        var matched = new List<(string Id, string Panel)>();
        foreach (var id in _control.PresentUsbInstanceIds())
        {
            var m = VidPid.Match(id);
            if (!m.Success) continue;
            int vid = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int pid = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (SerialPanelTable.ByUsbId(vid, pid) != null) matched.Add((id, $"VID_{vid:X4}&PID_{pid:X4}"));
        }
        if (matched.Count == 0) return false;
        bool allOk = true;
        foreach (var (id, panel) in matched)
        {
            if (!_control.Disable(id))
            {
                _log?.Invoke("USB restart: Disable failed for " + panel);
                // A failed call may still have taken effect: never leave the panel disabled.
                TryEnable(id, panel);
                allOk = false;
                continue;
            }
            bool enabled = TryEnable(id, panel);
            for (int attempt = 1; !enabled && attempt < EnableTries; attempt++)
            {
                _sleep(EnableRetryMs);
                enabled = TryEnable(id, panel);
            }
            allOk &= enabled;
        }
        return allOk;
    }

    private bool TryEnable(string instanceId, string panel)
    {
        if (_control.Enable(instanceId)) return true;
        _log?.Invoke("USB restart: Enable failed for " + panel);
        return false;
    }

    // T1224: scoped restart for a specific panel instance id.
    public bool Restart(string? pnpInstanceId)
    {
        if (string.IsNullOrWhiteSpace(pnpInstanceId))
        {
            _log?.Invoke("USB restart: instance id is null or empty");
            return false;
        }
        var matched = _control.PresentUsbInstanceIds()
            .FirstOrDefault(id => string.Equals(id, pnpInstanceId, System.StringComparison.OrdinalIgnoreCase));
        if (matched == null)
        {
            _log?.Invoke("USB restart: instance not found");
            return false;
        }
        var m = VidPid.Match(matched);
        if (!m.Success) return false;
        int vid = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int pid = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        string? panel = SerialPanelTable.ByUsbId(vid, pid) != null ? $"VID_{vid:X4}&PID_{pid:X4}" : null;
        if (panel == null) return false;
        if (!_control.Disable(matched))
        {
            _log?.Invoke("USB restart: Disable failed for " + panel);
            TryEnable(matched, panel);
            return false;
        }
        bool enabled = TryEnable(matched, panel);
        for (int attempt = 1; !enabled && attempt < EnableTries; attempt++)
        {
            _sleep(EnableRetryMs);
            enabled = TryEnable(matched, panel);
        }
        return enabled;
    }
}

// Real SetupAPI implementation (needs admin for DIF_PROPERTYCHANGE; every failure returns false/empty, never throws).
internal sealed class SetupApiDeviceControl : ISetupDiDeviceControl
{
    private const uint DigcfPresent = 0x2;
    private const uint DigcfAllClasses = 0x4;
    private const uint DifPropertyChange = 0x12;
    private const uint DicsEnable = 1;
    private const uint DicsDisable = 2;
    private const uint DicsFlagGlobal = 1;
    private static readonly nint InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData { public uint CbSize; public Guid ClassGuid; public uint DevInst; public nuint Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpPropchangeParams { public uint CbSize; public uint InstallFunction; public uint StateChange; public uint Scope; public uint HwProfile; }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint SetupDiGetClassDevsW(nint classGuid, string enumerator, nint hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern nint SetupDiCreateDeviceInfoList(nint classGuid, nint hwndParent);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiOpenDeviceInfoW(nint set, string instanceId, nint hwndParent, uint openFlags, ref SpDevinfoData data);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(nint set, uint index, ref SpDevinfoData data);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInstanceId(nint set, ref SpDevinfoData data, System.Text.StringBuilder id, uint size, out uint required);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiSetClassInstallParams(nint set, ref SpDevinfoData data, ref SpPropchangeParams p, uint size);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(uint installFunction, nint set, ref SpDevinfoData data);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint set);

    private static bool TryId(nint set, ref SpDevinfoData d, out string id)
    {
        var sb = new System.Text.StringBuilder(512);
        bool ok = SetupDiGetDeviceInstanceId(set, ref d, sb, (uint)sb.Capacity, out _);
        id = ok ? sb.ToString() : string.Empty;
        return ok;
    }

    public IReadOnlyList<string> PresentUsbInstanceIds()
    {
        var ids = new List<string>();
        // By enumerator, not by interface: a disabled device is still present but has no active interface.
        nint set = SetupDiGetClassDevsW(0, "USB", 0, DigcfPresent | DigcfAllClasses);
        if (set == InvalidHandle) return ids;
        try
        {
            var d = new SpDevinfoData { CbSize = (uint)Marshal.SizeOf<SpDevinfoData>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref d); i++)
                if (TryId(set, ref d, out var id)) ids.Add(id);
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return ids;
    }

    public bool Disable(string instanceId) => Change(instanceId, DicsDisable);
    public bool Enable(string instanceId) => Change(instanceId, DicsEnable);

    // Opens the devnode by instance id (no interface filter). On true the caller must destroy the list.
    private static bool TryOpen(string instanceId, out nint set, ref SpDevinfoData d)
    {
        set = InvalidHandle;
        if (string.IsNullOrEmpty(instanceId)) return false;
        set = SetupDiCreateDeviceInfoList(0, 0);
        if (set == InvalidHandle) return false;
        d.CbSize = (uint)Marshal.SizeOf<SpDevinfoData>();
        if (SetupDiOpenDeviceInfoW(set, instanceId, 0, 0, ref d)) return true;
        SetupDiDestroyDeviceInfoList(set);
        return false;
    }

    // Read-only: true when Change would be able to open this device.
    internal static bool CanLocate(string instanceId)
    {
        var d = default(SpDevinfoData);
        if (!TryOpen(instanceId, out nint set, ref d)) return false;
        SetupDiDestroyDeviceInfoList(set);
        return true;
    }

    private static bool Change(string instanceId, uint state)
    {
        var d = default(SpDevinfoData);
        if (!TryOpen(instanceId, out nint set, ref d)) return false;
        try
        {
            var p = new SpPropchangeParams
            {
                CbSize = 8, InstallFunction = DifPropertyChange,
                StateChange = state, Scope = DicsFlagGlobal, HwProfile = 0,
            };
            return SetupDiSetClassInstallParams(set, ref d, ref p, (uint)Marshal.SizeOf<SpPropchangeParams>())
                && SetupDiCallClassInstaller(DifPropertyChange, set, ref d);
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }
}

// TODO S01 open point O1: real USB/HID IO. Until then these report unavailable (Open() is false).
internal sealed class UnavailableSerialPort : ISerialPort
{
    public bool Open(SerialPortSettings settings) => false;
    public void Close() { }
    public bool Write(byte[] data, int timeoutMs) => false;
    public byte[] Read(int length, int timeoutMs) => Array.Empty<byte>();
}

// Defers the real port construction to the first Open (a Busy panel never touches its COM port).
internal sealed class LazySerialPort : ISerialPort
{
    private readonly Func<ISerialPort> _create;
    private ISerialPort? _inner;
    public LazySerialPort(Func<ISerialPort> create) { _create = create; }
    private ISerialPort Inner => _inner ??= _create();
    public bool Open(SerialPortSettings settings) => Inner.Open(settings);
    public void Close() { _inner?.Close(); }
    public bool Write(byte[] data, int timeoutMs) => Inner.Write(data, timeoutMs);
    public byte[] Read(int length, int timeoutMs) => Inner.Read(length, timeoutMs);
}

internal sealed class UnavailableBulkDevice : IBulkDevice
{
    public bool Open() => false;
    public void Close() { }
    public IBulkEndpoint? Endpoint => null;
}

internal sealed class UnavailableHidDevice : IHidDevice
{
    public bool Write(byte[] report) => false;
    public byte[]? Read(int length, int timeoutMs) => null;
}

// S02 composition seam (RED stub): no behaviour yet.
internal sealed record ComposeOptions
{
    public required IUsbDeviceEnumerator UsbEnumerator { get; init; }
    public required ISerialPortEnumerator SerialEnumerator { get; init; }
    public required IHidEnumerator HidEnumerator { get; init; }
    public required Func<string, ISerialPort> SerialPortFactory { get; init; }
    public required string SettingsDir { get; init; }
    public required string LibraryRoot { get; init; }
    public required IDeviceScheduler Scheduler { get; init; }
    public required ITimeSource Clock { get; init; }
    // S40 sec 1.3c: app font folder registered for rendering at start; null = register nothing.
    public string? AppFontRoot { get; init; }
    // S08 6.3 file log.
    public OpenTurzx.Core.Logging.RollingLog? Log { get; init; }
    // S13 PL4 FPS seams (RED stub: optional, not wired yet).
    public OpenTurzx.Core.Fps.ITraceSessionFactory? FpsSessionFactory { get; init; }
    public OpenTurzx.Core.Fps.ITraceSessionRegistry? FpsSessionRegistry { get; init; }
    public OpenTurzx.Core.Fps.IPresentSource? FpsPresentSource { get; init; }
    public OpenTurzx.Core.Fps.IProcessInfo? FpsProcessInfo { get; init; }
    public OpenTurzx.Core.Fps.IProcessAlive? FpsProcessAlive { get; init; }
    public OpenTurzx.Core.Fps.IForegroundInfo? FpsForeground { get; init; }
    public OpenTurzx.Core.Fps.IFpsClock? FpsClock { get; init; }
    // S16 UR10 foreign-owner probe seam (null = default process-list probe).
    public OpenTurzx.Core.Transports.IForeignOwnerProbe? ForeignOwnerProbe { get; init; }
    // S13 PL6 options seam (RED stub: declared, not consumed by Compose yet).
    public IFpsSettings? FpsSettings { get; init; }
    // S03/S07: weather source for weather elements; null (tests) shows "--".
    public OpenTurzx.Core.Weather.WeatherService? WeatherService { get; init; }
    // T328: app UI language for render culture; null = thread culture (old behaviour).
    public UiLanguage? UiLanguage { get; init; }
    // S08 HLP-I6 seams (RED stub: declared, not consumed by Compose yet).
    // Runs the FPS selector helper launch; null = production Task.Run (tests inject inline).
    public Func<Func<Task>, Task>? FpsLaunchRunner { get; init; }
    public OpenTurzx.Core.Helper.IElevatedLauncher? ElevatedLauncher { get; init; }
    public OpenTurzx.Core.Helper.IHelperPipeConnector? HelperPipeConnector { get; init; }
    public string? HelperAppDirectory { get; init; }
    // S34 permanent-task seams (all null = per-start runas only).
    public string? AppBuild { get; init; }
    public string? PermanentTargetDir { get; init; }
    public Func<string, OpenTurzx.Core.Helper.PermanentHelperProbe>? PermanentProbe { get; init; }
    public Func<string, string, OpenTurzx.Core.Helper.ElevatedLaunchResult>? PermanentTaskRunner { get; init; }
    public Func<int, string, bool>? ServerIdentity { get; init; }
    // S26 B4: PawnIO installed probe (null = read-only HKLM registry probe).
    public Func<bool>? PawnIoProbe { get; init; }
    // T502: bulk device factory seam (null = production WinUsbBulkDevice, non-null = test fake).
    public Func<string, IBulkDevice>? BulkDeviceFactory { get; init; }
    // S06 GV2 GPU vendor seam (compile-only: not consumed by Compose yet). null = real NVML/ADLX.
    public IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.IGpuVendorDevices>? GpuVendorDevices { get; init; }
    // S30: GPU adapter list (null = DXGI/PDH) and stored telemetry.sensor.gpu reader (null = Automatic).
    public OpenTurzx.Core.Telemetry.Providers.IGpuAdapters? GpuAdapters { get; init; }
    public Func<string?>? GpuSettingRead { get; init; }
}

// S13 PL6: FPS target options from settings (fps.mode / fps.pinExe / fps.ignoreBrowsers / fps.ignoreList); Changed on every settings change.
internal interface IFpsSettings
{
    OpenTurzx.Core.Fps.FpsTargetOptions Options { get; }
    event Action? Changed;
}

// T698: weather.* telemetry from the production WeatherService; weather.text matches the weather element.
internal sealed class WeatherServiceAdapter : IWeatherSource
{
    private readonly OpenTurzx.Core.Weather.WeatherService _service;
    private readonly Func<string, string>? _windName;
    private readonly Func<string>? _levelWord;

    public WeatherServiceAdapter(OpenTurzx.Core.Weather.WeatherService service, Func<string, string>? windName, Func<string>? levelWord)
    {
        _service = service;
        _windName = windName;
        _levelWord = levelWord;
    }

    public WeatherSourceState State => _service.Current.State switch
    {
        OpenTurzx.Core.Weather.WeatherState.NoKey => WeatherSourceState.NoKey,
        OpenTurzx.Core.Weather.WeatherState.Stale => WeatherSourceState.Stale,
        _ => WeatherSourceState.Ok,
    };

    // Numbers are double: the engine and IRenderData.GetValue only treat double as numeric.
    public object? Read(string key)
    {
        var r = _service.Current;
        return key switch
        {
            "weather.text" => OpenTurzx.Core.Render.WeatherText.Compose(r, _windName, _levelWord, string.Equals(_service.DisplayUnits, "imperial", StringComparison.Ordinal)),
            "weather.temp" => (double?)r.Temp,
            "weather.feels" => (double?)r.Feels,
            "weather.min" => (double?)r.Min,
            "weather.max" => (double?)r.Max,
            "weather.humidity" => (double?)r.Humidity,
            "weather.wind" => r.Wind,
            "weather.windDir" => r.WindDir is { } code ? _windName?.Invoke(code) ?? code : null,
            "weather.beaufort" => (double?)r.Beaufort,
            "weather.cond" => (double?)r.ConditionId,
            "weather.icon" => r.Icon,
            "weather.city" => r.City,
            "weather.pressure" => r.PressureHpa is int ph ? (string.Equals(_service.DisplayUnits, "imperial", StringComparison.Ordinal) ? Math.Round(ph * 0.02953, 2) : (double)ph) : null,
            "weather.clouds" => (double?)r.CloudsPct,
            "weather.visibility" => r.VisibilityKm,
            "weather.gust" => r.WindGust,
            "weather.sunrise" => r.SunriseUtc is long sr ? DateTimeOffset.FromUnixTimeSeconds(sr).ToLocalTime().ToString("HH:mm") : null,
            "weather.sunset" => r.SunsetUtc is long ss ? DateTimeOffset.FromUnixTimeSeconds(ss).ToLocalTime().ToString("HH:mm") : null,
            "weather.rain1h" => r.Rain1hMm,
            "weather.aqi" => (double?)r.AirQuality?.Aqi,
            "weather.pm25" => r.AirQuality?.Pm25,
            _ => null, // weather.updated: WeatherReading carries no timestamp.
        };
    }
}

internal sealed class ComposedDevices : IDisposable, IDeviceRuntime
{
    private readonly IDisposable? _extra;
    private readonly IDisposable? _more;
    private Action? _cleanup;

    // S13 PL6 status (set by the composer when FPS seams are supplied).
    public IFpsStatusSource? FpsStatus { get; internal set; }
    public WeatherLive? Weather { get; internal set; }
    // S08 HLP-I6 seams (RED stub: never assigned yet).
    public OpenTurzx.App.ViewModels.ISensorHelperLauncher? HelperLauncher { get; internal set; }
    public OpenTurzx.Core.Telemetry.IFpsSource? FpsSource { get; internal set; }
    // S26 B4: fan source (helper client when PawnIO installed, else Status Missing) and the demand-sink entries.
    public OpenTurzx.Core.Telemetry.Providers.IFanSensors? FanSensors { get; internal set; }
    public bool PawnIoPresent { get; internal set; }
    public OpenTurzx.Core.Telemetry.Providers.ExtraSensorProvider? ExtraSensors { get; internal set; }
    public OpenTurzx.Core.Telemetry.Providers.HelperHardwareSensorProvider? HardwareSensors { get; internal set; }
    public Func<IReadOnlyDictionary<string, double?>>? ExtraValuesLookup { get; internal set; }

    public string? FormatExtraSensorValue(string sensorId)
    {
        if (ExtraValuesLookup is null || ExtraSensors is null) return null;
        var vals = ExtraValuesLookup();
        if (!vals.TryGetValue(sensorId, out var v) || v is not { } x || double.IsNaN(x)) return null;
        var sensor = ExtraSensors.Sensors.FirstOrDefault(s => string.Equals(s.Id, sensorId, StringComparison.Ordinal));
        string unit = sensor?.Unit ?? "";
        string num = unit is "V" or "A" ? x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
            : unit is "MB/s" or "GB" or "W" ? x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
            : x.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(unit) ? num : $"{num} {unit}";
    }
    public OpenTurzx.Core.Telemetry.Providers.Windows.IThermalZone? ThermalZone { get; internal set; }
    internal Action<bool>? FpsKeysHook { get; set; }
    internal Action<bool>? FanKeysHook { get; set; }
    internal Action<IReadOnlyCollection<TelemetryBinding>>? DemandSink { get; set; }
    internal void DemandFpsKeys(bool on) => FpsKeysHook?.Invoke(on);
    internal void DemandFanKeys(bool on) => FanKeysHook?.Invoke(on);
    public DeviceSessionConfigProvider? ConfigProvider { get; internal set; }
    public OpenTurzx.Core.Logging.RollingLog? Log { get; internal set; }
    // S29: net unit source (MainWindowHost wires it to settings); read per frame.
    // S30: adapters the providers use (Settings GPU combo); empty without a runtime.
    public Func<IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.IGpuAdapter>>? GpuAdaptersSource { get; internal set; }
    public IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.IGpuAdapter> GpuAdapters => GpuAdaptersSource?.Invoke() ?? Array.Empty<OpenTurzx.Core.Telemetry.Providers.IGpuAdapter>();
    public Func<OpenTurzx.Core.Telemetry.NetUnitMode> NetUnitSource { get; set; } = () => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;
    // T365: internal read-only renderer accessor for tests to verify CultureSource wiring.
    internal OpenTurzx.Core.Render.OpenThemeRenderer? Renderer { get; set; }

    // Runs once on Dispose, after the runtime/FPS source are released.
    internal void AddCleanup(Action a) => _cleanup += a;

    public bool EnableBootServiceHandoff { get; internal set; }
    private volatile bool _releasedForLock;
    private Task? _lockReleaseTask;
    internal void SetStartedLocked(bool locked) => _releasedForLock = locked;
    // Test seam: every RELEASE to the BootService goes through here.
    internal Action<string> ReleaseDisplay { get; set; } = mode => BootServiceClient.Release(mode);
    // Test seams for the lock/unlock handover.
    internal Func<bool> ServiceAvailable { get; set; } = () => BootServiceClient.IsServiceAvailable();
    internal Func<bool> ClaimDisplay { get; set; } = () => BootServiceClient.Claim();
    internal Task Handover => _lockReleaseTask ?? Task.CompletedTask;
    // Logoff leaves the panel to the service (logo + clock on the sign-in screen); shutdown and Exit turn it off.
    private volatile bool _loggingOff;
    internal void NoteSessionEnding(System.Windows.ReasonSessionEnding reason) => _loggingOff = reason == System.Windows.ReasonSessionEnding.Logoff;
    private string ExitReleaseMode => _loggingOff ? "standby" : "off";

    public ComposedDevices(DeviceRuntime runtime, DeviceSessionManager sessions, IDisposable? extra = null, IDisposable? more = null)
    {
        _more = more;
        Runtime = runtime;
        Sessions = sessions;
        _extra = extra;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (!EnableBootServiceHandoff || Volatile.Read(ref _finished) != 0) return;
        HandleSessionSwitch(e.Reason);
    }

    internal void HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason reason)
    {
        try
        {
            if (reason is Microsoft.Win32.SessionSwitchReason.SessionLock
                or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect
                or Microsoft.Win32.SessionSwitchReason.SessionLogoff)
            {
                if (!ServiceAvailable()) return;
                _releasedForLock = true;
                var previous = _lockReleaseTask;
                _lockReleaseTask = Task.Run(async () =>
                {
                    // A running claim must not follow this standby.
                    if (previous is not null) await previous.ConfigureAwait(false);
                    try { await Runtime.ReleaseAsync(false, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception ex) { LogHandover("release", ex); }
                    try { ReleaseDisplay("standby"); }
                    catch (Exception ex) { LogHandover("standby", ex); }
                });
            }
            else if (reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock
                or Microsoft.Win32.SessionSwitchReason.ConsoleConnect)
            {
                if (!_releasedForLock) return;
                var release = _lockReleaseTask;
                _releasedForLock = false;
                _lockReleaseTask = Task.Run(async () =>
                {
                    // A late standby call must not follow the claim.
                    if (release is not null) try { await release.ConfigureAwait(false); } catch { }
                    if (_releasedForLock) return; // locked again while waiting
                    try
                    {
                        if (!ClaimDisplay()) LogHandover("claim", "refused");
                        Sessions.MarkUnlockStart(System.Environment.TickCount64);
                        Runtime.StartDiscovery();
                    }
                    catch (Exception ex) { LogHandover("claim", ex); }
                });
            }
        }
        catch (Exception ex) { LogHandover("switch", ex); }
    }

    private void LogHandover(string step, Exception ex) => LogHandover(step, ex.GetType().Name + ": " + ex.Message);

    private void LogHandover(string step, string reason) =>
        Log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "bootsvc", "handover " + step + " failed: " + reason);

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        try
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend) Sessions.SystemSuspend();
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume) Sessions.SystemResume();
        }
        catch (Exception) { }
    }

    public DeviceRuntime Runtime { get; }
    public DeviceSessionManager Sessions { get; }
    // Test accessor: the composed telemetry engine (read-only, no wiring).
    public TelemetryEngine? Engine => _extra as TelemetryEngine;

    public async Task<bool> WaitFirstConnectionAsync(TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged() { if (Sessions.ActiveSessionCount > 0) tcs.TrySetResult(true); }
        Runtime.DevicesChanged += OnChanged;
        try
        {
            OnChanged();
            if (tcs.Task.IsCompleted) return true;
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
            return done == tcs.Task && tcs.Task.Result;
        }
        finally { Runtime.DevicesChanged -= OnChanged; }
    }

    // T341 + PawnIO-aware Splash warm-up: waits for cpu.load (~200ms), and when PawnIO is installed also
    // waits for the first Helper hardware snapshot (bounded by timeout) then ticks the engine once so SysInfo opens full.
    public async Task<bool> WaitSensorReadyAsync(TimeSpan timeout)
    {
        if (Engine is not { } engine) return false;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        // Wait for initial device discovery so Sessions.AllSessionsSentFirstFrame reflects the real panel.
        try
        {
            var remaining = timeout - elapsed.Elapsed;
            if (remaining > TimeSpan.Zero) await Task.WhenAny(Runtime.FirstScan, _finishedSignal.Task).WaitAsync(remaining).ConfigureAwait(false);
        }
        catch (Exception) { }
        bool helperTicked = false;
        while (true)
        {
            if (Volatile.Read(ref _finished) != 0) return false;
            bool cpuOk = engine.Get("cpu.load").Status == OpenTurzx.Core.Telemetry.TelemetryStatus.Ok;
            bool hwOk = !PawnIoPresent || FanSensors is null || FanSensors.Current.Status is
                OpenTurzx.Core.Telemetry.Providers.FanStatus.Ok
                or OpenTurzx.Core.Telemetry.Providers.FanStatus.Missing
                or OpenTurzx.Core.Telemetry.Providers.FanStatus.Error
                or OpenTurzx.Core.Telemetry.Providers.FanStatus.Declined;
            if (cpuOk && hwOk)
            {
                if (!helperTicked && PawnIoPresent && FanSensors?.Current.Status == OpenTurzx.Core.Telemetry.Providers.FanStatus.Ok)
                {
                    helperTicked = true;
                    try { engine.Tick(); } catch (Exception) { }
                    // Give the 250ms display session one tick to paint the newly arrived Helper metrics before closing Splash.
                    if (Sessions.ActiveSessionCount > 0)
                        await Task.Delay(350).ConfigureAwait(false);
                }
                if (Sessions.AllSessionsSentFirstFrame) return true;
            }
            if (elapsed.Elapsed >= timeout) return cpuOk;
            await Task.Delay(80).ConfigureAwait(false);
        }
    }

    public Task FirstScan => Runtime.FirstScan;
    public void StartDiscovery()
    {
        // If Windows ARSO launched us behind the lock screen while BootService is active,
        // stay off the USB port until SessionUnlock fires Claim() + StartDiscovery().
        if (_releasedForLock) return;
        Runtime.StartDiscovery();
    }
    public void StopPipeline() => Runtime.StopPipeline();

    public async Task ReleaseAsync(bool forceOff, CancellationToken ct)
    {
        Sessions.Dispose();
        try { await Runtime.ReleaseAsync(forceOff && !_loggingOff, ct).ConfigureAwait(false); }
        finally
        {
            if (EnableBootServiceHandoff) ReleaseDisplay(ExitReleaseMode);
            Finish();
        } // pipe EXIT / tray Exit reach here and never call Dispose: write "app stop", flush the log.
    }

    private int _finished;
    private readonly TaskCompletionSource _finishedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously); // ends a wait for the first scan

    // Once: release the telemetry/FPS owners and run the cleanup (incl. "app stop" + log dispose).
    internal void Finish()
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        _finishedSignal.TrySetResult();
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
        _more?.Dispose();
        _extra?.Dispose();
        var c = Interlocked.Exchange(ref _cleanup, null);
        try { c?.Invoke(); } catch (Exception) { }
    }

    // Sessions first, then the runtime releases devices (no power-off command: S01 2.7 only on explicit force-off).
    public void Dispose()
    {
        Sessions.Dispose();
        try { Runtime.ReleaseAsync(false, CancellationToken.None).GetAwaiter().GetResult(); } catch (Exception) { }
        if (EnableBootServiceHandoff) ReleaseDisplay(ExitReleaseMode);
        Finish();
    }
}

// S08 HLP-I6: adapts the App launcher to the Core selector seam.
internal sealed class HelperLink : OpenTurzx.Core.Fps.IFpsHelperLink
{
    private readonly OpenTurzx.App.Shell.ElevatedHelperLauncher _launcher;
    private readonly Func<int?> _targetPid;
    private readonly object _gate = new();
    private long _lastTickMs = long.MinValue;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    public HelperLink(OpenTurzx.App.Shell.ElevatedHelperLauncher launcher, Func<int?>? targetPid = null)
    {
        _launcher = launcher;
        _targetPid = targetPid ?? (() => null);
        Source = new TickingSource(this);
    }
    public OpenTurzx.Core.Helper.HelperLinkState State => _launcher.State;
    public OpenTurzx.Core.Telemetry.IFpsSource? Source { get; }
    public bool RequestLaunch() =>
        _launcher.RequestElevationAsync().GetAwaiter().GetResult() == OpenTurzx.App.ViewModels.ElevationOutcome.Granted;

    // HLP7: the 1 s FPS tick is the helper heartbeat; at most one request per second.
    public void Heartbeat()
    {
        if (_launcher.Client is not { } client || _launcher.State != OpenTurzx.Core.Helper.HelperLinkState.Connected) return;
        lock (_gate)
        {
            long now = _clock.ElapsedMilliseconds;
            if (_lastTickMs != long.MinValue && now - _lastTickMs < 220) return;
            _lastTickMs = now;
        }
        int? pid = _targetPid();
        client.Tick(pid is > 0 ? pid : null);
    }

    private sealed class TickingSource : OpenTurzx.Core.Telemetry.IFpsSource
    {
        private readonly HelperLink _owner;
        public TickingSource(HelperLink owner) => _owner = owner;
        public OpenTurzx.Core.Telemetry.FpsSample Current
        {
            get
            {
                _owner.Heartbeat();
                return _owner._launcher.Client?.Current ?? default!;
            }
        }
    }
}


// S14 U7: S06 snapshot reader for the Info dashboard. Non-ok status or no engine = null (em dash).
internal sealed class EngineInfoSource : OpenTurzx.App.ViewModels.IInfoTelemetrySource
{
    private static readonly string[] Keys =
    {
        "cpu.model", "cpu.model.full", "cpu.load", "cpu.max.load", "cpu.temp", "cpu.ccd1.temp", "cpu.ccd2.temp", "cpu.clock", "cpu.power", "cpu.voltage", "cpu.fan",
        "gpu.model", "gpu.model.full", "gpu.load", "gpu.video.load", "gpu.temp", "gpu.hotspot", "gpu.mem.temp", "gpu.clock", "gpu.mem.clock", "gpu.power", "gpu.voltage", "gpu.fan", "gpu.fan.pct", "gpu.mem.used", "gpu.mem.free",
        "mb.vrm.temp", "mb.chipset.temp",
        "ram.model", "ram.modules", "ram.total", "ram.total.gb", "ram.load", "ram.free", "ram.free.gb", "ram.used", "ram.used.gb",
        "disk.health",
        "net.adapters",
        "fan.cpuopt", "fan.pump",
        "fan.case1", "fan.case2", "fan.case3", "fan.case4", "fan.case5", "fan.case6", "fan.case7", "fan.case8",
    };

    // Always part of the engine demand so the dashboard has data whichever theme is live.
    internal static readonly TelemetryBinding[] Bindings = BuildBindings();

    private System.Func<bool>? _imperial;

    // Bound by the host to the live app store so a Units change shows on the next Info tick.
    internal void BindUnits(System.Func<bool> imperial) => _imperial = imperial;

    public EngineInfoSource(TelemetryEngine? engine) => Engine = engine;

    // S14 U7 / S08 SCOPE11: current global imperial units feed Fahrenheit (read per tick).
    public EngineInfoSource(TelemetryEngine? engine, System.Func<bool> imperial) : this(engine) => _imperial = imperial;

    internal TelemetryEngine? Engine { get; }

    public IReadOnlyList<string> FixedDrives { get; } = ReadDrives();

    public bool SafeMode => false;

    public bool Fahrenheit { get { try { return _imperial?.Invoke() ?? false; } catch (System.Exception) { return false; } } }

    public object? Get(string key, string sub = "")
    {
        if (Engine is null) return null;
        var r = Engine.Get(key, sub);
        return r.Status == TelemetryStatus.Ok ? r.Value : null;
    }

    public IReadOnlyList<object?> GetHistory(string key, string sub, int n) =>
        Engine is null ? Array.Empty<object?>() : Engine.GetHistory(key, sub, n);

    private static TelemetryBinding[] BuildBindings()
    {
        var l = Keys.Select(k => new TelemetryBinding(k)).ToList();
        l.Add(new TelemetryBinding("net.up", "", 60));
        l.Add(new TelemetryBinding("net.down", "", 60));
        foreach (var nic in ReadAdapterNames())
        {
            l.Add(new TelemetryBinding("net.up", nic));
            l.Add(new TelemetryBinding("net.down", nic));
        }
        if (TempDisk() is { } td) l.Add(new TelemetryBinding("disk.temp", td.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        l.Add(new TelemetryBinding("disk.activity", "1"));
        foreach (var d in ReadDrives()) { l.Add(new TelemetryBinding("disk.volume.used", d)); l.Add(new TelemetryBinding("disk.info", d)); }
        return l.ToArray();
    }

    // shortcut: bound once at startup, a later disk-set change needs a restart.
    private static int? TempDisk()
    {
        try { return OpenTurzx.Core.Telemetry.Providers.Windows.WindowsInternalDrives.Current().TemperatureDiskNumber; }
        catch (Exception) { return null; }
    }

    public int? TemperatureDiskNumber { get; } = TempDisk();

    private static string[] ReadAdapterNames()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                    && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                .Select(n => n.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception) { return Array.Empty<string>(); }
    }

    private static string[] ReadDrives()
    {
        try
        {
            return OpenTurzx.Core.Telemetry.Providers.Windows.WindowsInternalDrives.Letters().ToArray();
        }
        catch (Exception) { return Array.Empty<string>(); }
    }
}

// Existing 1 Hz cadence on the UI dispatcher (the engine is stepped by the host, T219).
internal sealed class DispatcherUiTick : OpenTurzx.App.ViewModels.IUiTick
{
    private readonly System.Windows.Threading.DispatcherTimer _timer;

    public DispatcherUiTick()
    {
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => { Tick?.Invoke(this, EventArgs.Empty); };
        _timer.Start();
    }

    public event EventHandler? Tick;
}

// The themes view model is built before the main window that owns the editor opener; this forwards once it exists.
internal sealed class LateEditorOpener : OpenTurzx.App.ViewModels.IEditorWindowOpener
{
    public OpenTurzx.App.ViewModels.IEditorWindowOpener? Target { get; set; }
    public void OpenTheme(string themeKey) => Target?.OpenTheme(themeKey);
    public void OpenNew() => Target?.OpenNew();
    public void OpenNew(string name, int width, int height, string backgroundHex) => Target?.OpenNew(name, width, height, backgroundHex);
}

// S24: the engine is built before the settings store exists; the host binds the live model here.
internal static class ModelFilterBinding
{
    private static volatile OpenTurzx.Core.Settings.SettingsModel? _model;
    private static int _liveShortNames = -1; // -1 = unset (read from _model), 0 = false, 1 = true

    internal static void Bind(OpenTurzx.Core.Settings.SettingsModel model) { _model = model; _liveShortNames = -1; }
    internal static void SetLiveShortNames(bool on) => System.Threading.Interlocked.Exchange(ref _liveShortNames, on ? 1 : 0);

    // S21g: live shell.compatStart; false before bind.
    internal static bool CompatStart() =>
        _model?.Get("shell.compatStart") is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var on) && on;

    internal static string? Filter(string key, string? detected)
    {
        var m = _model;
        if (m is null) return detected;
        string? Str(string k) => m.Get(k) is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (key == "ram.model")
            return Str("telemetry.modelOverride.ram") is { } ro && !string.IsNullOrWhiteSpace(ro) ? ro.Trim() : detected;
        int live = System.Threading.Volatile.Read(ref _liveShortNames);
        bool shortNames = live >= 0
            ? live == 1
            : (m.Get("info.shortNames") is System.Text.Json.Nodes.JsonValue b && b.TryGetValue<bool>(out var on) && on);
        return OpenTurzx.Core.Telemetry.ModelNameResolver.Resolve(detected, Str(key == "cpu.model" ? "telemetry.modelOverride.cpu" : "telemetry.modelOverride.gpu"), shortNames);
    }
}
