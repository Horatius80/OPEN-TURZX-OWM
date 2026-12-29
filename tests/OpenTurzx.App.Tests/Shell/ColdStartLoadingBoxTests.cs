// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T341 PM slice 6 (A-003): P1 sensor-ready gate before first render. Startup must stay in the
// loading state until the sensor reader reports the first pass ready; unbound sensors must never
// render as "00". RED = seams (BootstrapOverrides.SensorReadyGateFactory, AppBootstrap.SensorReadyChanged,
// WaitSensorReadyAsync) do not exist yet; every seam is looked up by name so the failure is an
// assertion, not a compile error (T14d pattern).
[Collection("AppBootstrapStatics")]
public sealed class SensorReadyGateTests : IDisposable
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private readonly List<string> _suffixes = new();
    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        typeof(AppBootstrap).GetProperty("SensorReadyChanged", All)?.SetValue(null, null);
        foreach (var s in _suffixes)
        {
            using var c = new SingleInstance(@"Local\OpenTURZX.SingleInstance" + s, SingleInstance.BuildPipeName() + s);
            c.Send("EXIT");
        }
        foreach (var d in _dirs)
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch (IOException) { }
    }

    private sealed class FakeTray : ITrayHost { public void Start() { } public void Remove() { } }

    private sealed class NoWindow : IMainWindowHost
    {
        public void Show() { }
        public void Hide() { }
    }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }

    // Device runtime that records WaitSensorReadyAsync calls; the fake predicate drives readiness.
    private sealed class RecordingDevice : IDeviceRuntime
    {
        public int WaitCalls;
        public TimeSpan? TimeoutArg;
        public TaskCompletionSource<bool> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> WaitSensorReadyAsync(TimeSpan timeout)
        {
            Interlocked.Increment(ref WaitCalls);
            TimeoutArg = timeout;
            return Tcs.Task;
        }
    }

    private string NewSuffix() { var s = "." + Guid.NewGuid().ToString("N"); _suffixes.Add(s); return s; }
    private string NewDir() { var d = Path.Combine(Path.GetTempPath(), "ot-t341-" + Guid.NewGuid().ToString("N")); _dirs.Add(d); return d; }

    // Seam lookups by name: a missing seam is a RED assertion, never a compile error.
    private static PropertyInfo RequireGateFactorySeam() =>
        typeof(BootstrapOverrides).GetProperty("SensorReadyGateFactory", All)
        ?? throw new Xunit.Sdk.XunitException("seam missing: BootstrapOverrides.SensorReadyGateFactory (Func<IDeviceRuntime, Func<Task<bool>>?>?, init)");

    private static PropertyInfo RequireChangedSeam() =>
        typeof(AppBootstrap).GetProperty("SensorReadyChanged", All)
        ?? throw new Xunit.Sdk.XunitException("seam missing: internal static Action<bool>? AppBootstrap.SensorReadyChanged");

    // The setter is private: reflection installs a recorder so invocations can be counted.
    // The callback is process-wide static and a gate left pending by an earlier Run reports up to 10 s later,
    // so only calls carrying this recorder's execution context (flowed from this test's own Run) count.
    private static readonly AsyncLocal<List<bool>?> Recording = new();

    private static List<bool> Record()
    {
        var calls = new List<bool>();
        Recording.Value = calls;
        RequireChangedSeam().SetValue(null, (Action<bool>)(v => { if (Recording.Value == calls) lock (calls) calls.Add(v); }));
        return calls;
    }

    private static BootstrapOverrides Make(string suffix, IDeviceRuntime device, Func<Task<bool>>? gatePredicate,
        Action<IDeviceRuntime>? onCreated = null)
    {
        var o = new BootstrapOverrides
        {
            InstanceSuffix = suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => new NoWindow(),
            DeviceRuntimeFactory = _ => device,
            OnDeviceRuntimeCreated = onCreated,
        };
        if (gatePredicate is not null)
            RequireGateFactorySeam().SetValue(o, (Func<IDeviceRuntime, Func<Task<bool>>?>)(_ => gatePredicate));
        return o;
    }

    private static bool WaitFor(Func<bool> cond, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { if (cond()) return true; Thread.Sleep(20); }
        return cond();
    }

    // 1: seams exist with the locked signatures.
    [Fact]
    public void Seams_Exist()
    {
        Assert.NotNull(RequireGateFactorySeam());
        Assert.NotNull(RequireChangedSeam());
        Assert.True(typeof(NullDeviceRuntime).GetMethod("WaitSensorReadyAsync", new[] { typeof(TimeSpan) }) is not null,
            "seam missing: NullDeviceRuntime.WaitSensorReadyAsync(TimeSpan)");
        Assert.True(typeof(ComposedDevices).GetMethod("WaitSensorReadyAsync", new[] { typeof(TimeSpan) }) is not null,
            "seam missing: ComposedDevices.WaitSensorReadyAsync(TimeSpan)");
    }

    // 2: ready fake -> SensorReadyChanged fires exactly once with true.
    [Fact]
    public void Run_GateReady_FiresSensorReadyChangedOnce()
    {
        RequireGateFactorySeam(); RequireChangedSeam();
        var suffix = NewSuffix();
        var calls = Record();
        var fired = 0;
        var o = Make(suffix, new FakeDevice(), () => { Interlocked.Increment(ref fired); return Task.FromResult(true); });
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, o));
        Assert.True(WaitFor(() => calls.Count > 0, 5000), "SensorReadyChanged never fired");
        Thread.Sleep(200);
        Assert.Equal(1, fired);
        Assert.Equal(new[] { true }, calls.ToArray());
    }

    // 3: never-ready gate -> timeout elapses, callback NOT fired, Run still returns 0.
    [Fact]
    public void Run_GateNeverReady_CallbackNotFired_RunStillZero()
    {
        RequireGateFactorySeam(); RequireChangedSeam();
        var suffix = NewSuffix();
        var calls = Record();
        var device = new RecordingDevice();
        var o = Make(suffix, device, () => new TaskCompletionSource<bool>().Task);
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, o));
        Thread.Sleep(300);
        Assert.Empty(calls);
        Assert.Equal(0, device.WaitCalls); // gate wait is driven by the factory predicate, not the device
    }

    // 4: factory null -> gate considered ready immediately, no callback, Show path unchanged.
    [Fact]
    public void Run_NullGateFactory_NoCallback_ShowUnchanged()
    {
        var calls = Record();
        var suffix = NewSuffix();
        var o = Make(suffix, new FakeDevice(), null);
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, o));
        Thread.Sleep(200);
        Assert.Empty(calls);
    }

    // 5: OnDeviceRuntimeCreated runs before the gate wait starts (order assertion).
    [Fact]
    public void Run_DeviceRuntimeCreated_BeforeGateWait()
    {
        RequireGateFactorySeam(); RequireChangedSeam();
        var order = new List<string>();
        var suffix = NewSuffix();
        var device = new RecordingDevice();
        var o = Make(suffix, device, () => { lock (order) order.Add("gate"); return (Task<bool>)Task.Delay(TimeSpan.FromSeconds(30)); },
            onCreated: rt => { lock (order) order.Add("created"); });
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, o));
        Assert.True(WaitFor(() => order.Count >= 2, 5000), "gate wait or created callback never ran");
        Assert.Equal(new[] { "created", "gate" }, order.ToArray());
    }

    // 6: exception inside the predicate is swallowed; gate stays not-ready (never render "00" as ready).
    [Fact]
    public void Run_PredicateThrows_Swallowed_GateStaysNotReady()
    {
        RequireGateFactorySeam(); RequireChangedSeam();
        var suffix = NewSuffix();
        var calls = Record();
        var o = Make(suffix, new FakeDevice(), () => throw new InvalidOperationException("sensor boom"));
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, o));
        Thread.Sleep(300);
        Assert.Equal(new[] { false }, calls.ToArray()); // T658: a failed gate reports not-ready once
    }

    // 7: NullDeviceRuntime.WaitSensorReadyAsync is never ready on its own.
    [Fact]
    public async Task NullDeviceRuntime_WaitSensorReady_ReturnsFalse()
    {
        var m = typeof(NullDeviceRuntime).GetMethod("WaitSensorReadyAsync", new[] { typeof(TimeSpan) });
        Assert.True(m is not null, "seam missing: NullDeviceRuntime.WaitSensorReadyAsync(TimeSpan)");
        var result = await (Task<bool>)m!.Invoke(new NullDeviceRuntime(), new object[] { TimeSpan.FromMilliseconds(50) })!;
        Assert.False(result);
    }
}

// T641 companion class in the same file (manifest ALLOWED_ADDITIONS 5): both filters must match.
[Collection("AppBootstrapStatics")]
public sealed class ColdStartLoadingBoxTests : IDisposable
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private readonly List<string> _suffixes = new();
    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        foreach (var s in _suffixes)
        {
            using var c = new SingleInstance(@"Local\OpenTURZX.SingleInstance" + s, SingleInstance.BuildPipeName() + s);
            c.Send("EXIT");
        }
        foreach (var d in _dirs)
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch (IOException) { }
    }

    private sealed class FakeTray : ITrayHost { public void Start() { } public void Remove() { } }

    private sealed class NoWindow : IMainWindowHost
    {
        public void Show() { }
        public void Hide() { }
    }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }

    private string NewSuffix() { var s = "." + Guid.NewGuid().ToString("N"); _suffixes.Add(s); return s; }
    private string NewDir() { var d = Path.Combine(Path.GetTempPath(), "ot-t341b-" + Guid.NewGuid().ToString("N")); _dirs.Add(d); return d; }

    // Fast fake: ready before Run reaches the wait -> callback fires exactly once (no double invoke).
    [Fact]
    public void Run_FastReadyGate_FiresExactlyOnce()
    {
        var seam = typeof(BootstrapOverrides).GetProperty("SensorReadyGateFactory", All)
            ?? throw new Xunit.Sdk.XunitException("seam missing: BootstrapOverrides.SensorReadyGateFactory");
        var changed = typeof(AppBootstrap).GetProperty("SensorReadyChanged", All)
            ?? throw new Xunit.Sdk.XunitException("seam missing: AppBootstrap.SensorReadyChanged");
        var suffix = NewSuffix();
        int fired = 0;
        var o = new BootstrapOverrides
        {
            InstanceSuffix = suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => new NoWindow(),
            DeviceRuntimeFactory = _ => new FakeDevice(),
        };
        seam.SetValue(o, (Func<IDeviceRuntime, Func<Task<bool>>?>)(_ => () => { fired++; return Task.FromResult(true); }));
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, o));
        Thread.Sleep(300);
        Assert.Equal(1, fired);
        Assert.Null(changed.GetValue(null)); // no leaked subscription state between runs
    }

    // Timeout <= 0: treated as "already checked once", no infinite wait.
    [Fact]
    public void Run_NonPositiveTimeout_NoInfiniteWait()
    {
        var seam = typeof(BootstrapOverrides).GetProperty("SensorReadyGateFactory", All)
            ?? throw new Xunit.Sdk.XunitException("seam missing: BootstrapOverrides.SensorReadyGateFactory");
        var suffix = NewSuffix();
        var o = new BootstrapOverrides
        {
            InstanceSuffix = suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => new NoWindow(),
            DeviceRuntimeFactory = _ => new FakeDevice(),
        };
        seam.SetValue(o, (Func<IDeviceRuntime, Func<Task<bool>>?>)(_ => () => Task.FromResult(false)));
        var code = AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, o);
        Assert.Equal(0, code);
    }
}

// T658: production sensor gate drives MainWindowHost's loading flag (window is created lazily in Show).
[Collection("Views")]
public sealed class ColdStartLoadingBoxWiringTests : IDisposable
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t658-" + Guid.NewGuid().ToString("N"));
    private readonly string _suffix = "." + Guid.NewGuid().ToString("N");

    public ColdStartLoadingBoxWiringTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"schemaVersion":1}""");
    }

    public void Dispose()
    {
        using (var c = new SingleInstance(@"Local\OpenTURZX.SingleInstance" + _suffix, SingleInstance.BuildPipeName() + _suffix))
            c.Send("EXIT");
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private MainWindowHost NewHost() => new(_dir, "en", noActivate: true);

    private static void SetSensorLoading(MainWindowHost host, bool loading)
    {
        var m = typeof(MainWindowHost).GetMethod("SetSensorLoading", All);
        Assert.True(m is not null, "seam missing: MainWindowHost.SetSensorLoading(bool)");
        m!.Invoke(host, new object[] { loading });
    }

    private static Visibility Box(UiSession ui, MainWindowHost host) => ui.Invoke(() =>
    {
        var window = (Window)typeof(MainWindowHost).GetField("_window", All)!.GetValue(host)!;
        window.UpdateLayout();
        var box = Find((DependencyObject)window.Content);
        Assert.True(box is not null, "missing AutomationId Shell.Loading");
        return box!.Visibility;
    });

    private static FrameworkElement? Find(DependencyObject node)
    {
        if (node is FrameworkElement e && AutomationProperties.GetAutomationId(e) == "Shell.Loading") return e;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (Find(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        return null;
    }

    [Fact]
    public void Pending_gate_shows_the_box_after_hide_and_show_and_ready_collapses_it()
    {
        using var ui = UiSession.OnApplicationThread(); // production has an Application: UiThread.Run dispatches
        var host = NewHost();
        SetSensorLoading(host, true);
        ui.Invoke(() => { host.Show(); return true; });
        Assert.Equal(Visibility.Visible, Box(ui, host));
        ui.Invoke(() => { host.Hide(); host.Show(); return true; });
        Assert.Equal(Visibility.Visible, Box(ui, host));
        SetSensorLoading(host, false);
        Assert.Equal(Visibility.Collapsed, Box(ui, host));
    }

    [Fact]
    public void Ready_before_the_window_exists_never_shows_the_box()
    {
        using var ui = UiSession.OnApplicationThread(); // production has an Application: UiThread.Run dispatches
        var host = NewHost();
        SetSensorLoading(host, true);
        SetSensorLoading(host, false);
        ui.Invoke(() => { host.Show(); return true; });
        Assert.Equal(Visibility.Collapsed, Box(ui, host));
    }

    private static IEnumerable<FrameworkElement> Tree(DependencyObject node)
    {
        if (node is FrameworkElement e) yield return e;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var c in Tree(VisualTreeHelper.GetChild(node, i))) yield return c;
    }

    // T661: the box blocks the mouse only; covered controls must also be out of keyboard reach.
    [Fact]
    public void Loading_box_keeps_keyboard_focus_off_covered_controls_but_not_off_window_buttons()
    {
        using var ui = UiSession.OnApplicationThread();
        var host = NewHost();
        SetSensorLoading(host, true);
        ui.Invoke(() => { host.Show(); return true; });
        Assert.Equal(Visibility.Visible, Box(ui, host));

        (List<string> Reachable, Dictionary<string, bool> Enabled) Probe() => ui.Invoke(() =>
        {
            var window = (Window)typeof(MainWindowHost).GetField("_window", All)!.GetValue(host)!;
            window.UpdateLayout();
            var reachable = new List<string>();
            var enabled = new Dictionary<string, bool>();
            foreach (var e in Tree((DependencyObject)window.Content))
            {
                var id = AutomationProperties.GetAutomationId(e);
                if (id is "Win.Minimize" or "Win.Close" or "Dev.NotConnected.Link" or "Dev.NotConnected.Help")
                    enabled[id] = e.IsEnabled;
                if (e is System.Windows.Controls.Control { Focusable: true, IsEnabled: true, IsVisible: true })
                    reachable.Add(id.Length > 0 ? id : e.GetType().Name);
            }
            return (reachable, enabled);
        });

        var loading = Probe();
        Assert.Equal(new[] { "Win.Close", "Win.Minimize" }, loading.Reachable.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.False(loading.Enabled["Dev.NotConnected.Link"]);
        Assert.False(loading.Enabled["Dev.NotConnected.Help"]);

        SetSensorLoading(host, false);
        var ready = Probe();
        Assert.True(ready.Enabled["Dev.NotConnected.Link"]);
        Assert.True(ready.Enabled["Dev.NotConnected.Help"]);
        Assert.True(ready.Reachable.Count > 2, "covered controls stay blocked after loading");
    }

    private sealed class Clock : ITimeSource { public long MonotonicMs => Environment.TickCount64; }
    private sealed class IdleScheduler : IDeviceScheduler
    {
        private sealed class Nothing : IDisposable { public void Dispose() { } }
        public IDisposable Every(TimeSpan period, Action tick) => new Nothing();
    }
    private sealed class FakeTray : ITrayHost { public void Start() { } public void Remove() { } }

    // No provider and no device session: the composed runtime stays not-ready until the 10 s timeout.
    [Fact]
    public void Run_without_a_gate_factory_shows_the_box_until_the_ten_second_timeout()
    {
        using var ui = UiSession.OnApplicationThread(); // production has an Application: UiThread.Run dispatches
        var host = NewHost();
        var scheduler = new IdleScheduler();
        var runtime = new DeviceRuntime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException(), scheduler);
        var sessions = new DeviceSessionManager(runtime, _ => null, (_, _) => throw new InvalidOperationException(), scheduler, new Clock());
        var engine = new TelemetryEngine(new Clock(), new TaskReadScheduler(), Array.Empty<ITelemetryProvider>(), new TelemetryEngineOptions());
        using var composed = new ComposedDevices(runtime, sessions, engine);
        var o = new BootstrapOverrides
        {
            InstanceSuffix = _suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => host,
            DeviceComposer = _ => composed,
        };
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", _dir, "--no-activate" }, o));
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        ui.Invoke(() => { host.Show(); return true; });
        Assert.Equal(Visibility.Visible, Box(ui, host));
        while (Box(ui, host) == Visibility.Visible && elapsed.Elapsed < TimeSpan.FromSeconds(20)) Thread.Sleep(100);
        Assert.Equal(Visibility.Collapsed, Box(ui, host));
        Assert.True(elapsed.Elapsed >= TimeSpan.FromSeconds(9), "collapsed before the 10 s timeout: " + elapsed.Elapsed);
    }

    private sealed class LateCpuLoad : ITelemetryProvider
    {
        public volatile bool Ready;
        public string Id => "late-cpu";
        public IReadOnlyList<ProviderKey> Keys { get; } = new[] { new ProviderKey("cpu.load", 0) };
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public ProbeResult Probe() => new(true, "");
        public void Init() { }
        public object? Read(string key, string sub) => Ready ? 42.0 : TelemetryReadSignal.NotReady;
        public void Dispose() { }
    }

    // T662 (PM A-003/A-017): the box stays until sensors are ready, then goes before the 10 s timeout.
    [Fact]
    public void Box_stays_while_cpu_load_is_not_ready_and_collapses_once_it_is()
    {
        using var ui = UiSession.OnApplicationThread();
        var host = NewHost();
        var scheduler = new IdleScheduler();
        var runtime = new DeviceRuntime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException(), scheduler);
        var sessions = new DeviceSessionManager(runtime, _ => null, (_, _) => throw new InvalidOperationException(), scheduler, new Clock());
        var provider = new LateCpuLoad();
        var engine = new TelemetryEngine(new Clock(), new TaskReadScheduler(), new ITelemetryProvider[] { provider }, new TelemetryEngineOptions());
        using var composed = new ComposedDevices(runtime, sessions, engine);
        // No device session and an idle scheduler: the test stands in for the session demand and the host's engine tick.
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load") });
        var o = new BootstrapOverrides
        {
            InstanceSuffix = _suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => host,
            DeviceComposer = _ => composed,
        };
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", _dir, "--no-activate" }, o));
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        ui.Invoke(() => { host.Show(); return true; });

        while (elapsed.Elapsed < TimeSpan.FromSeconds(2)) { engine.Tick(); Thread.Sleep(100); }
        Assert.NotEqual(TelemetryStatus.Ok, engine.Get("cpu.load").Status);
        Assert.Equal(Visibility.Visible, Box(ui, host));

        provider.Ready = true;
        while (Box(ui, host) == Visibility.Visible && elapsed.Elapsed < TimeSpan.FromSeconds(9)) { engine.Tick(); Thread.Sleep(100); }
        Assert.Equal(TelemetryStatus.Ok, engine.Get("cpu.load").Status);
        Assert.Equal(Visibility.Collapsed, Box(ui, host));
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(9), "collapsed only at the timeout: " + elapsed.Elapsed);
    }
}
