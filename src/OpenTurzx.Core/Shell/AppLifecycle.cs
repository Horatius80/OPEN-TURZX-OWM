// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Logging;

namespace OpenTurzx.Core.Shell;

// S08 sec 2.1 / 2.3 / 2.4 / 2.5 application lifecycle (RED stubs; GREEN implements).

// Wraps SingleInstance (sec 2.1): mutex acquire, pipe client send, pipe server, mutex release.
public interface IInstanceGate
{
    bool TryAcquire();
    // Blocks up to `wait`; call pre-dispatcher only. Default falls back to a single TryAcquire().
    bool TryAcquire(TimeSpan wait) => TryAcquire();
    SendResult Send(string command);
    void RunServer(Func<string, string> handler);
    void Release();
}

// sec 2.3 / sec 4.1: loads settings; false when the settings folder cannot be created.
public interface ISettingsBootstrap
{
    bool Load(string? settingsDir);
}

// sec 2.5 tray icon.
public interface ITrayHost
{
    void Start();
    void Remove();
    void NotifyBoot(bool displayConnected) { } // T12b: autostart + shell.msgOnBoot; hosts without a balloon ignore it
}

// S01 / S02 device runtime.
public interface IDeviceRuntime
{
    void StartDiscovery();
    void StopPipeline();
    Task ReleaseAsync(bool forceOff, CancellationToken ct);
    Task<bool> WaitFirstConnectionAsync(TimeSpan timeout) => Task.FromResult(false); // true once a display session exists
    Task<bool> WaitSensorReadyAsync(TimeSpan timeout) => Task.FromResult(false); // true once the first sensor sample arrived
}

// sec 2.4 main window.
public interface IMainWindowHost
{
    void Show();
    void Hide();
    void OpenEditor() { } // second launch with --editor; default no-op for hosts without an editor
    void ShowSettings() { } // after --restart; default no-op for hosts without a settings page
    Task<bool> ConfirmExitAsync() => Task.FromResult(true); // tray Exit only; false aborts exit
    bool ApplyTheme(string path) => false;
    void NotifyThemeSaved(string path) { }
}

// sec 2.2 elevated helper process.
public interface IHelperHost
{
    void Stop();
}

// sec 2.5 timeouts: device release abandoned after 3 s, whole exit within 5 s.
public sealed record AppLifecycleOptions
{
    public static TimeSpan DefaultDeviceReleaseTimeout => TimeSpan.FromSeconds(3);
    public static TimeSpan DefaultExitTimeout => TimeSpan.FromSeconds(5);

    public TimeSpan DeviceReleaseTimeout { get; init; } = DefaultDeviceReleaseTimeout;
    public TimeSpan ExitTimeout { get; init; } = DefaultExitTimeout;
    public Func<bool>? MsgOnBoot { get; init; }
    public TimeSpan BootNotifyTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan SensorReadyTimeout { get; init; } = TimeSpan.FromSeconds(10); // A-003: longest discovery delay
}

// T14c: starts a new copy of this process (the relaunch child).
public interface IProcessLauncher
{
    void StartSelf(string args);
}

public sealed class AppLifecycle
{
    private readonly IInstanceGate _gate;
    private readonly ISettingsBootstrap _settings;
    private readonly ITrayHost _tray;
    private readonly IDeviceRuntime _device;
    private readonly IMainWindowHost _window;
    private readonly IHelperHost _helper;
    private readonly AppLifecycleOptions _options;
    private readonly IProcessLauncher? _launcher;
    private readonly RollingLog? _log;
    private readonly object _sensorWaitLock = new();
    private CancellationTokenSource? _sensorWaitCts;

    public AppLifecycle(
        IInstanceGate gate,
        ISettingsBootstrap settings,
        ITrayHost tray,
        IDeviceRuntime device,
        IMainWindowHost window,
        IHelperHost helper,
        AppLifecycleOptions? options = null,
        IProcessLauncher? launcher = null,
        RollingLog? log = null)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _tray = tray ?? throw new ArgumentNullException(nameof(tray));
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _helper = helper ?? throw new ArgumentNullException(nameof(helper));
        _options = options ?? new AppLifecycleOptions();
        _launcher = launcher;
        _log = log;
    }

    public AppLifecycleOptions Options => _options;

    // Returns process exit code. Owner: 0 after startup. Second instance: 0 on SHOW reply, 3 on pipe timeout.
    // Settings folder failure: non-zero, no tray/window.
    public int Start(string[] args)
    {
        var la = LaunchArgs.Parse(args);
        // A restart or a start after an update may overlap the process that still holds the instance.
        bool wait = la.Restart || la.UpdatedVersion != null || la.UpdateFailed;
        if (!(wait ? _gate.TryAcquire(TimeSpan.FromSeconds(10)) : _gate.TryAcquire()))
        {
            var r = _gate.Send(la.Editor ? "EDITOR" : "SHOW");
            return r.ExitCode;
        }
        if (!_settings.Load(la.SettingsDir))
        {
            _gate.Release();
            return 2;
        }
        _tray.Start();
        StartDiscoveryAfterSensors();
        if (la.Autostart && _options.MsgOnBoot?.Invoke() == true)
        {
            _ = Task.Run(async () =>
            {
                try { _tray.NotifyBoot(await _device.WaitFirstConnectionAsync(_options.BootNotifyTimeout).ConfigureAwait(false)); }
                catch (Exception ex) { _log?.Write(LogLevel.Error, "AppLifecycle", "boot notify failed: " + ex.Message); }
            });
        }
        _gate.RunServer(cmd =>
        {
            if (cmd == "EXIT")
            {
                _ = Task.Run(() => ExitAsync());
                return "OK";
            }
            return HandleCommandAsync(cmd).GetAwaiter().GetResult();
        });
        return 0;
    }

    // A-003: discovery waits (bounded) for the first sensor sample and never starts once exit has begun.
    private void StartDiscoveryAfterSensors()
    {
        var ready = _device.WaitSensorReadyAsync(_options.SensorReadyTimeout);
        if (ready.IsCompleted)
        {
            if (ready.Exception is { } failed)
                _log?.Write(LogLevel.Error, "AppLifecycle", "sensor wait failed: " + failed.GetBaseException().Message);
            _device.StartDiscovery();
            return;
        }
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        lock (_sensorWaitLock) _sensorWaitCts = cts;
        _ = Task.Run(async () =>
        {
            try { await ready.WaitAsync(_options.SensorReadyTimeout, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (TimeoutException) { _log?.Write(LogLevel.Warn, "AppLifecycle", "sensors not ready in time, starting discovery"); }
            catch (Exception ex) { _log?.Write(LogLevel.Error, "AppLifecycle", "sensor wait failed: " + ex.Message); }
            try
            {
                lock (_sensorWaitLock)
                {
                    if (!token.IsCancellationRequested) _device.StartDiscovery();
                }
            }
            catch (Exception ex) { _log?.Write(LogLevel.Error, "AppLifecycle", "start discovery failed: " + ex.Message); }
        });
    }

    // Pipe command handler on owner: SHOW -> window Show; EXIT -> Exit sequence; PING -> OK; else ERR.
    public async Task<string> HandleCommandAsync(string command)
    {
        if (string.IsNullOrEmpty(command)) return "ERR";
        switch (command)
        {
            case "SHOW": _window.Show(); return "OK";
            case "EDITOR": _window.Show(); _window.OpenEditor(); return "OK";
            case "EXIT": await ExitAsync().ConfigureAwait(false); return "OK";
            case "PING": return "OK";
            default:
                if (command.StartsWith("APPLY:", StringComparison.Ordinal))
                {
                    var path = command.Substring("APPLY:".Length);
                    return !string.IsNullOrWhiteSpace(path) && _window.ApplyTheme(path) ? "OK" : "ERR";
                }
                if (command.StartsWith("SAVED:", StringComparison.Ordinal))
                {
                    var path = command.Substring("SAVED:".Length);
                    if (string.IsNullOrWhiteSpace(path)) return "ERR";
                    _window.NotifyThemeSaved(path);
                    return "OK";
                }
                return "ERR";
        }
    }

    // sec 2.5 Exit: stop pipeline -> release devices (forceOff:false) -> tray removed -> helper stopped -> mutex released.
    public Task<int> ExitAsync() => RunExitAsync(false);

    // sec 2.5 Exit and turn off screen: same sequence with forceOff:true.
    public Task<int> ExitAndTurnOffAsync() => RunExitAsync(true);

    // T14c: exit sequence, then start the child strictly after the gate is released.
    // Returns true when the child was started; false (and logged) when it could not be.
    public async Task<bool> RestartAsync()
    {
        await RunExitAsync(false).ConfigureAwait(false);
        if (_launcher == null)
        {
            _log?.Write(LogLevel.Error, "AppLifecycle", "restart: no launcher configured, child not started");
            return false;
        }
        try { _launcher.StartSelf("--restart"); return true; }
        catch (Exception ex)
        {
            _log?.Write(LogLevel.Error, "AppLifecycle", "restart: child start failed: " + ex.Message);
            return false;
        }
    }

    private async Task<int> RunExitAsync(bool forceOff)
    {
        lock (_sensorWaitLock) _sensorWaitCts?.Cancel();
        _device.StopPipeline();
        using var cts = new CancellationTokenSource(_options.DeviceReleaseTimeout);
        var release = _device.ReleaseAsync(forceOff, cts.Token);
        var done = await Task.WhenAny(release, Task.Delay(_options.DeviceReleaseTimeout)).ConfigureAwait(false);
        if (done == release)
        {
            try { await release.ConfigureAwait(false); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("device release failed: " + ex.GetType().Name); }
        }
        else
        {
            _ = release.ContinueWith(
                t => System.Diagnostics.Trace.TraceWarning("device release failed: " + t.Exception!.InnerExceptions[0].GetType().Name),
                TaskContinuationOptions.OnlyOnFaulted);
        }
        _tray.Remove();
        _helper.Stop();
        _gate.Release();
        return 0;
    }
}
