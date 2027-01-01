// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// T12b1 RED: autostart + shell.msgOnBoot -> one ITrayHost.NotifyBoot(bool) after the first connection or timeout.
// Not-yet-existing members (NotifyBoot, WaitFirstConnectionAsync, MsgOnBoot, BootNotifyTimeout) are bound at runtime
// by name: the fakes declare matching public methods, options are set by reflection. Item 10 (reader guard for
// shell.msgOnBoot) is covered by SettingsReaderGuardTests.
public sealed class MsgOnBootTests
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);
    // Upper bound for polling only; a met condition returns at once. The product runs the wait on the thread pool,
    // which can take several seconds to pick it up while the whole suite is running.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private sealed class Gate : IInstanceGate
    {
        public bool Owner { get; set; } = true;
        public bool TryAcquire() => Owner;
        public SendResult Send(string command) => new(0, "OK");
        public void RunServer(Func<string, string> handler) { }
        public void Release() { }
    }

    private sealed class Settings : ISettingsBootstrap
    {
        public bool Ok { get; set; } = true;
        public bool Load(string? settingsDir) => Ok;
    }

    private sealed class FakeTray : ITrayHost
    {
        public ConcurrentQueue<string> Events { get; } = new();
        public void Start() => Events.Enqueue("tray.start");
        public void Remove() => Events.Enqueue("tray.remove");
        public void NotifyBoot(bool displayConnected) => Events.Enqueue("tray.notifyboot:" + (displayConnected ? "true" : "false"));
    }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public TaskCompletionSource<bool> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Throw { get; set; }
        public int WaitCalls;
        public TimeSpan? TimeoutArg;

        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;

        public Task<bool> WaitFirstConnectionAsync(TimeSpan timeout)
        {
            Interlocked.Increment(ref WaitCalls);
            TimeoutArg = timeout;
            if (Throw) throw new InvalidOperationException("boom");
            return Tcs.Task;
        }
    }

    private sealed class Window : IMainWindowHost
    {
        public void Show() { }
        public void Hide() { }
    }

    private sealed class Helper : IHelperHost
    {
        public void Stop() { }
    }

    private sealed class Rig
    {
        public Gate G { get; } = new();
        public Settings S { get; } = new();
        public FakeTray Tray { get; } = new();
        public FakeDevice Dev { get; } = new();
        public AppLifecycle App { get; }

        public Rig(Func<bool>? msgOnBoot, TimeSpan? timeout = null)
        {
            var opts = new AppLifecycleOptions();
            SetInit(opts, "MsgOnBoot", msgOnBoot);
            if (timeout is { } t) SetInit(opts, "BootNotifyTimeout", t);
            App = new AppLifecycle(G, S, Tray, Dev, new Window(), new Helper(), opts);
        }

        public string[] Notifies => Tray.Events.Where(e => e.StartsWith("tray.notifyboot:", StringComparison.Ordinal)).ToArray();
    }

    // init setters are plain setters at runtime; a missing property is a RED assertion, not a compile error.
    private static void SetInit(AppLifecycleOptions o, string name, object? value)
    {
        var p = typeof(AppLifecycleOptions).GetProperty(name);
        Assert.True(p != null, "AppLifecycleOptions." + name + " must exist (T12b1)");
        p!.SetValue(o, value);
    }

    private static bool WaitFor(Func<bool> cond)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < Limit)
        {
            if (cond()) return true;
            Thread.Sleep(10);
        }
        return cond();
    }

    // 1
    [Fact]
    public void Autostart_MsgOnBoot_FirstConnection_NotifiesConnectedOnce_AfterTrayStart()
    {
        var rig = new Rig(() => true);

        Assert.Equal(0, rig.App.Start(new[] { "--autostart" }));
        rig.Dev.Tcs.TrySetResult(true);

        Assert.True(WaitFor(() => rig.Notifies.Length > 0), "NotifyBoot(true) expected after first connection");
        Thread.Sleep(Settle);
        Assert.Equal(new[] { "tray.notifyboot:true" }, rig.Notifies);
        var all = rig.Tray.Events.ToArray();
        Assert.True(Array.IndexOf(all, "tray.start") >= 0);
        Assert.True(Array.IndexOf(all, "tray.start") < Array.IndexOf(all, "tray.notifyboot:true"));
    }

    // 2
    [Fact]
    public void Autostart_MsgOnBoot_NoConnection_NotifiesDisconnected()
    {
        var rig = new Rig(() => true);

        rig.App.Start(new[] { "--autostart" });
        rig.Dev.Tcs.TrySetResult(false);

        Assert.True(WaitFor(() => rig.Notifies.Length > 0), "NotifyBoot(false) expected");
        Assert.Equal(new[] { "tray.notifyboot:false" }, rig.Notifies);
    }

    // 3
    [Fact]
    public void Autostart_MsgOnBoot_PassesConfiguredTimeoutToDevice()
    {
        var timeout = TimeSpan.FromMilliseconds(50);
        var rig = new Rig(() => true, timeout);

        rig.App.Start(new[] { "--autostart" });

        Assert.True(WaitFor(() => rig.Dev.WaitCalls > 0), "WaitFirstConnectionAsync must be called");
        Assert.Equal(timeout, rig.Dev.TimeoutArg);
        Assert.Equal(1, rig.Dev.WaitCalls);
    }

    [Fact]
    public void BootNotifyTimeout_DefaultsToTenSeconds()
    {
        var p = typeof(AppLifecycleOptions).GetProperty("BootNotifyTimeout");
        Assert.True(p != null, "AppLifecycleOptions.BootNotifyTimeout must exist");
        Assert.Equal(TimeSpan.FromSeconds(10), p!.GetValue(new AppLifecycleOptions()));
    }

    // 4 (negative; green today by absence, positive control = test 1)
    [Fact]
    public void ManualLaunch_NoAutostart_NoNotify()
    {
        var rig = new Rig(() => true);
        rig.Dev.Tcs.TrySetResult(true);

        rig.App.Start(Array.Empty<string>());
        Thread.Sleep(Settle);

        Assert.Empty(rig.Notifies);
        Assert.Equal(0, rig.Dev.WaitCalls);
    }

    // 5 (negative: delegate false, and null delegate)
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Autostart_MsgOnBootOff_NoNotify(bool nullDelegate)
    {
        var rig = new Rig(nullDelegate ? null : () => false);
        rig.Dev.Tcs.TrySetResult(true);

        rig.App.Start(new[] { "--autostart" });
        Thread.Sleep(Settle);

        Assert.Empty(rig.Notifies);
        Assert.Equal(0, rig.Dev.WaitCalls);
    }

    // 6 (negative)
    [Fact]
    public void SecondInstance_GateLost_NoNotify()
    {
        var rig = new Rig(() => true);
        rig.G.Owner = false;
        rig.Dev.Tcs.TrySetResult(true);

        rig.App.Start(new[] { "--autostart" });
        Thread.Sleep(Settle);

        Assert.Empty(rig.Notifies);
        Assert.Equal(0, rig.Dev.WaitCalls);
    }

    // 7 (negative)
    [Fact]
    public void SettingsLoadFails_NoNotify()
    {
        var rig = new Rig(() => true);
        rig.S.Ok = false;
        rig.Dev.Tcs.TrySetResult(true);

        int code = rig.App.Start(new[] { "--autostart" });
        Thread.Sleep(Settle);

        Assert.Equal(2, code);
        Assert.Empty(rig.Notifies);
        Assert.Equal(0, rig.Dev.WaitCalls);
    }

    // 8 (WaitFirst must be attempted; then no notify, no crash)
    [Fact]
    public void WaitFirstThrows_NoNotify_StartStillReturnsZero()
    {
        var rig = new Rig(() => true);
        rig.Dev.Throw = true;

        int code = rig.App.Start(new[] { "--autostart" });

        Assert.Equal(0, code);
        Assert.True(WaitFor(() => rig.Dev.WaitCalls > 0), "WaitFirstConnectionAsync must be attempted");
        Thread.Sleep(Settle);
        Assert.Empty(rig.Notifies);
    }

    // 9
    [Fact]
    public void Start_ReturnsBeforeFirstConnectionCompletes()
    {
        var rig = new Rig(() => true);

        int code = rig.App.Start(new[] { "--autostart" });

        Assert.Equal(0, code);
        Assert.True(WaitFor(() => rig.Dev.WaitCalls > 0), "WaitFirstConnectionAsync must be started");
        Assert.False(rig.Dev.Tcs.Task.IsCompleted);
        Assert.Empty(rig.Notifies);
    }
}
