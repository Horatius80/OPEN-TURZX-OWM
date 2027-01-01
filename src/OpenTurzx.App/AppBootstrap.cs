// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.App;

// S08 PM1 in-process composition root.
public sealed class BootstrapOverrides
{
    // Destination for --version output. Null means Console.Out.
    public TextWriter? Stdout { get; init; }

    // Test seams. Null means the real implementation is composed.
    public Func<LaunchArgs, ITrayHost>? TrayFactory { get; init; }
    public Func<LaunchArgs, IMainWindowHost>? WindowHostFactory { get; init; }
    public Func<LaunchArgs, IDeviceRuntime>? DeviceRuntimeFactory { get; init; }
    // S08 2.3 / audit cause 5 seam: production composer input .
    internal Func<string, ComposedDevices?>? DeviceComposer { get; init; }

    // S01 test-mode guard seam: receives the runtime Run composed. Null means no callback.
    public Action<IDeviceRuntime>? OnDeviceRuntimeCreated { get; init; }

    // Appended to the mutex and pipe names (test-only). Null or empty means production names.
    public string? InstanceSuffix { get; init; }

    // Raised after the exit sequence finished (any thread); the WPF app shuts down here.
    public Action? ExitCompleted { get; init; }

    // S08 AS1 startup reconcile seam. Null means the real schtasks adapter is composed; tests always set it.
    public ITaskSchedulerService? AutostartScheduler { get; init; }

    // Exe path written into the autostart task. Null means the running process image.
    public string? AutostartExePath { get; init; }

    // T14d1 seam: relaunch launcher. Null means SelfLauncher in production and no launcher in test mode (non-empty suffix).
    public IProcessLauncher? ProcessLauncher { get; init; }

    // T341 sensor-ready gate seam: given the composed runtime, returns an async predicate "sensors ready".
    // Null -> gate is considered ready immediately (test/Null mode parity).
    public Func<IDeviceRuntime, Func<Task<bool>>?>? SensorReadyGateFactory { get; init; }

    // Splash window seam, called on the splash thread. Null means SplashWindow in production and no splash in test mode
    // (non-empty suffix).
    internal Func<StartupProgress, Func<string, string>, System.Windows.Window>? SplashFactory { get; init; }

    // Renewal of the standby service after an update. Null means the real renewal in production and none in test mode
    // (non-empty suffix).
    internal Action? RenewService { get; init; }
}

public static class AppBootstrap
{
    // True after a Run that became the owning instance and keeps running (false for --version and second instances).
    public static bool OwnerRunning { get; private set; }

    public const string SuffixEnvVar = "OPENTURZX_INSTANCE_SUFFIX";

    // Returns the process exit code. Owner run returns 0 after startup; second instance returns 0 after SHOW.
    // Set by Run; the smoke run opens the window through the same path as the tray.
    internal static Action? ShowMainWindow { get; private set; }
    // Set by Run; the restart seam and tests reach the composed lifecycle through it.
    internal static AppLifecycle? Lifecycle { get; private set; }

    // T341 sensor-ready gate callback: invoked once with the gate result (false on timeout or failure).
    internal static Action<bool>? SensorReadyChanged { get; private set; }

    // T341 gate timeout: mirrors AppLifecycleOptions.BootNotifyTimeout (10 s).
    private static readonly TimeSpan SensorReadyTimeout = TimeSpan.FromSeconds(10);

    /// <summary>T947: session-end bounded exit seam. Swallows all exceptions and timeouts.</summary>
    internal static void SessionEndExit(AppLifecycle? lifecycle, TimeSpan waitLimit)
    {
        if (lifecycle is null) return;
        Task? exitTask = null;
        try
        {
            exitTask = lifecycle.ExitAndTurnOffAsync();
            var done = Task.WhenAny(exitTask, Task.Delay(waitLimit)).GetAwaiter().GetResult();
            if (done != exitTask)
            {
                _ = exitTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
        }
        catch (Exception) { /* never rethrow on session end */ }
    }

    public static int Run(string[] args, BootstrapOverrides o)
    {
        var la = LaunchArgs.Parse(args);
        if (la.Version)
        {
            var text = typeof(AppBootstrap).Assembly.GetName().Version!.ToString();
            (o.Stdout ?? Console.Out).WriteLine("OpenTURZX " + text);
            return 0;
        }

        // S34 item 6: elevated verb launched by PermanentHelperUacRemoval; removes the task/folder, then exits.
        if (la.RemovePermanent)
        {
            OwnerRunning = false;
            return OpenTurzx.App.Shell.InstallerCommand.RunRemovePermanentElevated();
        }

        // INS1: installer commands run before single-instance and any UI.
        if (la.Install || la.Uninstall)
        {
            OwnerRunning = false;
            return OpenTurzx.App.Shell.InstallerCommand.Run(la, Environment.GetEnvironmentVariable);
        }

        var suffix = string.IsNullOrEmpty(o.InstanceSuffix) ? Environment.GetEnvironmentVariable(SuffixEnvVar) ?? "" : o.InstanceSuffix;

        // The update runs while no app is open, so it must not become the owner or show a window.
        if (la.ApplyUpdate)
        {
            OwnerRunning = false;
            return ApplyUpdateCommand.Start(la, suffix);
        }

        var gate = new InstanceGateAdapter(new SingleInstance(
            SingleInstance.DefaultMutexName + suffix,
            SingleInstance.BuildPipeName() + suffix));
        var settings = new SettingsBootstrap();
        AppLifecycle? lifecycle = null;

        // S01 0: test mode (non-empty suffix) never touches real devices; production composes the real runtime.
        var prodRuntime = new Lazy<ComposedDevices?>(() => o.DeviceRuntimeFactory is not null ? null
            : o.DeviceComposer is { } composer ? composer(settings.ResolvedDir!)
            : string.IsNullOrEmpty(suffix) ? BindEarlySettings(DeviceRuntimeComposer.Create(settings.ResolvedDir!), settings.Store) : null);
        var window = new Lazy<IMainWindowHost>(() =>
        {
            var created = o.WindowHostFactory?.Invoke(la)
                ?? MainWindowHost.Compose(settings.ResolvedDir!, settings.Language(), la.NoActivate, CreateAutostart(la, o, suffix),
                    prodRuntime.Value, string.IsNullOrEmpty(suffix), openEditor: la.Editor, restarter: new LifecycleRestarter(() => lifecycle!));
            if (created is MainWindowHost main) main.StartupBanner = StartupBanner(la);
            return created;
        });
        ShowMainWindow = () => window.Value.Show(); // same call as the tray Show / SHOW command

        var tray = new Lazy<ITrayHost>(() => o.TrayFactory?.Invoke(la) ?? CreateTray(settings, () => window.Value, () => lifecycle!));
        var device = new Lazy<IDeviceRuntime>(() =>
        {
            IDeviceRuntime rt = o.DeviceRuntimeFactory?.Invoke(la) ?? (IDeviceRuntime?)prodRuntime.Value ?? new NullDeviceRuntime();
            o.OnDeviceRuntimeCreated?.Invoke(rt);
            return rt;
        });

        var splashFactory = o.SplashFactory
            ?? (string.IsNullOrEmpty(suffix) ? (progress, loc) => new OpenTurzx.App.Views.SplashWindow(progress, loc,
                int.TryParse(settings.Store?.Model.Get("ui.fontWeight")?.ToString(), out var step) ? step : 0,
                // Resolved tag, not the setting: "auto" on a CJK system must keep the default step.
                new LocalizationService(ShellPaths.LocalizationFor(settings.ResolvedDir!, settings.Language())).ResolvedTag) : null);
        // Time limit: the sensor gate plus an equally bounded wait for the first scan.
        var splash = splashFactory is null ? null : new SplashController(splashFactory,
            () => new LocalizationService(ShellPaths.LocalizationFor(settings.ResolvedDir!, settings.Language())).Get,
            SensorReadyTimeout + SensorReadyTimeout);
        bool MsgOnBoot() => settings.Store?.Model.Get("shell.msgOnBoot")?.ToString() == "true";

        var launcher = o.ProcessLauncher ?? (string.IsNullOrEmpty(suffix) ? new SelfLauncher() : null);
        OpenTurzx.Core.Logging.RollingLog? log = null;
        if (launcher is not null)
        {
            try
            {
                log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions
                {
                    Directory = Path.Combine(la.SettingsDir ?? ShellPaths.DefaultSettingsDir(), "logs"),
                    MinLevel = OpenTurzx.App.Shell.DeviceRuntimeComposer.ParseLogLevel(Environment.GetEnvironmentVariable("OPENTURZX_LOG_LEVEL")),
                });
            }
            catch (Exception e) { System.Diagnostics.Trace.TraceError("Restart log unavailable: " + e.Message); }
        }
        // T1267: Trace warnings and errors go to the same log until the exit sequence has run.
        var traceForward = log is null ? null : OpenTurzx.Core.Logging.RollingLogTraceListener.Attach(log);

        lifecycle = new AppLifecycle(
            gate,
            new SplashSettings(settings, () =>
            {
                if (settings.Store is { } st) ModelFilterBinding.Bind(st.Model);
                // An autostart run stays silent unless the user asked for the boot message.
                if (la.Autostart && !MsgOnBoot()) return;
                splash?.Show();
                splash?.Complete(StartupStep.Settings);
            }),
            new LazyTray(tray),
            new LazyDevice(device, () => splash?.Complete(StartupStep.Devices)),
            new LazyWindow(window),
            new NullHelperHost(() => { splash?.Close(); traceForward?.Dispose(); o.ExitCompleted?.Invoke(); }),
            new AppLifecycleOptions { MsgOnBoot = MsgOnBoot },
            launcher: launcher,
            log: log);
        Lifecycle = lifecycle;
        try
        {
            int code = lifecycle.Start(args);
            OwnerRunning = code == 0 && settings.Store is not null;
            if (!OwnerRunning) traceForward?.Dispose();
            if (OwnerRunning && splash is not null)
            {
                // Never waited on: the splash time limit covers a scan that does not finish.
                if (prodRuntime.Value is { } scanning)
                    _ = scanning.FirstScan.ContinueWith(_ => splash.Complete(StartupStep.Displays), TaskScheduler.Default);
                else splash.Complete(StartupStep.Displays);
            }
            if (OwnerRunning && la.Restart)
            {
                window.Value.Show();
                window.Value.ShowSettings();
            }
            // After an update, successful or not, the window opens so the user can see the program came back.
            if (OwnerRunning && (la.UpdatedVersion != null || la.UpdateFailed)) ShowMainWindow!();
            if (OwnerRunning) ReconcileAutostart(settings.Store!, la, o, suffix);
            splash?.Complete(StartupStep.Autostart);
            Task? sensorGate = null;
            if (OwnerRunning && o.SensorReadyGateFactory?.Invoke(device.Value) is { } sensorsReady)
                sensorGate = SignalSensorReadyAsync(sensorsReady, log);
            // T658: production gate. The host keeps the flag because its window is created lazily.
            if (OwnerRunning && o.SensorReadyGateFactory is null && prodRuntime.Value is { } composed && window.Value is MainWindowHost host)
            {
                host.SetSensorLoading(true);
                var gated = SignalSensorReadyAsync(() => composed.WaitSensorReadyAsync(SensorReadyTimeout), log);
                _ = gated.ContinueWith(_ => host.SetSensorLoading(false), TaskScheduler.Default);
                sensorGate = gated;
            }
            if (sensorGate is null) splash?.Complete(StartupStep.Sensors);
            else _ = sensorGate.ContinueWith(_ => splash?.Complete(StartupStep.Sensors), TaskScheduler.Default);
            // Reported last: the program that applied the update rolls it back unless the start succeeded.
            if (OwnerRunning && la.UpdatedVersion != null)
            {
                ReportUpdateSuccess(suffix);
                StartServiceRenewal(o, suffix);
            }
            return code;
        }
        catch
        {
            splash?.Close();
            traceForward?.Dispose();
            throw;
        }
    }

    // The row the window shows once after an update attempt; a failure outranks a version number.
    internal static BannerItem? StartupBanner(LaunchArgs la) =>
        la.UpdateFailed ? new BannerItem("UpdateFailed", "banner.update.failed.msg", null)
        : !string.IsNullOrWhiteSpace(la.UpdatedVersion) ? new BannerItem("Updated", "banner.updated.msg", la.UpdatedVersion)
        : null;

    // Create-or-open: a newly created event means nothing is waiting, so it is not signalled and goes away on dispose.
    private static void ReportUpdateSuccess(string suffix)
    {
        try
        {
            using var success = new EventWaitHandle(false, EventResetMode.ManualReset,
                ApplyUpdateCommand.SuccessEventName(suffix), out var createdNew);
            if (!createdNew) success.Set();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            System.Diagnostics.Trace.TraceWarning("Update success could not be reported: " + e.Message);
        }
    }

    // Never waited on: the renewal may show a Windows permission prompt, and its failure must not affect the running app.
    private static void StartServiceRenewal(BootstrapOverrides o, string suffix)
    {
        var renew = o.RenewService;
        if (renew is null)
        {
            if (!string.IsNullOrEmpty(suffix)) return;
            renew = () => BootServiceClient.RenewAfterUpdate(Environment.ProcessPath ?? "");
        }
        _ = Task.Run(() =>
        {
            try { renew(); }
            catch (Exception e)
            {
                System.Diagnostics.Trace.TraceWarning("Standby service could not be renewed: " + e.Message);
            }
        });
    }

    // T341: bounded, off the caller's thread. Timeout or a failing predicate reports not-ready.
    private static async Task SignalSensorReadyAsync(Func<Task<bool>> sensorsReady, OpenTurzx.Core.Logging.RollingLog? log)
    {
        var ready = false;
        try
        {
            ready = await Task.Run(sensorsReady).WaitAsync(SensorReadyTimeout).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            var message = "Sensor-ready gate failed: " + e.Message;
            if (log is null) System.Diagnostics.Trace.TraceError(message);
            else log.Write(OpenTurzx.Core.Logging.LogLevel.Error, "shell", message);
        }
        finally
        {
            SensorReadyChanged?.Invoke(ready);
        }
    }

    private static OpenTurzx.App.ViewModels.IAutostartController CreateAutostart(LaunchArgs la, BootstrapOverrides o, string suffix)
    {
        if (o.AutostartScheduler is null && !string.IsNullOrEmpty(suffix)) return new NoopAutostartController();
        return new AutostartController(o.AutostartScheduler ?? new SchtasksScheduler(new ProcessRunner()), o.AutostartExePath ?? Environment.ProcessPath ?? "", la.Port);
    }

    // S08 AS1: never fatal. Test mode (non-empty suffix) without an injected scheduler must not touch the real Task Scheduler.
    private static void ReconcileAutostart(OpenTurzx.Core.Settings.SettingsStore store, LaunchArgs la, BootstrapOverrides o, string suffix)
    {
        if (o.AutostartScheduler is null && !string.IsNullOrEmpty(suffix)) return;
        try
        {
            // T943 / A-095 (U1): autostart is on by default at the first run, like the original.
            // FirstRun = settings.json did not exist at Load; existing stores are never changed.
            if (store.FirstRun)
            {
                store.Model.Set("shell.autostart", System.Text.Json.Nodes.JsonValue.Create(true));
                store.Save();
            }
            var scheduler = o.AutostartScheduler ?? new SchtasksScheduler(new ProcessRunner());
            var enabled = store.Model.Get("shell.autostart") is System.Text.Json.Nodes.JsonValue b && b.TryGetValue<bool>(out var v) && v;
            int delay = store.Model.Get("shell.autostartDelaySec") is System.Text.Json.Nodes.JsonValue d && d.TryGetValue<int>(out var n) ? n : 0;
            var exe = o.AutostartExePath ?? Environment.ProcessPath ?? "";
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            AutostartReconciler.Reconcile(enabled, new AutostartOptions(exe, delay, la.Port, user), scheduler);
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.TraceError("Autostart reconcile failed: " + e.Message);
        }
    }

    private static ComposedDevices BindEarlySettings(ComposedDevices cd, OpenTurzx.Core.Settings.SettingsStore? store)
    {
        if (store is not null)
        {
            ModelFilterBinding.Bind(store.Model);
        }
        return cd;
    }

    // T360 (A-005): tray tooltip brand text; the lang label "{product} {version}" must never leak into the visible tooltip.
    public const string TrayTooltipText = "Open TURZX";

    // T360: "Open TURZX" + version (single space); null/empty version -> brand only, no trailing space.
    // The label is a legacy input only; the visible tooltip always uses the fixed brand (A-005).
    internal static string BuildTrayTooltip(string label, string version)
    {
        _ = label;
        return string.IsNullOrEmpty(version) ? TrayTooltipText : TrayTooltipText + " " + version;
    }

    private static ITrayHost CreateTray(SettingsBootstrap settings, Func<IMainWindowHost> window, Func<AppLifecycle> lifecycle)
    {
        var loc = new LocalizationService(ShellPaths.LocalizationFor(settings.ResolvedDir!, settings.Language()));
        TrayHost? host = null;
        var sink = new HostBalloonSink(() => host);
        var vm = new TrayMenuViewModel(
            loc.Get,
            typeof(AppBootstrap).Assembly.GetName().Version!.ToString(),
            new TrayCommands(window, lifecycle),
            sink);
        // T360: post-process the VM tooltip to the fixed brand text (VM/Adapters stay untouched).
        var tooltipVm = typeof(TrayMenuViewModel);
        var tooltipField = tooltipVm.GetField("_tooltip", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        tooltipField?.SetValue(vm, BuildTrayTooltip(TrayTooltipText, typeof(AppBootstrap).Assembly.GetName().Version!.ToString()));
        return host = new TrayHost(vm);
    }

    // The VM is built before the host; the sink resolves the host lazily.
    private sealed class HostBalloonSink : OpenTurzx.App.ViewModels.IBalloonSink
    {
        private readonly Func<TrayHost?> _host;
        public HostBalloonSink(Func<TrayHost?> host) => _host = host;
        public void Show(string kind, string text) => _host()?.Show(kind, text);
    }

    private sealed class TrayCommands : ITrayCommands
    {
        private readonly Func<IMainWindowHost> _window;
        private readonly Func<AppLifecycle> _lifecycle;
        public TrayCommands(Func<IMainWindowHost> window, Func<AppLifecycle> lifecycle) { _window = window; _lifecycle = lifecycle; }
        public void Show() => _window().Show();
        public void TurnOnScreen() { }
        private Task<int>? _exit;
        private readonly object _exitLock = new();

        // One shared in-flight exit: a second tray click while the dialog is open must not release twice.
        private void ExitOnce(bool forceOff)
        {
            lock (_exitLock)
            {
                _exit ??= Task.Run(async () =>
                {
                    var confirmed = true;
                    try { confirmed = await _window().ConfirmExitAsync().ConfigureAwait(false); }
                    catch (Exception) { /* a failing dialog must never block exit */ }
                    if (!confirmed)
                    {
                        lock (_exitLock) { _exit = null; }
                        return 0;
                    }
                    return await (forceOff ? _lifecycle().ExitAndTurnOffAsync() : _lifecycle().ExitAsync()).ConfigureAwait(false);
                });
            }
        }

        public void Exit() => ExitOnce(false);
        public void ExitAndTurnOff() => ExitOnce(true);

        // T947: session-end exit without the confirm dialog; shares _exit/_exitLock.
        internal void ExitWithoutConfirm(bool forceOff)
        {
            lock (_exitLock)
            {
                _exit ??= Task.Run(async () =>
                {
                    return await (forceOff ? _lifecycle().ExitAndTurnOffAsync() : _lifecycle().ExitAsync()).ConfigureAwait(false);
                });
            }
        }
    }

    private sealed class SelfLauncher : IProcessLauncher
    {
        // Inherits the environment, including OPENTURZX_INSTANCE_SUFFIX.
        public void StartSelf(string args) => System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { Arguments = args, UseShellExecute = false });
    }

    private sealed class LifecycleRestarter : IAppRestarter
    {
        private readonly Func<AppLifecycle> _lifecycle;
        public LifecycleRestarter(Func<AppLifecycle> lifecycle) => _lifecycle = lifecycle;
        public async Task RestartAsync()
        {
            if (!await _lifecycle().RestartAsync()) throw new InvalidOperationException("restart");
        }
    }

    // Reports a successful load: the first moment the language is known.
    private sealed class SplashSettings : ISettingsBootstrap
    {
        private readonly ISettingsBootstrap _inner;
        private readonly Action _loaded;
        public SplashSettings(ISettingsBootstrap inner, Action loaded) { _inner = inner; _loaded = loaded; }
        public bool Load(string? settingsDir)
        {
            if (!_inner.Load(settingsDir)) return false;
            _loaded();
            return true;
        }
    }

    private sealed class LazyTray : ITrayHost
    {
        private readonly Lazy<ITrayHost> _l;
        public LazyTray(Lazy<ITrayHost> l) => _l = l;
        public void Start() => _l.Value.Start();
        public void Remove() { if (_l.IsValueCreated) _l.Value.Remove(); }
        public void NotifyBoot(bool displayConnected) => _l.Value.NotifyBoot(displayConnected);
    }

    private sealed class LazyWindow : IMainWindowHost
    {
        private readonly Lazy<IMainWindowHost> _l;
        public LazyWindow(Lazy<IMainWindowHost> l) => _l = l;
        public void Show() => _l.Value.Show();
        public void Hide() => _l.Value.Hide();
        public void OpenEditor() => _l.Value.OpenEditor();
        public void ShowSettings() => _l.Value.ShowSettings();
        public Task<bool> ConfirmExitAsync() => _l.Value.ConfirmExitAsync();
    }

    private sealed class LazyDevice : IDeviceRuntime
    {
        private readonly Lazy<IDeviceRuntime> _l;
        private readonly Action _composed;
        public LazyDevice(Lazy<IDeviceRuntime> l, Action composed) { _l = l; _composed = composed; }
        public void StartDiscovery()
        {
            var runtime = _l.Value;
            _composed();
            runtime.StartDiscovery();
        }
        public void StopPipeline() => _l.Value.StopPipeline();
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => _l.Value.ReleaseAsync(forceOff, ct);
        public Task<bool> WaitFirstConnectionAsync(TimeSpan timeout) => _l.Value.WaitFirstConnectionAsync(timeout);
    }
}
