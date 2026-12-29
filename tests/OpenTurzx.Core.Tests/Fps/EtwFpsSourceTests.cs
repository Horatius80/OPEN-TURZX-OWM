// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S13 sec 9 PL2 RED: EtwFpsSource composes IPresentSource + FpsTargetSelector + FpsWindow + FpsSessionController.
// Fakes are private to this file (the Fps session/target test fakes are private nested types), no real ETW, no real processes.
public sealed class EtwFpsSourceTests
{
    private const int OwnPid = 4242;
    private const int GamePid = 100;
    private const string GameExe = "game.exe";

    private sealed class FakeClock : IFpsClock
    {
        public long NowMs { get; set; }
    }

    private sealed class FakePresents : IPresentSource
    {
        private Action<PresentEvent>? _frame;

        public event Action<PresentEvent> Frame
        {
            add => _frame += value;
            remove => _frame -= value;
        }

        public int Subscribers => _frame?.GetInvocationList().Length ?? 0;

        public void Raise(PresentEvent e) => _frame?.Invoke(e);

        // Handler chain as it is at this instant: models an ETW dispatch already in flight before an unsubscribe.
        public Action<PresentEvent>? Snapshot() => _frame;
    }

    private sealed class FakeFactory : ITraceSessionFactory
    {
        public TraceProviderInfo Provider { get; set; } = new(RequiresRing0: false, SafeModeLoaded: true);

        public TraceStartResult Result { get; set; } = TraceStartResult.Ok;

        public List<(string Name, bool SafeMode)> Starts { get; } = new();

        public List<string> Stops { get; } = new();

        public TraceStartResult Start(string name, bool safeMode)
        {
            Starts.Add((name, safeMode));
            return Result;
        }

        public event Action<string>? SessionEnded { add { } remove { } }

        public event Action<long>? EventsLost { add { } remove { } }

        // Runs inside the stop call, on the thread that performs the stop (engine thread).
        public Action? OnStop { get; set; }

        public void Stop(string name)
        {
            Stops.Add(name);
            OnStop?.Invoke();
        }
    }

    private sealed class FakeRegistry : ITraceSessionRegistry
    {
        public IReadOnlyList<string> ActiveSessionNames() => Array.Empty<string>();

        public void Stop(string name)
        {
        }
    }

    private sealed class FakeAlive : IProcessAlive
    {
        public bool IsAlive(int pid) => true;
    }

    private sealed class FakeProcesses : IProcessInfo
    {
        private readonly Dictionary<int, string> _names = new();

        public FakeProcesses With(int pid, string name)
        {
            _names[pid] = name;
            return this;
        }

        public string? ExeName(int pid) => _names.TryGetValue(pid, out var n) ? n : null;

        public bool IsAlive(int pid) => _names.ContainsKey(pid);
    }

    private sealed class FakeForeground : IForegroundInfo
    {
        public int ForegroundPid { get; set; }

        public double WindowAreaFractionOfMonitor { get; set; } = 1.0;

        public bool IsFullscreen { get; set; } = true;
    }

    // S13 sec 7 F22 (cost budget, NON-GATING per spec: CI does not gate on this timing). May already pass; regression guard.
    // 144 FPS x 60 s of fake RawPresent Start/Stop through PresentPipeline -> EtwFpsSource; avg cost per event < 20 us.
    // The Stopwatch wraps only the replay loop.
    [Fact]
    public void F22_replay_144fps_60s_average_cost_per_event_under_20_microseconds()
    {
        const int Hz = 144;
        const int Seconds = 60;
        int frames = Hz * Seconds;
        var events = new List<RawPresent>(frames * 2);
        for (int i = 0; i < frames; i++)
        {
            double t = i * 1000.0 / Hz;
            events.Add(new RawPresent(PresentLayer.Dxgi, t, GamePid, 1, 1, RawPresentKind.Start));
            events.Add(new RawPresent(PresentLayer.Dxgi, t + 0.5, GamePid, 1, 1, RawPresentKind.Stop));
        }

        var clock = new FakeClock();
        var pipeline = new PresentPipeline();
        var procs = new FakeProcesses();
        procs.With(GamePid, GameExe);
        var selector = new FpsTargetSelector(new FpsTargetOptions(OwnPid: OwnPid), procs, new FakeForeground { ForegroundPid = GamePid });
        var session = new FpsSessionController(new FakeFactory(), new FakeRegistry(), new FakeAlive(), clock, OwnPid);
        using var source = new EtwFpsSource(pipeline, selector, new FpsWindow(1000), session, clock);
        source.SetDemand(true);
        source.Tick();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (RawPresent e in events)
        {
            pipeline.Push(e);
        }

        sw.Stop();
        double avgUs = sw.Elapsed.TotalMilliseconds * 1000.0 / events.Count;

        clock.NowMs = (long)(frames * 1000.0 / Hz);
        double? measured = source.Current.Fps;
        Assert.NotNull(measured);
        Assert.InRange(measured!.Value, 140.0, 148.0);
        // S13 F22 is non-gating on CI: strict budget only when OPENTURZX_PERF=1.
        Assert.True(avgUs < 200.0, $"average cost {avgUs:F2} us per event, sanity budget < 200 us");
        if (Environment.GetEnvironmentVariable("OPENTURZX_PERF") == "1")
        {
            Assert.True(avgUs < 20.0, $"average cost {avgUs:F2} us per event, budget < 20 us");
        }
    }

    private sealed class Rig
    {
        public Rig()
        {
            Clock = new FakeClock();
            Presents = new FakePresents();
            Factory = new FakeFactory();
            Procs = new FakeProcesses();
            Fg = new FakeForeground { ForegroundPid = GamePid };
            var selector = new FpsTargetSelector(new FpsTargetOptions(OwnPid: OwnPid), Procs, Fg);
            var window = new FpsWindow(1000);
            var session = new FpsSessionController(Factory, new FakeRegistry(), new FakeAlive(), Clock, OwnPid);
            Source = new EtwFpsSource(Presents, selector, window, session, Clock);
        }

        public FakeClock Clock { get; }

        public FakePresents Presents { get; }

        public FakeFactory Factory { get; }

        public FakeProcesses Procs { get; }

        public FakeForeground Fg { get; }

        public EtwFpsSource Source { get; }
    }

    // Raises presents at hz over [fromMs, toMs] inclusive with explicit timestamps; clock follows the frames.
    private static void Feed(Rig r, int pid, double fromMs, double toMs, double hz, string mode)
    {
        double step = 1000.0 / hz;
        for (double t = fromMs; t <= toMs + 1e-9; t += step)
        {
            r.Clock.NowMs = (long)Math.Floor(t);
            r.Presents.Raise(new PresentEvent(t, pid, 1, mode));
        }
    }

    [Fact]
    public void PL2_01_SessionStartAccessDenied_GivesEtwUnavailable_AllValuesNull_StatusNeedsAdmin()
    {
        var r = new Rig();
        r.Factory.Result = TraceStartResult.AccessDenied;

        r.Source.SetDemand(true);
        r.Source.Tick();

        FpsSample s = r.Source.Current;
        Assert.False(s.EtwAvailable);
        Assert.False(s.SessionRunning);
        Assert.Null(s.Fps);
        Assert.Null(s.Low1);
        Assert.Null(s.FrametimeMs);
        Assert.Null(s.Target);
        Assert.Null(s.Mode);
        Assert.Equal(FpsSessionStatus.NeedsAdmin, r.Source.Status);
    }

    [Fact]
    public void PL2_02_SessionRunningNoTarget_GivesFps0_LowAndFrametimeNull_TargetEmpty()
    {
        var r = new Rig();

        r.Source.SetDemand(true);
        r.Source.Tick();
        r.Clock.NowMs = 500;

        FpsSample s = r.Source.Current;
        Assert.True(s.EtwAvailable);
        Assert.True(s.SessionRunning);
        Assert.Equal<double?>(0.0, s.Fps);
        Assert.Null(s.Low1);
        Assert.Null(s.FrametimeMs);
        Assert.Equal(string.Empty, s.Target);
    }

    [Fact]
    public void PL2_03_SteadyPresent60Hz_GivesFps60_Frametime16Point7_TargetExeAndModeFromEvents()
    {
        var r = new Rig();
        r.Procs.With(GamePid, GameExe);
        r.Source.SetDemand(true);
        r.Source.Tick();

        Feed(r, GamePid, 0, 2000, 60, "flip");
        r.Clock.NowMs = 2000;

        FpsSample s = r.Source.Current;
        Assert.NotNull(s.Fps);
        Assert.InRange(s.Fps!.Value, 59.5, 60.5);
        Assert.NotNull(s.FrametimeMs);
        Assert.InRange(s.FrametimeMs!.Value, 16.5, 16.9);
        Assert.Equal(GameExe, s.Target, ignoreCase: true);
        Assert.Equal("flip", s.Mode);
    }

    [Fact]
    public void PL2_04_TargetSilentFor2Seconds_GivesFps0_FrametimeAndLowNull_TargetEmpty()
    {
        var r = new Rig();
        r.Procs.With(GamePid, GameExe);
        r.Source.SetDemand(true);
        r.Source.Tick();

        Feed(r, GamePid, 0, 2000, 60, "flip");
        r.Clock.NowMs = 4100;

        FpsSample s = r.Source.Current;
        Assert.Equal<double?>(0.0, s.Fps);
        Assert.Null(s.FrametimeMs);
        Assert.Null(s.Low1);
        Assert.Equal(string.Empty, s.Target);
    }

    [Fact]
    public void PL2_05_EventsLost_SetsStatusEventsLost_WindowInvalid_ValueNullAfterOneWindow()
    {
        var r = new Rig();
        r.Procs.With(GamePid, GameExe);
        r.Source.SetDemand(true);
        r.Source.Tick();

        Feed(r, GamePid, 0, 2000, 60, "flip");
        r.Clock.NowMs = 2000;
        Assert.NotNull(r.Source.Current.Fps);

        r.Source.ReportEventsLost(1);
        Assert.Equal(FpsSessionStatus.EventsLost, r.Source.Status);

        // No valid frames after the loss: one full window (1000 ms) later the invalid window must read null.
        r.Clock.NowMs = 3001;
        Assert.Null(r.Source.Current.Fps);
    }

    [Fact]
    public void PL2_06_EventsFromOwnPid_NeverSelectTarget()
    {
        var r = new Rig();
        r.Procs.With(OwnPid, "OpenTurzx.exe");
        r.Fg.ForegroundPid = OwnPid;
        r.Source.SetDemand(true);
        r.Source.Tick();

        Feed(r, OwnPid, 0, 2000, 60, "flip");
        r.Clock.NowMs = 2000;

        FpsSample s = r.Source.Current;
        Assert.Equal(string.Empty, s.Target);
        Assert.Equal<double?>(0.0, s.Fps);
    }

    [Fact]
    public void PL2_07_NoDemand_NoSessionStarted_DemandAdded_SessionStarted()
    {
        var r = new Rig();
        r.Procs.With(GamePid, GameExe);

        r.Clock.NowMs = 0;
        r.Source.Tick();
        r.Clock.NowMs = 5000;
        r.Source.Tick();
        Assert.Empty(r.Factory.Starts);
        Assert.False(r.Source.Current.SessionRunning);

        r.Source.SetDemand(true);
        r.Source.Tick();
        Assert.Single(r.Factory.Starts);
        Assert.StartsWith(FpsSessionController.Prefix, r.Factory.Starts[0].Name, StringComparison.Ordinal);
        Assert.True(r.Source.Current.SessionRunning);
    }

    [Fact]
    public void PL2_08_Dispose_UnsubscribesFromPresentSource_AndStopsSession()
    {
        var r = new Rig();
        r.Procs.With(GamePid, GameExe);
        r.Source.SetDemand(true);
        r.Source.Tick();
        Assert.Single(r.Factory.Starts);
        string name = r.Factory.Starts[0].Name;
        Assert.Equal(1, r.Presents.Subscribers);

        r.Source.Dispose();

        Assert.Equal(0, r.Presents.Subscribers);
        Assert.Contains(name, r.Factory.Stops);
    }

    // S13 review #1 RED: the stop path runs while the source lock is held (Dispose/Tick). An ETW frame that was already
    // dispatched must be able to return without waiting on that lock. Every wait below is bounded (500 ms / 5 s).
    private const int HandlerWaitMs = 500;
    private const int CleanupWaitMs = 5000;

    // Starts a thread that invokes a frame handler captured before the stop (the ETW thread in flight).
    private static Thread StartInFlightFrame(Action<PresentEvent> handler)
    {
        var t = new Thread(() => handler(new PresentEvent(1000, GamePid, 1, "flip"))) { IsBackground = true };
        t.Start();
        return t;
    }

    [Fact]
    public void S13_RED_01_Dispose_WithInFlightFrameDuringStop_HandlerReturnsWithoutWaitingOnSourceLock()
    {
        var r = new Rig();
        r.Procs.With(GamePid, GameExe);
        r.Source.SetDemand(true);
        r.Source.Tick();
        Assert.Single(r.Factory.Starts);
        string name = r.Factory.Starts[0].Name;
        Action<PresentEvent>? inFlight = r.Presents.Snapshot();
        Assert.NotNull(inFlight);

        Thread? etwThread = null;
        bool? handlerReturnedInTime = null;
        r.Factory.OnStop = () =>
        {
            etwThread = StartInFlightFrame(inFlight!);
            handlerReturnedInTime = etwThread.Join(HandlerWaitMs);
        };

        try
        {
            r.Source.Dispose();

            Assert.Contains(name, r.Factory.Stops);
            Assert.NotNull(handlerReturnedInTime);
            Assert.True(handlerReturnedInTime!.Value, "In-flight Frame handler did not return within 500 ms: stop blocked under the source lock.");
        }
        finally
        {
            etwThread?.Join(CleanupWaitMs);
        }
    }

    [Fact]
    public void S13_RED_02_DemandOffStopAfter10s_WithInFlightFrameDuringStop_HandlerReturnsWithoutWaitingOnSourceLock()
    {
        var r = new Rig();
        r.Procs.With(GamePid, GameExe);
        r.Source.SetDemand(true);
        r.Source.Tick();
        Assert.Single(r.Factory.Starts);
        string name = r.Factory.Starts[0].Name;
        Action<PresentEvent>? inFlight = r.Presents.Snapshot();
        Assert.NotNull(inFlight);

        Thread? etwThread = null;
        bool? handlerReturnedInTime = null;
        r.Factory.OnStop = () =>
        {
            etwThread = StartInFlightFrame(inFlight!);
            handlerReturnedInTime = etwThread.Join(HandlerWaitMs);
        };

        try
        {
            r.Source.SetDemand(false);
            r.Clock.NowMs = 10_000;
            r.Source.Tick();

            Assert.Contains(name, r.Factory.Stops);
            Assert.NotNull(handlerReturnedInTime);
            Assert.True(handlerReturnedInTime!.Value, "In-flight Frame handler did not return within 500 ms: demand-off stop blocked under the source lock.");
        }
        finally
        {
            etwThread?.Join(CleanupWaitMs);
        }
    }

    // S13 review #2 RED: after Dispose the source must stay inert; a late demand/tick must not start a new session.
    [Fact]
    public void S13_RED_03_AfterDispose_SetDemandAndTick_NeverCallFactoryStart()
    {
        var r = new Rig();
        r.Procs.With(GamePid, GameExe);
        r.Source.SetDemand(true);
        r.Source.Tick();
        Assert.Single(r.Factory.Starts);

        r.Source.Dispose();
        int startsAfterDispose = r.Factory.Starts.Count;

        r.Source.SetDemand(true);
        r.Source.Tick();

        Assert.Equal(startsAfterDispose, r.Factory.Starts.Count);
        Assert.False(r.Source.Current.SessionRunning);
    }

    // S13 sec 9 PL2 / sec 4.1-4.2: metrics are of the current target only. A target switch must not leave the old
    // target's frametimes in the low window (fps.low1 is the 10 s window; fps is the 1 s window).
    [Fact]
    public void PL2_09_TargetSwitch_LowWindowHoldsOnlyNewTargetFrametimes()
    {
        const int nextPid = 200;
        const string nextExe = "next.exe";
        var r = new Rig();
        r.Procs.With(GamePid, GameExe).With(nextPid, nextExe);
        r.Source.SetDemand(true);
        r.Source.Tick();

        // Target A (game.exe, foreground) at 30 Hz (33.3 ms) for 5 s; then A stops presenting and B takes the foreground.
        Feed(r, GamePid, 0, 5000, 30, "flip");
        r.Fg.ForegroundPid = nextPid;

        // Target B (next.exe) at 100 Hz (10 ms) from 5 s; assert 2 s after B's first frame.
        Feed(r, nextPid, 5000, 7000, 100, "flip");
        r.Clock.NowMs = 7000;

        FpsSample s = r.Source.Current;
        Assert.Equal(nextExe, s.Target, ignoreCase: true);
        Assert.NotNull(s.Fps);
        Assert.InRange(s.Fps!.Value, 99.0, 101.0);
        Assert.NotNull(s.Low1);
        Assert.InRange(s.Low1!.Value, 99.0, 101.0);
    }
}
