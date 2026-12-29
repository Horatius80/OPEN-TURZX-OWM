// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T14d3b2 RED: tray Exit/ExitAndTurnOff await IMainWindowHost.ConfirmExitAsync before AppLifecycle exit.
// Pipe EXIT and RestartAsync never confirm. Runtime lookup only (no compile coupling); fakes only.
public sealed class T14d3b2TrayExitConfirmTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    public sealed class Rec
    {
        public readonly List<string> Events = new();
        public int Count(string e) { lock (Events) return Events.Count(x => x == e); }
        public void Add(string e) { lock (Events) Events.Add(e); }
        public int IndexOf(string e) { lock (Events) return Events.IndexOf(e); }
    }

    public class HostProxy : DispatchProxy
    {
        public Rec Rec = null!;
        public TaskCompletionSource<bool>? Pending;
        public bool Throw;
        public bool Result = true;
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name != "ConfirmExitAsync") return null;
            Rec.Add("confirm");
            if (Throw) throw new InvalidOperationException("dialog failed");
            return Pending is null ? Task.FromResult(Result) : Pending.Task;
        }
    }

    private sealed class Gate : IInstanceGate
    {
        private readonly Rec _r; public Gate(Rec r) => _r = r;
        public bool TryAcquire() => true;
        public SendResult Send(string command) => throw new NotSupportedException();
        public void RunServer(Func<string, string> handler) { }
        public void Release() => _r.Add("gate");
    }
    private sealed class Settings : ISettingsBootstrap { public bool Load(string? d) => true; }
    private sealed class Tray : ITrayHost { public void Start() { } public void Remove() { } }
    private sealed class Helper : IHelperHost { public void Stop() { } }
    private sealed class Device : IDeviceRuntime
    {
        private readonly Rec _r; public Device(Rec r) => _r = r;
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) { _r.Add(forceOff ? "release-off" : "release"); return Task.CompletedTask; }
    }
    private sealed class NoOpHost : IMainWindowHost { public void Show() { } public void Hide() { } }

    private static HostProxy NewHost(Rec rec, out IMainWindowHost host)
    {
        var p = DispatchProxy.Create<IMainWindowHost, HostProxy>();
        var hp = (HostProxy)(object)p;
        hp.Rec = rec;
        host = p;
        return hp;
    }

    private static AppLifecycle NewLifecycle(Rec rec, IMainWindowHost host) =>
        new(new Gate(rec), new Settings(), new Tray(), new Device(rec), host, new Helper(),
            new AppLifecycleOptions { DeviceReleaseTimeout = TimeSpan.FromSeconds(2), ExitTimeout = TimeSpan.FromSeconds(3) });

    private static ITrayCommands NewTrayCommands(IMainWindowHost host, AppLifecycle lc)
    {
        var t = typeof(AppBootstrap).GetNestedType("TrayCommands", All) ?? throw new Xunit.Sdk.XunitException("TrayCommands missing");
        return (ITrayCommands)Activator.CreateInstance(t, new Func<IMainWindowHost>(() => host), new Func<AppLifecycle>(() => lc))!;
    }

    private static MethodInfo ConfirmMethod() => typeof(IMainWindowHost).GetMethod("ConfirmExitAsync", Type.EmptyTypes)
        ?? throw new Xunit.Sdk.XunitException("seam missing: IMainWindowHost.ConfirmExitAsync() default Task.CompletedTask");

    private static async Task<bool> WaitFor(Func<bool> cond, int ms = 3000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { if (cond()) return true; await Task.Delay(20); }
        return cond();
    }

    [Fact]
    public async Task Seam_IMainWindowHost_HasConfirmExitAsync_DefaultCompleted()
    {
        var m = ConfirmMethod();
        Assert.Equal(typeof(Task<bool>), m.ReturnType);
        Assert.False(m.IsAbstract, "must be a default interface member");
        Assert.True(await ((Task<bool>)m.Invoke(new NoOpHost(), null)!).WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task TrayExit_ConfirmsOnce_BeforeRelease()
    {
        ConfirmMethod();
        var rec = new Rec(); NewHost(rec, out var host);
        NewTrayCommands(host, NewLifecycle(rec, host)).Exit();
        Assert.True(await WaitFor(() => rec.Count("release") == 1), "device release never happened");
        Assert.Equal(1, rec.Count("confirm"));
        Assert.True(rec.IndexOf("confirm") >= 0 && rec.IndexOf("confirm") < rec.IndexOf("release"), "confirm must precede release");
    }

    [Fact]
    public async Task TrayExitAndTurnOff_ConfirmsOnce_BeforeRelease()
    {
        ConfirmMethod();
        var rec = new Rec(); NewHost(rec, out var host);
        NewTrayCommands(host, NewLifecycle(rec, host)).ExitAndTurnOff();
        Assert.True(await WaitFor(() => rec.Count("release-off") == 1), "device release (forceOff) never happened");
        Assert.Equal(1, rec.Count("confirm"));
        Assert.True(rec.IndexOf("confirm") >= 0 && rec.IndexOf("confirm") < rec.IndexOf("release-off"), "confirm must precede release");
    }

    [Fact]
    public async Task TwoTrayExits_WhileConfirmPending_NoExitBeforeAnswer_EffectsOnce()
    {
        ConfirmMethod();
        var rec = new Rec(); var hp = NewHost(rec, out var host);
        hp.Pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cmds = NewTrayCommands(host, NewLifecycle(rec, host));
        cmds.Exit(); cmds.Exit();
        Assert.True(await WaitFor(() => rec.Count("confirm") >= 1), "host confirm never called");
        await Task.Delay(300);
        Assert.Equal(0, rec.Count("release"));
        Assert.Equal(0, rec.Count("gate"));
        hp.Pending.SetResult(true);
        Assert.True(await WaitFor(() => rec.Count("release") >= 1), "exit did not proceed after answer");
        await Task.Delay(300);
        Assert.Equal(1, rec.Count("release"));
        Assert.Equal(1, rec.Count("gate"));
    }

    [Fact]
    public async Task PipeExit_NeverConfirms_StillExits()
    {
        ConfirmMethod();
        var rec = new Rec(); NewHost(rec, out var host);
        var reply = await NewLifecycle(rec, host).HandleCommandAsync("EXIT");
        Assert.Equal("OK", reply);
        Assert.Equal(1, rec.Count("release"));
        Assert.Equal(0, rec.Count("confirm"));
    }

    [Fact]
    public async Task RestartAsync_NeverConfirms()
    {
        ConfirmMethod();
        var rec = new Rec(); NewHost(rec, out var host);
        await NewLifecycle(rec, host).RestartAsync();
        Assert.Equal(1, rec.Count("release"));
        Assert.Equal(0, rec.Count("confirm"));
    }

    [Fact]
    public async Task TrayExit_HostConfirmThrows_StillExits()
    {
        ConfirmMethod();
        var rec = new Rec(); var hp = NewHost(rec, out var host);
        hp.Throw = true;
        NewTrayCommands(host, NewLifecycle(rec, host)).Exit();
        Assert.True(await WaitFor(() => rec.Count("release") == 1), "app must still exit when confirm throws");
        Assert.Equal(1, rec.Count("confirm"));
    }

    [Fact]
    public async Task LazyWindow_ForwardsConfirmExitAsync_ToRealHost()
    {
        var m = ConfirmMethod();
        var rec = new Rec(); NewHost(rec, out var host);
        var t = typeof(AppBootstrap).GetNestedType("LazyWindow", All) ?? throw new Xunit.Sdk.XunitException("LazyWindow missing");
        var lw = (IMainWindowHost)Activator.CreateInstance(t, new Lazy<IMainWindowHost>(() => host))!;
        await ((Task)m.Invoke(lw, null)!).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, rec.Count("confirm"));
    }

    private static Type MainWindowHostType() =>
        typeof(AppBootstrap).Assembly.GetType("OpenTurzx.App.Shell.MainWindowHost", true)!;

    [Fact]
    public void MainWindowHost_DeclaresConfirmExitAsync()
    {
        var m = MainWindowHostType().GetMethod("ConfirmExitAsync", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes);
        Assert.NotNull(m);
        Assert.Equal(typeof(Task<bool>), m!.ReturnType);
    }

    [Fact]
    public async Task TrayExit_HostConfirmFalse_AbortsExit_AndAllowsRetry()
    {
        ConfirmMethod();
        var rec = new Rec(); var hp = NewHost(rec, out var host);
        hp.Result = false;
        var cmds = NewTrayCommands(host, NewLifecycle(rec, host));
        cmds.Exit();
        Assert.True(await WaitFor(() => rec.Count("confirm") == 1));
        await Task.Delay(100);
        Assert.Equal(0, rec.Count("release"));
        hp.Result = true;
        cmds.Exit();
        Assert.True(await WaitFor(() => rec.Count("release") == 1), "retry after aborted exit must succeed");
        Assert.Equal(2, rec.Count("confirm"));
    }

    [Fact]
    public async Task MainWindowHost_NoWindow_ConfirmCompletes_NoThrow()
    {
        var m = ConfirmMethod();
        var ctor = MainWindowHostType().GetConstructors(All).Single();
        var args = ctor.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        args[0] = System.IO.Path.GetTempPath(); args[1] = "en"; args[2] = true;
        var host = ctor.Invoke(args);
        var ex = await Record.ExceptionAsync(() => ((Task)m.Invoke(host, null)!).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Null(ex);
        Assert.NotNull(MainWindowHostType().GetMethod("ConfirmExitAsync", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes));
    }
}
