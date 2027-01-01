// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenTurzx.Core.Fps;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S13 sec 4.5 / 5 / 7 RED: F14, F15, F16, F17, F18, F21.
// Fake factory, registry, liveness and clock with explicit times; no real ETW, no real processes.
public sealed class FpsSessionTests
{
    private const int OwnPid = 4242;

    private sealed class EarlyEndFactory : ITraceSessionFactory
    {
        public TraceProviderInfo Provider { get; } = new(false, true);
        public TraceStartResult Start(string name, bool safeMode)
        {
            SessionEnded?.Invoke(name);
            return TraceStartResult.Ok;
        }
        public void Stop(string name) { }
        public event Action<string>? SessionEnded;
        public event Action<long>? EventsLost { add { } remove { } }
    }

    private sealed class QuietSeams : ITraceSessionRegistry, IProcessAlive, IFpsClock
    {
        public IReadOnlyList<string> ActiveSessionNames() => Array.Empty<string>();
        public void Stop(string name) { }
        public bool IsAlive(int pid) => true;
        public long NowMs => 1000;
    }

    [Fact]
    public void T1304_SessionEndingDuringStart_IsNotReportedAsRunning()
    {
        var seams = new QuietSeams();
        var controller = new FpsSessionController(new EarlyEndFactory(), seams, seams, seams, 100);
        controller.SetDemand(true);

        controller.Tick();

        Assert.False(controller.IsRunning);
        Assert.Equal(FpsSessionStatus.SessionError, controller.Status);
    }

    private sealed class FakeClock : IFpsClock
    {
        public long NowMs { get; set; }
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

        public void Stop(string name) => Stops.Add(name);

        public event Action<string>? SessionEnded;

        public event Action<long>? EventsLost { add { } remove { } }

        // Simulates the trace provider ending a running session (killed externally).
        public void EndSession(string name) => SessionEnded?.Invoke(name);
    }

    private sealed class FakeRegistry : ITraceSessionRegistry
    {
        private readonly List<string> _names;

        public FakeRegistry(params string[] names)
        {
            _names = new List<string>(names);
        }

        public List<string> Stopped { get; } = new();

        public IReadOnlyList<string> ActiveSessionNames() => _names.ToArray();

        public void Stop(string name)
        {
            Stopped.Add(name);
            _names.Remove(name);
        }
    }

    private sealed class FakeAlive : IProcessAlive
    {
        private readonly HashSet<int> _alive;

        public FakeAlive(params int[] alive)
        {
            _alive = new HashSet<int>(alive);
        }

        public bool IsAlive(int pid) => _alive.Contains(pid);
    }

    private static FpsSessionController Make(FakeFactory factory, FakeClock clock, FakeRegistry? registry = null, FakeAlive? alive = null)
        => new(factory, registry ?? new FakeRegistry(), alive ?? new FakeAlive(), clock, OwnPid);

    [Fact]
    public void F14_NoAdmin_AccessDenied_reports_needs_admin_and_retries_no_sooner_than_30s()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Result = TraceStartResult.AccessDenied };
        var controller = Make(factory, clock);

        controller.SetDemand(true);
        controller.Tick();

        Assert.Single(factory.Starts);
        Assert.Equal(FpsSessionStatus.NeedsAdmin, controller.Status);
        Assert.False(controller.IsRunning);

        clock.NowMs = 29_999;
        controller.Tick();
        Assert.Single(factory.Starts);

        clock.NowMs = 30_000;
        controller.Tick();
        Assert.Equal(2, factory.Starts.Count);
    }

    [Fact]
    public void F15_Cleanup_stops_only_own_prefix_sessions_whose_owner_pid_is_dead()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory();
        var registry = new FakeRegistry("OpenTURZX-FPS-111-aaaa", "OpenTURZX-FPS-222-bbbb", "OtherTool-1");
        var alive = new FakeAlive(222);
        var controller = Make(factory, clock, registry, alive);

        controller.SetDemand(true);
        controller.Tick();

        Assert.Equal(new[] { "OpenTURZX-FPS-111-aaaa" }, registry.Stopped);
        Assert.DoesNotContain("OpenTURZX-FPS-222-bbbb", registry.Stopped);
        Assert.DoesNotContain("OtherTool-1", registry.Stopped);
        Assert.Single(factory.Starts);
    }

    [Fact]
    public void F16_Session_names_are_unique_across_starts_and_carry_the_prefix()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory();
        var controller = Make(factory, clock);

        controller.SetDemand(true);
        controller.Tick();

        controller.SetDemand(false);
        clock.NowMs = 10_000;
        controller.Tick();

        clock.NowMs = 11_000;
        controller.SetDemand(true);
        controller.Tick();

        Assert.Equal(2, factory.Starts.Count);
        var first = factory.Starts[0].Name;
        var second = factory.Starts[1].Name;
        Assert.NotEqual(first, second);
        var pattern = "^OpenTURZX-FPS-" + OwnPid + "-[0-9a-f]{8}$";
        Assert.True(Regex.IsMatch(first, pattern), "first name: " + first);
        Assert.True(Regex.IsMatch(second, pattern), "second name: " + second);
    }

    [Fact]
    public void F17_Buffer_loss_sets_events_lost_and_four_losses_in_60s_stop_the_session_for_30s()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory();
        var controller = Make(factory, clock);

        controller.SetDemand(true);
        controller.Tick();
        Assert.Single(factory.Starts);

        clock.NowMs = 1_000;
        controller.ReportEventsLost(1);
        Assert.Equal(FpsSessionStatus.EventsLost, controller.Status);

        clock.NowMs = 2_000;
        controller.ReportEventsLost(1);
        clock.NowMs = 3_000;
        controller.ReportEventsLost(1);
        Assert.Empty(factory.Stops);

        clock.NowMs = 4_000;
        controller.ReportEventsLost(1);
        Assert.Single(factory.Stops);
        Assert.Equal(factory.Starts[0].Name, factory.Stops[0]);

        clock.NowMs = 33_999;
        controller.Tick();
        Assert.Single(factory.Starts);

        clock.NowMs = 34_000;
        controller.Tick();
        Assert.Equal(2, factory.Starts.Count);
    }

    [Fact]
    public void F18_Safe_mode_provider_has_requires_ring0_false_and_session_starts_with_safe_mode_on()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory { Provider = new TraceProviderInfo(RequiresRing0: false, SafeModeLoaded: true) };
        var controller = Make(factory, clock);

        controller.SetDemand(true);
        controller.Tick();

        Assert.Single(factory.Starts);
        Assert.True(factory.Starts[0].SafeMode);
        Assert.NotNull(controller.Provider);
        Assert.False(controller.Provider!.RequiresRing0);
        Assert.True(controller.Provider.SafeModeLoaded);
    }

    [Fact]
    public void F21_Demand_starts_the_session_and_removal_stops_it_after_10s()
    {
        var clock = new FakeClock();
        var factory = new FakeFactory();
        var controller = Make(factory, clock);

        controller.SetDemand(false);
        controller.Tick();
        Assert.Empty(factory.Starts);

        clock.NowMs = 1_000;
        controller.SetDemand(true);
        controller.Tick();
        Assert.Single(factory.Starts);
        Assert.True(controller.IsRunning);

        clock.NowMs = 5_000;
        controller.SetDemand(false);

        clock.NowMs = 14_999;
        controller.Tick();
        Assert.Empty(factory.Stops);
        Assert.True(controller.IsRunning);

        clock.NowMs = 15_000;
        controller.Tick();
        Assert.Single(factory.Stops);
        Assert.False(controller.IsRunning);
    }

    // S13 review Minor #6 / sec 5: unexpected end of the running session -> SessionError; restart no sooner than 30 s while demand persists.
    [Fact]
    public void Session_ended_unexpectedly_sets_SessionError_and_restarts_no_sooner_than_30s()
    {
        var clock = new FakeClock { NowMs = 0 };
        var factory = new FakeFactory();
        var controller = Make(factory, clock);
        controller.SetDemand(true);
        controller.Tick();
        Assert.Single(factory.Starts);
        string name = factory.Starts[0].Name;

        clock.NowMs = 5_000;
        factory.EndSession(name);
        Assert.Equal(FpsSessionStatus.SessionError, controller.Status);
        Assert.False(controller.IsRunning);

        clock.NowMs = 10_000;
        controller.Tick();
        Assert.Single(factory.Starts);

        clock.NowMs = 34_999;
        controller.Tick();
        Assert.Single(factory.Starts);

        clock.NowMs = 35_000;
        controller.Tick();
        Assert.Equal(2, factory.Starts.Count);
        Assert.Equal(FpsSessionStatus.Ok, controller.Status);
    }
}
