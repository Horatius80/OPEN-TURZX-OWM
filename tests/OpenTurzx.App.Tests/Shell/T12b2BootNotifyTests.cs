// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T12b2 RED: ComposedDevices.WaitFirstConnectionAsync, TrayHost.NotifyBoot / IBalloonSink, and the real bootstrap MsgOnBoot lambda.
// Fakes only; no real NotifyIcon/balloon, no hardware. New members are reached through IDeviceRuntime/ITrayHost/reflection (no compile-RED).
[Collection("AppBootstrapStatics")]
public sealed class T12b2BootNotifyTests : IDisposable
{
    private static readonly DeviceCandidate Candidate = new(TransportChoice.Serial, 0x0525, 0xA4A7, "A&1A2ADB59&0&2", "COM7");
    private readonly List<string> _suffixes = new();
    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        foreach (var s in _suffixes)
        {
            using var c = new SingleInstance(SingleInstance.DefaultMutexName + s, SingleInstance.BuildPipeName() + s);
            c.Send("EXIT");
        }
        foreach (var d in _dirs)
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- ComposedDevices.WaitFirstConnectionAsync ----

    private sealed class FakeLink : IDeviceLink
    {
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();
        public IDisposable Every(TimeSpan period, Action tick) { _ticks.Add(tick); return new Stop(); }
        public void RunTicks(int n) { for (int i = 0; i < n; i++) foreach (var t in _ticks.ToArray()) t(); }
        private sealed class Stop : IDisposable { public void Dispose() { } }
    }

    private sealed class FakeClock : ITimeSource { public long MonotonicMs => 0; }

    private sealed class Rig : IDisposable
    {
        public volatile bool DeviceAttached;
        public ManualScheduler Scheduler { get; } = new();
        public ComposedDevices Devices { get; }
        public Rig(bool attached)
        {
            DeviceAttached = attached;
            var rt = new DeviceRuntime(
                () => DeviceAttached ? new[] { Candidate } : Array.Empty<DeviceCandidate>(),
                _ => new FakeLink(),
                Scheduler);
            var mgr = new DeviceSessionManager(
                rt,
                _ => new DeviceSessionConfig(null, 0, new FrameDeviceSettings()),
                (_, _) => throw new InvalidOperationException("no theme expected"),
                new ManualScheduler(), new FakeClock());
            Devices = new ComposedDevices(rt, mgr);
        }
        public void Dispose() => Devices.Dispose();
    }

    [Fact]
    public async Task WaitFirstConnection_ReturnsTrueImmediately_WhenSessionAlreadyActive()
    {
        using var rig = new Rig(attached: true);
        rig.Devices.StartDiscovery();
        Assert.Equal(1, rig.Devices.Sessions.ActiveSessionCount);

        var task = ((IDeviceRuntime)rig.Devices).WaitFirstConnectionAsync(TimeSpan.FromSeconds(30));
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));

        Assert.Same(task, winner);
        Assert.True(await task);
    }

    [Fact]
    public async Task WaitFirstConnection_ReturnsTrue_WhenDevicesChangedThenSessionAppears()
    {
        using var rig = new Rig(attached: false);
        rig.Devices.StartDiscovery();
        Assert.Equal(0, rig.Devices.Sessions.ActiveSessionCount);

        var task = ((IDeviceRuntime)rig.Devices).WaitFirstConnectionAsync(TimeSpan.FromSeconds(30));
        Assert.False(task.IsCompleted);
        rig.DeviceAttached = true;
        await Task.Run(() => rig.Scheduler.RunTicks(1)); // DevicesChanged raised from a worker thread
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));

        Assert.Same(task, winner);
        Assert.True(await task);
    }

    [Fact]
    public async Task WaitFirstConnection_ReturnsFalse_OnTimeout_WhenNoDevice()
    {
        using var rig = new Rig(attached: false);
        rig.Devices.StartDiscovery();

        bool connected = await ((IDeviceRuntime)rig.Devices).WaitFirstConnectionAsync(TimeSpan.FromMilliseconds(200));

        Assert.False(connected); // legitimately green before T12b2 (interface default is false); guards the timeout contract
    }

    // ---- TrayHost ----

    private sealed class NoCmds : ITrayCommands
    {
        public void Show() { }
        public void TurnOnScreen() { }
        public void Exit() { }
        public void ExitAndTurnOff() { }
    }

    private sealed class NullSink : IBalloonSink { public void Show(string kind, string text) { } }

    private static TrayMenuViewModel NewVm() => new(k => k, "1.0.0", new NoCmds(), new NullSink());

    [Fact]
    public void TrayHost_DeclaresNotifyBoot_AndIsABalloonSink()
    {
        Assert.True(typeof(TrayHost).GetMethod("NotifyBoot", new[] { typeof(bool) }) is not null,
            "seam missing: TrayHost.NotifyBoot(bool) (own implementation, not the ITrayHost default)");
        Assert.True(typeof(IBalloonSink).IsAssignableFrom(typeof(TrayHost)), "seam missing: TrayHost : IBalloonSink");
    }

    [Fact]
    public void TrayHost_NotifyBootAndShow_WithNullIcon_DoNotThrow_AndAreBoundToTrayHost()
    {
        var host = new TrayHost(NewVm()); // Start() never called: icon is null
        var notify = typeof(TrayHost).GetMethod("NotifyBoot", new[] { typeof(bool) });
        Assert.True(notify is not null, "seam missing: TrayHost.NotifyBoot(bool)");

        Assert.Null(Record.Exception(() => notify!.Invoke(host, new object[] { true })));
        Assert.Null(Record.Exception(() => ((ITrayHost)host).NotifyBoot(false)));
        Assert.True((object)host is IBalloonSink, "seam missing: TrayHost : IBalloonSink");
        Assert.Null(Record.Exception(() => ((IBalloonSink)(object)host).Show("boot", "x")));
    }

    // ---- real bootstrap MsgOnBoot lambda (gap from T12b1 gate) ----

    private sealed class RecTray : ITrayHost
    {
        public List<bool> Boots { get; } = new();
        public void Start() { }
        public void Remove() { }
        public void NotifyBoot(bool displayConnected) { lock (Boots) Boots.Add(displayConnected); }
        public int Count { get { lock (Boots) return Boots.Count; } }
    }

    private sealed class ConnectedDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> WaitFirstConnectionAsync(TimeSpan timeout) => Task.FromResult(true);
    }

    private sealed class NoWindow : IMainWindowHost
    {
        public void Show() { }
        public void ShowSettings() { }
        public void Hide() { }
        public Task<bool> ConfirmExitAsync() => Task.FromResult(true);
    }

    private RecTray RunAutostart(object? settingsShell)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t12b2-" + Guid.NewGuid().ToString("N"));
        _dirs.Add(dir);
        Directory.CreateDirectory(dir);
        var json = settingsShell is null
            ? JsonSerializer.Serialize(new { schemaVersion = 1 })
            : JsonSerializer.Serialize(new { schemaVersion = 1, shell = settingsShell });
        File.WriteAllText(Path.Combine(dir, "settings.json"), json);
        var suffix = "." + Guid.NewGuid().ToString("N");
        _suffixes.Add(suffix);
        var tray = new RecTray();
        var o = new BootstrapOverrides
        {
            InstanceSuffix = suffix,
            TrayFactory = _ => tray,
            WindowHostFactory = _ => new NoWindow(),
            DeviceRuntimeFactory = _ => new ConnectedDevice(),
            AutostartScheduler = new NoSched(),
        };
        Assert.Equal(0, AppBootstrap.Run(new[] { "--autostart", "--settings-dir", dir, "--no-activate" }, o));
        return tray;
    }

    private sealed class NoSched : ITaskSchedulerService
    {
        public string? QueryXml() => null;
        public void Create(string xml) { }
        public void Delete() { }
    }

    private static bool WaitFor(Func<bool> cond, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { if (cond()) return true; Thread.Sleep(20); }
        return cond();
    }

    [Fact]
    public void Bootstrap_MsgOnBootTrue_Autostart_NotifiesOnce()
    {
        var tray = RunAutostart(new { msgOnBoot = true });

        Assert.True(WaitFor(() => tray.Count >= 1, 5000), "no NotifyBoot with shell.msgOnBoot=true");
        Assert.Equal(new[] { true }, tray.Boots.ToArray());
    }

    [Fact]
    public void Bootstrap_MsgOnBootFalse_Autostart_NeverNotifies()
    {
        var tray = RunAutostart(new { msgOnBoot = false });

        Assert.False(WaitFor(() => tray.Count > 0, 600));
        Assert.Empty(tray.Boots);
    }

    [Fact]
    public void Bootstrap_MsgOnBootMissing_Autostart_NeverNotifies()
    {
        var tray = RunAutostart(null);

        Assert.False(WaitFor(() => tray.Count > 0, 600));
        Assert.Empty(tray.Boots);
    }
}
