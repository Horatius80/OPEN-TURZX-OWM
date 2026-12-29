// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Tests.Shell;

/// <summary>
/// T947: SessionEnding runs the turn-off exit path (bounded 3 s), without ConfirmExitAsync.
/// </summary>
public sealed class T947SessionEndingTurnOffTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // ── shared event-recording helper ──────────────────────────────────────────────
    public sealed class Rec
    {
        public readonly List<string> Events = new();
        public int Count(string e) { lock (Events) return Events.Count(x => x == e); }
        public void Add(string e) { lock (Events) Events.Add(e); }
        public int IndexOf(string e) { lock (Events) return Events.IndexOf(e); }
    }

    // ── DispatchProxy host that counts ConfirmExitAsync calls ──────────────────────
    public class HostProxy : DispatchProxy
    {
        public Rec Rec = null!;
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name != "ConfirmExitAsync") return null;
            Rec.Add("confirm");
            return Task.FromResult(true);
        }
    }

    // ── fakes mirroring T14d3b2 ────────────────────────────────────────────────────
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

    /// <summary>Device that logs release and optionally hangs.</summary>
    private sealed class Device : IDeviceRuntime
    {
        private readonly Rec _r;
        private readonly TaskCompletionSource<bool>? _hang;
        public Device(Rec r, TaskCompletionSource<bool>? hang = null) { _r = r; _hang = hang; }
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct)
        {
            _r.Add(forceOff ? "release-off" : "release");
            return _hang is null ? Task.CompletedTask : _hang.Task;
        }
    }

    /// <summary>Device that throws on release.</summary>
    private sealed class ThrowingDevice : IDeviceRuntime
    {
        private readonly Rec _r; public ThrowingDevice(Rec r) => _r = r;
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct)
        {
            _r.Add(forceOff ? "release-off" : "release");
            throw new InvalidOperationException("device release failed");
        }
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

    private static AppLifecycle NewLifecycle(Rec rec, IMainWindowHost host, IDeviceRuntime? device = null) =>
        new(new Gate(rec), new Settings(), new Tray(),
            device ?? new Device(rec), host, new Helper(),
            new AppLifecycleOptions { DeviceReleaseTimeout = TimeSpan.FromSeconds(2), ExitTimeout = TimeSpan.FromSeconds(3) });

    private static object NewTrayCommands(IMainWindowHost host, AppLifecycle lc)
    {
        var t = typeof(AppBootstrap).GetNestedType("TrayCommands", All) ?? throw new Xunit.Sdk.XunitException("TrayCommands missing");
        return Activator.CreateInstance(t, new Func<IMainWindowHost>(() => host), new Func<AppLifecycle>(() => lc))!;
    }

    private static MethodInfo ConfirmMethod() => typeof(IMainWindowHost).GetMethod("ConfirmExitAsync", Type.EmptyTypes)
        ?? throw new Xunit.Sdk.XunitException("seam missing: IMainWindowHost.ConfirmExitAsync()");

    private static async Task<bool> WaitFor(Func<bool> cond, int ms = 3000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { if (cond()) return true; await Task.Delay(20); }
        return cond();
    }

    // ── source-text wiring pin (same style as T45d :174-183) ──────────────────────
    private static string RepoSrc(string rel)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", rel))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "src", rel));
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 1. Wiring pin: SessionEnding handler calls FlushNow -> CloseAllEditorsOnExit -> SessionEndExit
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public void Wiring_SessionEnding_CallsFlushThenCloseThenTurnOff()
    {
        var src = RepoSrc(@"OpenTurzx.App\Shell\Adapters.cs");
        var at = src.IndexOf("onSessionEnd = ", StringComparison.Ordinal);
        Assert.True(at >= 0, "onSessionEnd handler not found");
        // Grab the handler body up to the ProcessExit subscription line
        var stmt = src.Substring(at, src.IndexOf("AppDomain.CurrentDomain.ProcessExit +=", at, StringComparison.Ordinal) - at);
        var flush = stmt.IndexOf("FlushNow()", StringComparison.Ordinal);
        var close = stmt.IndexOf("CloseAllEditorsOnExit", StringComparison.Ordinal);
        var turnOff = stmt.IndexOf("SessionEndExit", StringComparison.Ordinal);
        Assert.True(flush >= 0, "FlushNow() missing from SessionEnding handler");
        Assert.True(close > flush, "CloseAllEditorsOnExit must come after FlushNow");
        Assert.True(turnOff > close, "SessionEndExit must come after CloseAllEditorsOnExit");
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 2. SessionEndExit seam exists and is internal static
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public void Seam_SessionEndExit_ExistsAsInternalStatic()
    {
        var m = typeof(AppBootstrap).GetMethod("SessionEndExit", All);
        Assert.NotNull(m);
        Assert.True(m!.IsStatic, "SessionEndExit must be static");
        Assert.True(m.IsAssembly, "SessionEndExit must be internal");
        var ps = m.GetParameters();
        Assert.Equal(2, ps.Length);
        Assert.Equal(typeof(AppLifecycle), ps[0].ParameterType);
        Assert.Equal(typeof(TimeSpan), ps[1].ParameterType);
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 3. null lifecycle: returns immediately, no throw
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public void SessionEndExit_NullLifecycle_ReturnsImmediately()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // Should not throw and should return well under 100 ms
        SessionEndExitSafe(null, TimeSpan.FromSeconds(3));
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 500, $"null lifecycle took {sw.ElapsedMilliseconds} ms");
    }

    /// <summary>Invoke SessionEndExit via reflection (internal static).</summary>
    private static void SessionEndExitSafe(AppLifecycle? lc, TimeSpan limit)
    {
        var m = typeof(AppBootstrap).GetMethod("SessionEndExit", All)
            ?? throw new Xunit.Sdk.XunitException("SessionEndExit seam missing");
        m.Invoke(null, new object?[] { lc, limit });
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 4. no device connected (ReleaseAsync returns CompletedTask): completes quickly
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public async Task SessionEndExit_NoDevice_CompletesQuickly()
    {
        var rec = new Rec();
        NewHost(rec, out var host);
        var lc = NewLifecycle(rec, host, new Device(rec));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        SessionEndExitSafe(lc, TimeSpan.FromSeconds(3));
        sw.Stop();
        // Should complete well within 2 s (no device, fast path)
        Assert.True(sw.ElapsedMilliseconds < 2000, $"no-device exit took {sw.ElapsedMilliseconds} ms");
        Assert.True(await WaitFor(() => rec.Count("release-off") == 1), "release-off never happened");
        Assert.Equal(0, rec.Count("confirm"));
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 5. turn-off fails (ReleaseAsync throws): exception swallowed, no rethrow
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public async Task SessionEndExit_ReleaseFails_SwallowsException()
    {
        var rec = new Rec();
        NewHost(rec, out var host);
        var lc = NewLifecycle(rec, host, new ThrowingDevice(rec));
        // Must not throw
        SessionEndExitSafe(lc, TimeSpan.FromSeconds(3));
        Assert.True(await WaitFor(() => rec.Count("release-off") >= 1), "release-off never attempted");
        Assert.Equal(0, rec.Count("confirm"));
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 6. turn-off exceeds 3 s limit (hanging ReleaseAsync): returns in <= ~4 s
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public async Task SessionEndExit_HangingRelease_ReturnsBounded()
    {
        var rec = new Rec();
        NewHost(rec, out var host);
        var hang = new TaskCompletionSource<bool>();
        var lc = NewLifecycle(rec, host, new Device(rec, hang));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        SessionEndExitSafe(lc, TimeSpan.FromSeconds(3));
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 4500, $"bounded wait exceeded: {sw.ElapsedMilliseconds} ms");
        Assert.Equal(0, rec.Count("confirm"));
        // Clean up the hanging task so the test runner doesn't complain
        hang.SetResult(true);
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 7. ExitWithoutConfirm: shares _exit, never calls ConfirmExitAsync
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public async Task ExitWithoutConfirm_NeverConfirms()
    {
        var rec = new Rec();
        NewHost(rec, out var host);
        var lc = NewLifecycle(rec, host);
        var tray = NewTrayCommands(host, lc);
        var m = tray.GetType().GetMethod("ExitWithoutConfirm", All);
        Assert.NotNull(m);
        m!.Invoke(tray, new object[] { true }); // forceOff = true
        Assert.True(await WaitFor(() => rec.Count("release-off") == 1), "release-off never happened");
        Assert.Equal(0, rec.Count("confirm"));
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 8. ExitWithoutConfirm called twice: ReleaseAsync called exactly once
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public async Task ExitWithoutConfirm_CalledTwice_ReleasesOnce()
    {
        var rec = new Rec();
        NewHost(rec, out var host);
        var lc = NewLifecycle(rec, host);
        var tray = NewTrayCommands(host, lc);
        var m = tray.GetType().GetMethod("ExitWithoutConfirm", All);
        Assert.NotNull(m);
        m!.Invoke(tray, new object[] { true });
        m!.Invoke(tray, new object[] { true });
        Assert.True(await WaitFor(() => rec.Count("release-off") >= 1), "release-off never happened");
        await Task.Delay(200); // give time for a second release to appear if buggy
        Assert.Equal(1, rec.Count("release-off"));
        Assert.Equal(0, rec.Count("confirm"));
    }

    // ═══════════════════════════════════════════════════════════════════════════════
    // 9. tray Exit already in flight: SessionEndExit shares the task, no double release
    // ═══════════════════════════════════════════════════════════════════════════════
    [Fact]
    public async Task ExitWithoutConfirm_AfterTrayExit_SharesTask()
    {
        var rec = new Rec();
        NewHost(rec, out var host);
        var lc = NewLifecycle(rec, host);
        var tray = NewTrayCommands(host, lc);
        // Tray Exit first (forceOff=false)
        var exitMethod = tray.GetType().GetMethod("Exit", Type.EmptyTypes);
        Assert.NotNull(exitMethod);
        exitMethod!.Invoke(tray, null);
        // Immediately call ExitWithoutConfirm (forceOff=true) - should share _exit
        var noConfirm = tray.GetType().GetMethod("ExitWithoutConfirm", All);
        Assert.NotNull(noConfirm);
        noConfirm!.Invoke(tray, new object[] { true });
        Assert.True(await WaitFor(() => rec.Count("release") + rec.Count("release-off") >= 1), "no release happened");
        await Task.Delay(300);
        // Only one of release or release-off should have happened (shared task)
        int totalReleases = rec.Count("release") + rec.Count("release-off");
        Assert.Equal(1, totalReleases);
        // The tray Exit path does call ConfirmExitAsync (that's expected)
        // but ExitWithoutConfirm must not add another confirm
        // confirm count should be 1 (from tray Exit), not 2
        Assert.True(rec.Count("confirm") <= 1);
    }
}