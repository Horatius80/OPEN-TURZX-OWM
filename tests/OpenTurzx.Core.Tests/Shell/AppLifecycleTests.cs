// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S08 sec 2.1 / 2.3 / 2.4 / 2.5. All fakes record into one shared ordered log. Headless, no UI.
public sealed class AppLifecycleTests
{
    private static readonly string[] ExitSequenceFalse =
    {
        "device.stopPipeline", "device.release:false", "tray.remove", "helper.stop", "gate.release",
    };

    private static readonly string[] ExitSequenceTrue =
    {
        "device.stopPipeline", "device.release:true", "tray.remove", "helper.stop", "gate.release",
    };

    private sealed class Trace
    {
        public List<string> Calls { get; } = new();
        public void Add(string call) => Calls.Add(call);
    }

    private sealed class FakeGate : IInstanceGate
    {
        private readonly Trace _t;
        public FakeGate(Trace t) => _t = t;
        public bool Owner { get; set; } = true;
        public SendResult NextSend { get; set; } = new(0, "OK");
        public bool Served { get; private set; }
        public Func<string, string>? Handler { get; private set; }

        public bool TryAcquire()
        {
            _t.Add("gate.acquire" + (Owner ? string.Empty : "(false)"));
            return Owner;
        }

        public SendResult Send(string command)
        {
            _t.Add("gate.send:" + command);
            return NextSend;
        }

        // RunServer is not part of the ordered startup log (sec 2.3 lists only the named steps).
        public void RunServer(Func<string, string> handler)
        {
            Served = true;
            Handler = handler;
        }

        public void Release() => _t.Add("gate.release");
    }

    private sealed class FakeSettings : ISettingsBootstrap
    {
        private readonly Trace _t;
        public FakeSettings(Trace t) => _t = t;
        public bool Ok { get; set; } = true;
        public bool StartMinimized { get; set; }
        public bool Load(string? settingsDir)
        {
            _t.Add("settings.load");
            return Ok;
        }
    }

    private sealed class FakeTray : ITrayHost
    {
        private readonly Trace _t;
        public FakeTray(Trace t) => _t = t;
        public void Start() => _t.Add("tray.start");
        public void Remove() => _t.Add("tray.remove");
    }

    private sealed class FakeDevice : IDeviceRuntime
    {
        private readonly Trace _t;
        public FakeDevice(Trace t) => _t = t;
        public bool HangRelease { get; set; }
        public Exception? ReleaseError { get; set; }

        public TaskCompletionSource<bool>? SensorReady { get; set; } // null: completed "not ready", as the interface default
        public TimeSpan? SensorTimeout { get; private set; }
        public TaskCompletionSource Discovered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> WaitSensorReadyAsync(TimeSpan timeout)
        {
            SensorTimeout = timeout;
            return SensorReady?.Task ?? Task.FromResult(false);
        }

        public void StartDiscovery()
        {
            _t.Add("device.discover");
            Discovered.TrySetResult();
        }
        public void StopPipeline() => _t.Add("device.stopPipeline");

        public Task ReleaseAsync(bool forceOff, CancellationToken ct)
        {
            _t.Add("device.release:" + (forceOff ? "true" : "false"));
            if (ReleaseError is { } error) return Task.FromException(error);
            if (HangRelease)
            {
                // Ignores cancellation on purpose: a hung transport that never completes.
                return new TaskCompletionSource().Task;
            }
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWindow : IMainWindowHost
    {
        private readonly Trace _t;
        public FakeWindow(Trace t) => _t = t;
        public void Show() => _t.Add("window.show");
        public void Hide() => _t.Add("window.hide");
        public void OpenEditor() => _t.Add("window.editor");
    }

    private sealed class FakeHelper : IHelperHost
    {
        private readonly Trace _t;
        public FakeHelper(Trace t) => _t = t;
        public void Stop() => _t.Add("helper.stop");
    }

    private sealed class Rig
    {
        public Trace T { get; } = new();
        public FakeGate Gate { get; }
        public FakeSettings Settings { get; }
        public FakeTray Tray { get; }
        public FakeDevice Device { get; }
        public FakeWindow Window { get; }
        public FakeHelper Helper { get; }
        public AppLifecycle App { get; }

        public Rig(AppLifecycleOptions? options = null)
        {
            Gate = new FakeGate(T);
            Settings = new FakeSettings(T);
            Tray = new FakeTray(T);
            Device = new FakeDevice(T);
            Window = new FakeWindow(T);
            Helper = new FakeHelper(T);
            App = new AppLifecycle(Gate, Settings, Tray, Device, Window, Helper, options);
        }

        public string[] Calls => T.Calls.ToArray();
    }

    private static readonly string[] OwnerStartupOrder =
    {
        "gate.acquire", "settings.load", "tray.start", "device.discover",
    };

    // ---- A-003: discovery waits for the first sensor sample ----

    [Theory]
    [InlineData("")]
    [InlineData("--autostart")]
    public async Task SensorReady_Discovery_StartsOnlyAfterFirstSample(string arg)
    {
        var rig = new Rig();
        rig.Device.SensorReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.Equal(0, rig.App.Start(arg.Length == 0 ? Array.Empty<string>() : new[] { arg }));
        Assert.Equal(new[] { "gate.acquire", "settings.load", "tray.start" }, rig.Calls);

        rig.Device.SensorReady.SetResult(true);
        await rig.Device.Discovered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(OwnerStartupOrder, rig.Calls);
        Assert.Equal(TimeSpan.FromSeconds(10), rig.Device.SensorTimeout);
    }

    [Fact]
    public async Task SensorReady_Never_DiscoveryStartsOnceAtLimit()
    {
        var limit = TimeSpan.FromMilliseconds(400);
        var rig = new Rig(new AppLifecycleOptions { SensorReadyTimeout = limit });
        rig.Device.SensorReady = new TaskCompletionSource<bool>();
        var elapsed = Stopwatch.StartNew();

        rig.App.Start(Array.Empty<string>());
        await rig.Device.Discovered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(elapsed.Elapsed >= limit - TimeSpan.FromMilliseconds(50), "discovery started before the limit: " + elapsed.Elapsed);
        Assert.Equal(limit, rig.Device.SensorTimeout);
        rig.Device.SensorReady.SetResult(true);
        await Task.Delay(200);
        Assert.Equal(OwnerStartupOrder, rig.Calls);
    }

    [Fact]
    public async Task SensorReady_ExitDuringWait_NeverStartsDiscovery()
    {
        var rig = new Rig(new AppLifecycleOptions { SensorReadyTimeout = TimeSpan.FromMilliseconds(300) });
        rig.Device.SensorReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.App.Start(Array.Empty<string>());

        Assert.Equal(0, await rig.App.ExitAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        rig.Device.SensorReady.SetResult(true);
        await Task.Delay(600); // past the limit

        var expected = new List<string> { "gate.acquire", "settings.load", "tray.start" };
        expected.AddRange(ExitSequenceFalse);
        Assert.Equal(expected, rig.Calls);
    }

    // ---- sec 2.3 start order ----

    [Fact]
    public void Start_Owner_RunsStartupInSpecOrder()
    {
        var rig = new Rig();

        int code = rig.App.Start(Array.Empty<string>());

        Assert.Equal(0, code);
        Assert.Equal(OwnerStartupOrder, rig.Calls);
        Assert.True(rig.Gate.Served, "owner must serve the control pipe");
    }

    [Fact]
    public void Start_Owner_Autostart_StartsTrayAndDevices_ButDoesNotShowWindow()
    {
        var rig = new Rig();

        int code = rig.App.Start(new[] { "--autostart" });

        Assert.Equal(0, code);
        Assert.Equal(new[] { "gate.acquire", "settings.load", "tray.start", "device.discover" }, rig.Calls);
    }

    [Fact]
    public void Start_Owner_StartMinimizedSetting_DoesNotShowWindow()
    {
        var rig = new Rig();
        rig.Settings.StartMinimized = true;

        int code = rig.App.Start(Array.Empty<string>());

        Assert.Equal(0, code);
        Assert.Equal(new[] { "gate.acquire", "settings.load", "tray.start", "device.discover" }, rig.Calls);
        Assert.DoesNotContain("window.show", rig.Calls);
    }

    // ---- S32 D: ALWAYS start in tray; legacy shell.startMinimized=false must not show the window ----

    [Fact]
    public void Start_Owner_NormalLaunch_LegacyStartMinimizedFalse_StaysInTray_NoWindow()
    {
        var rig = new Rig();
        rig.Settings.StartMinimized = false;

        int code = rig.App.Start(Array.Empty<string>());

        Assert.Equal(0, code);
        Assert.Contains("tray.start", rig.Calls);
        Assert.DoesNotContain("window.show", rig.Calls);
    }

    // ---- S32 D: window shown by tray Show / tray double-click / second launch (SHOW command) ----

    [Fact]
    public async Task HandleCommand_Show_FromTrayOrSecondLaunch_ShowsWindow()
    {
        var rig = new Rig();
        rig.App.Start(Array.Empty<string>());
        int before = Array.FindAll(rig.Calls, c => c == "window.show").Length;

        string reply = await rig.App.HandleCommandAsync("SHOW");

        Assert.Equal("OK", reply);
        Assert.Equal(before + 1, Array.FindAll(rig.Calls, c => c == "window.show").Length);
    }

    // ---- sec 2.1 second instance ----

    [Fact]
    public void Start_SecondInstance_SendsShow_ReturnsZero_StartsNothingElse()
    {
        var rig = new Rig();
        rig.Gate.Owner = false;
        rig.Gate.NextSend = new SendResult(0, "OK");

        int code = rig.App.Start(Array.Empty<string>());

        Assert.Equal(0, code);
        Assert.Equal(new[] { "gate.acquire(false)", "gate.send:SHOW" }, rig.Calls);
        Assert.False(rig.Gate.Served, "second instance must not serve the pipe");
    }

    [Fact]
    public void Start_SecondInstance_PipeTimeout_ReturnsThree_StartsNothingElse()
    {
        var rig = new Rig();
        rig.Gate.Owner = false;
        rig.Gate.NextSend = new SendResult(3, string.Empty);

        int code = rig.App.Start(Array.Empty<string>());

        Assert.Equal(3, code);
        Assert.Equal(new[] { "gate.acquire(false)", "gate.send:SHOW" }, rig.Calls);
    }

    // ---- sec 2.3 settings folder ----

    [Fact]
    public void Start_SettingsFolderUncreatable_ReturnsNonZero_NoTrayNoWindow()
    {
        var rig = new Rig();
        rig.Settings.Ok = false;

        int code = rig.App.Start(Array.Empty<string>());

        Assert.NotEqual(0, code);
        Assert.DoesNotContain("tray.start", rig.Calls);
        Assert.DoesNotContain("window.show", rig.Calls);
        Assert.DoesNotContain("device.discover", rig.Calls);
    }

    // ---- sec 2.1 pipe commands on owner ----

    [Fact]
    public async Task PipeShow_ShowsWindow_RepliesOk()
    {
        var rig = new Rig();

        string reply = await rig.App.HandleCommandAsync("SHOW");

        Assert.Equal("OK", reply);
        Assert.Equal(new[] { "window.show" }, rig.Calls);
    }

    [Fact]
    public async Task PipeEditor_ShowsWindowThenOpensEditor_RepliesOk()
    {
        var rig = new Rig();

        string reply = await rig.App.HandleCommandAsync("EDITOR");

        Assert.Equal("OK", reply);
        Assert.Equal(new[] { "window.show", "window.editor" }, rig.Calls);
    }

    [Fact]
    public void Start_SecondInstance_EditorArg_SendsEditor()
    {
        var rig = new Rig();
        rig.Gate.Owner = false;
        rig.Gate.NextSend = new SendResult(0, "OK");

        int code = rig.App.Start(new[] { "--editor" });

        Assert.Equal(0, code);
        Assert.Equal(new[] { "gate.acquire(false)", "gate.send:EDITOR" }, rig.Calls);
    }

    [Fact]
    public async Task PipeExit_RunsExitSequence()
    {
        var rig = new Rig();

        string reply = await rig.App.HandleCommandAsync("EXIT");

        Assert.Equal("OK", reply);
        Assert.Equal(ExitSequenceFalse, rig.Calls);
    }

    // ---- sec 2.5 exit ----

    [Fact]
    public async Task Exit_RunsSequenceInSpecOrder_ReturnsZero()
    {
        var rig = new Rig();

        int code = await rig.App.ExitAsync();

        Assert.Equal(0, code);
        Assert.Equal(ExitSequenceFalse, rig.Calls);
    }

    [Fact]
    public async Task ExitAndTurnOff_PassesForceOffTrue()
    {
        var rig = new Rig();

        int code = await rig.App.ExitAndTurnOffAsync();

        Assert.Equal(0, code);
        Assert.Equal(ExitSequenceTrue, rig.Calls);
        Assert.DoesNotContain("device.release:false", rig.Calls);
    }

    [Fact]
    public async Task Exit_HungDeviceRelease_IsAbandonedAfterThreeSeconds_TotalUnderFiveSeconds()
    {
        var rig = new Rig();
        rig.Device.HangRelease = true;
        var sw = Stopwatch.StartNew();

        int code = await rig.App.ExitAsync();

        sw.Stop();
        Assert.Equal(0, code);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"exit took {sw.Elapsed.TotalSeconds:F2} s, limit 5 s");
        Assert.True(sw.Elapsed >= TimeSpan.FromSeconds(2.5), $"hung release abandoned too early ({sw.Elapsed.TotalSeconds:F2} s)");
        Assert.Equal(ExitSequenceFalse, rig.Calls);
    }

    [Fact]
    public void Options_DefaultTimeouts_AreThreeAndFiveSeconds()
    {
        var defaults = new AppLifecycleOptions();

        Assert.Equal(TimeSpan.FromSeconds(3), defaults.DeviceReleaseTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), defaults.ExitTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), AppLifecycleOptions.DefaultDeviceReleaseTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), AppLifecycleOptions.DefaultExitTimeout);
    }

    [Fact]
    public async Task Exit_FailedDeviceRelease_IsTracedByType_AndStillExits()
    {
        var rig = new Rig();
        rig.Device.ReleaseError = new System.IO.IOException("detail");
        using var trace = new TraceCapture();

        int code = await rig.App.ExitAsync();

        Assert.Equal(0, code);
        Assert.Contains("Warning: 0 : device release failed: IOException", trace.Text);
    }
}
