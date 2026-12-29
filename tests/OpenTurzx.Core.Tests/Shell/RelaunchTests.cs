// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using OpenTurzx.Core.Logging;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// T14c relaunch mechanics. RED = runtime lookup of the new seams (no compile coupling to them).
// No real process start: IProcessLauncher is a DispatchProxy fake. Mutex names unique per test.
public sealed class RelaunchTests : IDisposable
{
    private readonly List<IDisposable> _owned = new();
    public void Dispose() { foreach (var d in _owned) d.Dispose(); }

    private const string Ns = "OpenTurzx.Core.Shell.";
    private static Type? LauncherType => typeof(AppLifecycle).Assembly.GetType(Ns + "IProcessLauncher");

    public class LauncherProxy : DispatchProxy
    {
        public List<string> Log { get; set; } = new();
        public bool Throw { get; set; }
        public List<string> StartArgs { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "StartSelf")
            {
                Log.Add("launcher.start");
                StartArgs.Add((string)args![0]!);
                if (Throw) throw new InvalidOperationException("start failed");
            }
            return null;
        }
    }

    private sealed class Trace
    {
        public List<string> Calls { get; } = new();
    }

    // DispatchProxy gate: records every acquire call (incl. a wait-acquire member found at runtime) and its timeout.
    public class GateProxy : DispatchProxy
    {
        public List<string> Calls { get; set; } = new();
        public bool Owner { get; set; } = true;
        public List<TimeSpan> WaitTimeouts { get; } = new();

        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            switch (m!.Name)
            {
                case "TryAcquire" when args!.Length == 0:
                    Calls.Add("gate.acquire" + (Owner ? "" : "(false)")); return Owner;
                case "TryAcquire" or "TryAcquireWait" or "AcquireWait" or "WaitAcquire":
                    var ts = args!.OfType<TimeSpan>().Single();
                    WaitTimeouts.Add(ts);
                    Calls.Add("gate.acquireWait:" + (int)ts.TotalSeconds + (Owner ? "" : "(false)")); return Owner;
                case "Send": Calls.Add("gate.send:" + args![0]); return new SendResult(0, "OK");
                case "Release": Calls.Add("gate.release"); return null;
                default: return m.ReturnType == typeof(bool) ? Owner : null;
            }
        }
    }

    private sealed class Settings : ISettingsBootstrap
    {
        public bool StartMinimized => false;
        public bool Load(string? settingsDir) => true;
    }

    private sealed class Tray : ITrayHost
    {
        private readonly Trace _t;
        public Tray(Trace t) => _t = t;
        public void Start() => _t.Calls.Add("tray.start");
        public void Remove() => _t.Calls.Add("tray.remove");
    }

    private sealed class Device : IDeviceRuntime
    {
        private readonly Trace _t;
        public Device(Trace t) => _t = t;
        public bool Hang { get; set; }
        public void StartDiscovery() => _t.Calls.Add("device.discover");
        public void StopPipeline() => _t.Calls.Add("device.stop");
        public Task ReleaseAsync(bool forceOff, CancellationToken ct)
            => Hang ? new TaskCompletionSource().Task : Task.CompletedTask;
    }

    private sealed class Window : IMainWindowHost
    {
        public void Show() { }
        public void Hide() { }
        public void OpenEditor() { }
    }

    private sealed class Helper : IHelperHost
    {
        public void Stop() { }
    }

    private sealed class Rig
    {
        public Trace T { get; } = new();
        public GateProxy G { get; }
        public Device D { get; }
        public LauncherProxy? Launcher { get; }
        public AppLifecycle App { get; }

        public Rig(bool hang = false, bool throwOnStart = false, bool nullLauncher = false, RollingLog? sink = null)
        {
            LogSink = sink;
            var lt = LauncherType;
            Assert.True(lt != null, "IProcessLauncher missing in OpenTurzx.Core.Shell");
            var create = typeof(DispatchProxy).GetMethods()
                .Single(m => m.Name == "Create" && m.GetGenericArguments().Length == 2)
                .MakeGenericMethod(lt!, typeof(LauncherProxy));
            Launcher = nullLauncher ? null : (LauncherProxy)create.Invoke(null, null)!;
            if (Launcher != null) { Launcher.Log = T.Calls; Launcher.Throw = throwOnStart; }
            G = DispatchProxy.Create<IInstanceGate, GateProxy>() is GateProxy gp ? gp : throw new InvalidOperationException();
            G.Calls = T.Calls;
            D = new Device(T) { Hang = hang };
            var opts = new AppLifecycleOptions
            {
                DeviceReleaseTimeout = TimeSpan.FromMilliseconds(100),
                ExitTimeout = TimeSpan.FromMilliseconds(300),
            };
            var ctor = typeof(AppLifecycle).GetConstructors()
                .FirstOrDefault(c => c.GetParameters().Any(p => p.ParameterType == lt));
            Assert.True(ctor != null, "AppLifecycle ctor taking IProcessLauncher missing");
            var args = ctor!.GetParameters().Select(p => p.ParameterType switch
            {
                var x when x == typeof(IInstanceGate) => (object?)G,
                var x when x == typeof(RollingLog) => LogSink,
                var x when x == typeof(ISettingsBootstrap) => new Settings(),
                var x when x == typeof(ITrayHost) => new Tray(T),
                var x when x == typeof(IDeviceRuntime) => D,
                var x when x == typeof(IMainWindowHost) => new Window(),
                var x when x == typeof(IHelperHost) => new Helper(),
                var x when x == typeof(AppLifecycleOptions) => opts,
                var x when x == lt => Launcher,
                _ => null,
            }).ToArray();
            App = (AppLifecycle)ctor.Invoke(args);
        }

        public RollingLog? LogSink { get; set; }

        public async Task<bool> RestartAsync()
        {
            var m = typeof(AppLifecycle).GetMethod("RestartAsync", Type.EmptyTypes);
            Assert.True(m != null, "AppLifecycle.RestartAsync() missing");
            Assert.Equal(typeof(Task<bool>), m!.ReturnType);
            return await (Task<bool>)m.Invoke(App, null)!;
        }
    }

    // ---- seam existence ----

    [Fact]
    public void Seams_Exist_ProcessLauncher_RestartFlag_TryAcquireWait()
    {
        var lt = LauncherType;
        Assert.NotNull(lt);
        var start = lt!.GetMethod("StartSelf", new[] { typeof(string) });
        Assert.NotNull(start);
        Assert.Equal(typeof(void), start!.ReturnType);
        Assert.NotNull(typeof(AppLifecycle).GetMethod("RestartAsync", Type.EmptyTypes));
        Assert.NotNull(typeof(SingleInstance).GetMethod("TryAcquire", new[] { typeof(TimeSpan) }));
        var prop = typeof(LaunchArgs).GetProperty("Restart");
        Assert.NotNull(prop);
        Assert.Equal(typeof(bool), prop!.PropertyType);
    }

    // ---- LaunchArgs ----

    [Fact]
    public void LaunchArgs_RestartFlag_Parsed_NotUnknown_NotError()
    {
        var a = LaunchArgs.Parse(new[] { "--restart" });
        var prop = typeof(LaunchArgs).GetProperty("Restart");
        Assert.NotNull(prop);
        Assert.True((bool)prop!.GetValue(a)!);
        Assert.Empty(a.Unknown);
        Assert.False(a.HasError);
    }

    [Fact]
    public void LaunchArgs_NoRestartFlag_DefaultsFalse()
    {
        var a = LaunchArgs.Parse(new[] { "--autostart" });
        var prop = typeof(LaunchArgs).GetProperty("Restart");
        Assert.NotNull(prop);
        Assert.False((bool)prop!.GetValue(a)!);
    }

    // ---- RestartAsync order and edge cases ----

    [Fact]
    public async Task RestartAsync_StartsChild_OnlyAfterGateReleased()
    {
        var rig = new Rig();
        await rig.RestartAsync();
        var calls = rig.T.Calls;
        int rel = calls.IndexOf("gate.release");
        int st = calls.IndexOf("launcher.start");
        Assert.True(rel >= 0, "gate released");
        Assert.True(st > rel, "child start must come after gate.release; calls=" + string.Join(",", calls));
        Assert.Equal(1, calls.Count(c => c == "launcher.start"));
        Assert.Contains("--restart", rig.Launcher!.StartArgs.Single());
    }

    private string NewLogDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "ot-relaunch-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static string ReadAllLogs(RollingLog log, string dir)
    {
        log.Dispose();
        return string.Concat(Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f =>
        {
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs);
            return sr.ReadToEnd();
        }));
    }

    [Fact]
    public void LogSeam_Exists_AppLifecycleCtorTakesRollingLog()
    {
        var ctor = typeof(AppLifecycle).GetConstructors()
            .FirstOrDefault(c => c.GetParameters().Any(p => p.ParameterType == typeof(RollingLog)));
        Assert.True(ctor != null, "AppLifecycle ctor taking RollingLog (diagnostic log seam) missing");
    }

    [Fact]
    public async Task RestartAsync_LauncherThrows_ReturnsFalse_LogsDiagnostic_GateStillReleased()
    {
        var dir = NewLogDir();
        var log = new RollingLog(new RollingLogOptions { Directory = dir });
        var rig = new Rig(throwOnStart: true, sink: log);
        bool ok = await rig.RestartAsync();
        Assert.False(ok);
        Assert.Contains("gate.release", rig.T.Calls);
        Assert.Contains("launcher.start", rig.T.Calls);
        var text = ReadAllLogs(log, dir);
        Assert.Contains("start failed", text);
        Assert.Contains("restart", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestartAsync_NullLauncher_ReturnsFalse_LogsDiagnostic()
    {
        var dir = NewLogDir();
        var log = new RollingLog(new RollingLogOptions { Directory = dir });
        var rig = new Rig(nullLauncher: true, sink: log);
        bool ok = await rig.RestartAsync();
        Assert.False(ok);
        var text = ReadAllLogs(log, dir);
        Assert.Contains("restart", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("launcher", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestartAsync_ChildStarted_ReturnsTrue()
    {
        var rig = new Rig();
        Assert.True(await rig.RestartAsync());
        Assert.Single(rig.Launcher!.StartArgs);
    }

    [Fact]
    public async Task RestartAsync_DeviceReleaseHangs_ExitTimeout_StillLaunchesChild()
    {
        var rig = new Rig(hang: true);
        var sw = Stopwatch.StartNew();
        await rig.RestartAsync();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "no hang");
        Assert.Single(rig.Launcher!.StartArgs);
    }

    [Fact]
    public void Start_RestartChild_GateNeverAcquired_StaysSecondInstance_NoTrayNoDevices()
    {
        var rig = new Rig();
        rig.G.Owner = false;
        int code = rig.App.Start(new[] { "--restart" });
        Assert.DoesNotContain("tray.start", rig.T.Calls);
        Assert.DoesNotContain("device.discover", rig.T.Calls);
        Assert.Empty(rig.Launcher!.StartArgs);
        Assert.True(code >= 0);
    }

    [Fact]
    public void Start_Restart_CallsWaitAcquire_With10Seconds()
    {
        var rig = new Rig();
        rig.App.Start(new[] { "--restart" });
        Assert.Contains("gate.acquireWait:10", rig.T.Calls);
        Assert.Equal(new[] { TimeSpan.FromSeconds(10) }, rig.G.WaitTimeouts);
        Assert.DoesNotContain("gate.acquire", rig.T.Calls);
    }

    [Fact]
    public void Start_NoRestart_CallsSingleTryAcquire_NoWait()
    {
        var rig = new Rig();
        rig.App.Start(Array.Empty<string>());
        Assert.Equal(1, rig.T.Calls.Count(c => c == "gate.acquire"));
        Assert.Empty(rig.G.WaitTimeouts);
    }

    [Fact]
    public void GateSeam_Exists_IInstanceGate_TryAcquireTimeSpan()
    {
        var m = typeof(IInstanceGate).GetMethod("TryAcquire", new[] { typeof(TimeSpan) });
        Assert.True(m != null, "IInstanceGate.TryAcquire(TimeSpan) missing");
        Assert.Equal(typeof(bool), m!.ReturnType);
    }

    // ---- SingleInstance.TryAcquire(TimeSpan) ----

    private SingleInstance Make(string id)
    {
        var si = new SingleInstance(@"Local\OT.Relaunch.Mutex." + id, "OT.Relaunch.Pipe." + id);
        _owned.Add(si);
        return si;
    }

    private static bool TryWait(SingleInstance si, TimeSpan wait)
    {
        var m = typeof(SingleInstance).GetMethod("TryAcquire", new[] { typeof(TimeSpan) });
        Assert.True(m != null, "SingleInstance.TryAcquire(TimeSpan) missing");
        return (bool)m!.Invoke(si, new object[] { wait })!;
    }

    [Fact]
    public void TryAcquireWait_FreeMutex_AcquiresImmediately()
    {
        var si = Make(Guid.NewGuid().ToString("N"));
        var sw = Stopwatch.StartNew();
        Assert.True(TryWait(si, TimeSpan.FromSeconds(5)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task TryAcquireWait_HolderReleasesWithinWait_Succeeds()
    {
        var id = Guid.NewGuid().ToString("N");
        var holder = Make(id);
        var child = Make(id);
        Assert.True(holder.TryAcquire());
        var t = Task.Run(() => { Thread.Sleep(400); holder.Dispose(); });
        Assert.True(TryWait(child, TimeSpan.FromSeconds(5)));
        await t;
    }

    [Fact]
    public void TryAcquireWait_HolderNeverReleases_ReturnsFalseAfterTimeout()
    {
        var id = Guid.NewGuid().ToString("N");
        var holder = Make(id);
        var child = Make(id);
        Assert.True(holder.TryAcquire());
        var sw = Stopwatch.StartNew();
        Assert.False(TryWait(child, TimeSpan.FromMilliseconds(500)));
        Assert.InRange(sw.Elapsed.TotalMilliseconds, 400, 3000);
    }

    [Fact]
    public void TryAcquireWait_ZeroWait_HeldMutex_FalseImmediately()
    {
        var id = Guid.NewGuid().ToString("N");
        var holder = Make(id);
        var child = Make(id);
        Assert.True(holder.TryAcquire());
        var sw = Stopwatch.StartNew();
        Assert.False(TryWait(child, TimeSpan.Zero));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void TryAcquireWait_DifferentSuffix_IsolatedFromHeldMutex()
    {
        var holder = Make(Guid.NewGuid().ToString("N"));
        var other = Make(Guid.NewGuid().ToString("N"));
        Assert.True(holder.TryAcquire());
        var sw = Stopwatch.StartNew();
        Assert.True(TryWait(other, TimeSpan.FromSeconds(5)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
    }
}
