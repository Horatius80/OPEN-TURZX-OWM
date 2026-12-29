// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S08 sec 2.2.1 HLP-T12 (+ HLP1, HLP8) HLP-I4b RED: FpsSourceSelector = in-process EtwFpsSource first, helper fallback on needs-admin.
// Fakes are private to this file: no UAC, no real ETW, no elevated process, headless.
public sealed class FpsSourceSelectorTests
{
    private const int OwnPid = 4242;

    private enum LinkOutcome { Granted, Declined, Unavailable }

    private sealed class FakeClock : IFpsClock
    {
        public long NowMs { get; set; }
    }

    private sealed class FakeFactory : ITraceSessionFactory
    {
        public TraceProviderInfo Provider { get; } = new(RequiresRing0: false, SafeModeLoaded: true);

        public TraceStartResult Result { get; set; } = TraceStartResult.Ok;

        public List<string> Starts { get; } = new();

        public TraceStartResult Start(string name, bool safeMode)
        {
            Starts.Add(name);
            return Result;
        }

        public void Stop(string name)
        {
        }

        public event Action<string>? SessionEnded { add { } remove { } }

        public event Action<long>? EventsLost { add { } remove { } }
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
        public string? ExeName(int pid) => null;

        public bool IsAlive(int pid) => false;
    }

    private sealed class FakeForeground : IForegroundInfo
    {
        public int ForegroundPid { get; set; }

        public double WindowAreaFractionOfMonitor { get; set; } = 1.0;

        public bool IsFullscreen { get; set; } = true;
    }

    private sealed record FixedSource(FpsSample Current) : IFpsSource;

    // Models ElevatedHelperLauncher: Granted -> Connected; Declined (1223) keeps state; Unavailable -> HelperUnavailable.
    private sealed class FakeHelperLink : IFpsHelperLink
    {
        private readonly FpsSample _helperSample;

        public FakeHelperLink(FpsSample helperSample)
        {
            _helperSample = helperSample;
        }

        public LinkOutcome NextOutcome { get; set; } = LinkOutcome.Granted;

        public int LaunchCount { get; private set; }

        public HelperLinkState State { get; private set; } = HelperLinkState.Disconnected;

        public IFpsSource? Source => State == HelperLinkState.Connected ? new FixedSource(_helperSample) : null;

        public bool RequestLaunch()
        {
            LaunchCount++;
            switch (NextOutcome)
            {
                case LinkOutcome.Granted:
                    State = HelperLinkState.Connected;
                    return true;
                case LinkOutcome.Declined:
                    return false;
                default:
                    State = HelperLinkState.HelperUnavailable;
                    return false;
            }
        }
    }

    // RED fake (HLP-I4b, S08 sec 2.2.1 HLP1/HLP7): RequestLaunch blocks until released; waits are bounded so a hang cannot wedge the run.
    private sealed class BlockingHelperLink : IFpsHelperLink
    {
        private readonly FpsSample _helperSample;
        private readonly ManualResetEventSlim _entered = new(false);
        private readonly ManualResetEventSlim _release = new(false);
        private readonly ManualResetEventSlim _done = new(false);
        private int _launchCount;

        public BlockingHelperLink(FpsSample helperSample)
        {
            _helperSample = helperSample;
        }

        public int LaunchCount => Volatile.Read(ref _launchCount);

        public HelperLinkState State { get; private set; } = HelperLinkState.Disconnected;

        public IFpsSource? Source => State == HelperLinkState.Connected ? new FixedSource(_helperSample) : null;

        public bool WaitEntered() => _entered.Wait(TimeSpan.FromSeconds(5));

        public bool WaitDone() => _done.Wait(TimeSpan.FromSeconds(5));

        public void Release() => _release.Set();

        public bool RequestLaunch()
        {
            Interlocked.Increment(ref _launchCount);
            _entered.Set();
            _release.Wait(TimeSpan.FromSeconds(5));
            State = HelperLinkState.Connected;
            _done.Set();
            return true;
        }
    }

    [Fact]
    public async Task Tick_WhileLaunchPending_ReturnsWithin100Ms()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        using var inProcess = NewInProcess(factory, clock);
        var link = new BlockingHelperLink(Sample(60, "helper-game.exe"));
        var selector = new FpsSourceSelector(inProcess, link, () => "auto", work => Task.Run(work));

        selector.SetDemand(true);
        var tick = Task.Run(() => selector.Tick());
        try
        {
            Assert.True(await Task.WhenAny(tick, Task.Delay(100)) == tick, "Tick blocked on RequestLaunch; launch must run off-tick");
        }
        finally
        {
            link.Release();
            await Task.WhenAny(tick, Task.Delay(5000));
        }
    }

    [Fact]
    public async Task Tick_SecondWhileLaunchPending_DoesNotStartSecondLaunch()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        using var inProcess = NewInProcess(factory, clock);
        var link = new BlockingHelperLink(Sample(60, "helper-game.exe"));
        var captured = new List<Func<Task>>();
        var selector = new FpsSourceSelector(inProcess, link, () => "auto", work =>
        {
            captured.Add(work);
            return Task.CompletedTask;
        });

        selector.SetDemand(true);
        selector.Tick();
        Assert.Single(captured);
        Assert.Equal(0, link.LaunchCount);

        selector.Tick();
        Assert.Single(captured);
        Assert.Equal(0, link.LaunchCount);

        var launch = Task.Run(captured[0]);
        try
        {
            Assert.True(link.WaitEntered());
            Assert.Equal(1, link.LaunchCount);
        }
        finally
        {
            link.Release();
            Assert.True(await Task.WhenAny(launch, Task.Delay(5000)) == launch, "launch work did not complete after Release");
        }
    }

    [Fact]
    public async Task Tick_AfterLaunchReleased_SwitchesToHelperSource()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        using var inProcess = NewInProcess(factory, clock);
        var helperSample = Sample(60, "helper-game.exe");
        var link = new BlockingHelperLink(helperSample);
        var captured = new List<Func<Task>>();
        var selector = new FpsSourceSelector(inProcess, link, () => "auto", work =>
        {
            captured.Add(work);
            return Task.CompletedTask;
        });

        selector.SetDemand(true);
        selector.Tick();
        Assert.Single(captured);
        Assert.Equal(0, link.LaunchCount);

        var launch = Task.Run(captured[0]);
        try
        {
            Assert.True(link.WaitEntered());
            Assert.Equal(1, link.LaunchCount);
        }
        finally
        {
            link.Release();
            Assert.True(await Task.WhenAny(launch, Task.Delay(5000)) == launch, "launch work did not complete after Release");
        }

        Assert.True(link.WaitDone());
        selector.Tick();

        Assert.Equal(HelperLinkState.Connected, selector.HelperState);
        Assert.Equal(FpsSourceKind.Helper, selector.ActiveSource);
        Assert.Equal(helperSample, selector.Current);
    }

    private static FpsSample Sample(double fps, string target) =>
        new(EtwAvailable: true, SessionRunning: true, Mode: "auto", Target: target, Fps: fps, Low1: fps - 10.0, FrametimeMs: 1000.0 / fps);

    private static EtwFpsSource NewInProcess(FakeFactory factory, FakeClock clock)
    {
        var targets = new FpsTargetSelector(new FpsTargetOptions(OwnPid: OwnPid), new FakeProcesses(), new FakeForeground());
        var session = new FpsSessionController(factory, new FakeRegistry(), new FakeAlive(), clock, OwnPid);
        return new EtwFpsSource(new PresentPipeline(), targets, new FpsWindow(1000), session, clock);
    }

    [Fact]
    public void T12_InProcessSessionOk_ZeroLaunches_ValuesFromInProcess()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.Ok };
        using var inProcess = NewInProcess(factory, clock);
        var link = new FakeHelperLink(Sample(60, "helper-game.exe"));
        var selector = new FpsSourceSelector(inProcess, link, () => "auto");

        selector.SetDemand(true);
        selector.Tick();

        Assert.Single(factory.Starts);
        Assert.Equal(0, link.LaunchCount);
        Assert.Equal(FpsSourceKind.InProcess, selector.ActiveSource);
        Assert.Equal(inProcess.Current, selector.Current);
    }

    [Fact]
    public void NeedsAdmin_LaunchGranted_ValuesComeFromHelperClient()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        using var inProcess = NewInProcess(factory, clock);
        var helperSample = Sample(60, "helper-game.exe");
        var link = new FakeHelperLink(helperSample) { NextOutcome = LinkOutcome.Granted };
        var selector = new FpsSourceSelector(inProcess, link, () => "auto");

        selector.SetDemand(true);
        selector.Tick();

        Assert.Equal(1, link.LaunchCount);
        Assert.Equal(HelperLinkState.Connected, selector.HelperState);
        Assert.Equal(FpsSourceKind.Helper, selector.ActiveSource);
        Assert.Equal(helperSample, selector.Current);
    }

    [Fact]
    public void NeedsAdmin_DefaultInlineRunner_GrantVisibleOnSameTick_Deterministic()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        using var inProcess = NewInProcess(factory, clock);
        var helperSample = Sample(60, "helper-game.exe");
        var link = new FakeHelperLink(helperSample) { NextOutcome = LinkOutcome.Granted };
        var selector = new FpsSourceSelector(inProcess, link, () => "auto");

        selector.SetDemand(true);
        selector.Tick();

        Assert.Equal(1, link.LaunchCount);
        Assert.Equal(HelperLinkState.Connected, link.State);
        Assert.Equal(HelperLinkState.Connected, selector.HelperState);
        Assert.Equal(FpsSourceKind.Helper, selector.ActiveSource);
        Assert.Equal(helperSample, selector.Current);
    }

    [Fact]
    public void NeedsAdmin_DeclinedLaunch_StaysNeedsElevation_NoAutoRePrompt()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        using var inProcess = NewInProcess(factory, clock);
        var link = new FakeHelperLink(Sample(60, "helper-game.exe")) { NextOutcome = LinkOutcome.Declined };
        var selector = new FpsSourceSelector(inProcess, link, () => "auto");

        selector.SetDemand(true);
        selector.Tick();
        selector.Tick();
        selector.Tick();

        Assert.Equal(1, link.LaunchCount);
        Assert.Equal(FpsSessionStatus.NeedsAdmin, selector.Status);
        Assert.Equal(FpsSourceKind.None, selector.ActiveSource);
        Assert.Equal(HelperLinkState.Disconnected, selector.HelperState);
    }

    [Fact]
    public void HelperLinkUnavailable_ReportsHelperUnavailable_NotHelperSource()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        using var inProcess = NewInProcess(factory, clock);
        var link = new FakeHelperLink(Sample(60, "helper-game.exe")) { NextOutcome = LinkOutcome.Unavailable };
        var selector = new FpsSourceSelector(inProcess, link, () => "auto");

        selector.SetDemand(true);
        selector.Tick();

        Assert.Equal(1, link.LaunchCount);
        Assert.Equal(HelperLinkState.HelperUnavailable, selector.HelperState);
        Assert.NotEqual(FpsSourceKind.Helper, selector.ActiveSource);
    }

    [Fact]
    public void FpsModeOff_NoInProcessStart_NoLaunch_NoHelper()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        using var inProcess = NewInProcess(factory, clock);
        var link = new FakeHelperLink(Sample(60, "helper-game.exe"));
        var selector = new FpsSourceSelector(inProcess, link, () => "off");

        selector.SetDemand(true);
        selector.Tick();

        Assert.Equal(0, link.LaunchCount);
        Assert.Empty(factory.Starts);
        Assert.Equal(HelperLinkState.Disconnected, selector.HelperState);
        Assert.Equal(FpsSourceKind.None, selector.ActiveSource);
    }

    [Theory]
    [InlineData(TraceStartResult.Ok, FpsSourceKind.InProcess, 0)]
    [InlineData(TraceStartResult.AccessDenied, FpsSourceKind.Helper, 1)]
    public void Switching_NeverMixesSources_CurrentIsExactlyOneSource(TraceStartResult start, FpsSourceKind expected, int launches)
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = start };
        using var inProcess = NewInProcess(factory, clock);
        var helperSample = Sample(60, "helper-game.exe");
        var link = new FakeHelperLink(helperSample);
        var selector = new FpsSourceSelector(inProcess, link, () => "auto");

        selector.SetDemand(true);
        selector.Tick();
        selector.Tick();

        Assert.Equal(expected, selector.ActiveSource);
        Assert.Equal(launches, link.LaunchCount);
        var expectedSample = expected == FpsSourceKind.Helper ? helperSample : inProcess.Current;
        Assert.Equal(expectedSample, selector.Current);
    }
}
