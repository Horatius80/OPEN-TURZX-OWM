// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S16 UR10 device exclusivity, slice 0 (S16-00-1..4). RED: exercised against the existing DeviceRuntime API only.
// Gap: no foreign-owner probe seam exists (UR10 a, process check before open). Cases use the port-open
// access-denied signal (UR10 b) as the owner signal. A pre-open probe cannot be injected until the seam exists.
// State: "in use by another app" is DeviceRuntimeState.Busy (CEO R0, no new InUseByOther state).
public class DeviceExclusivityTests
{
    private static readonly TimeSpan Recheck = TimeSpan.FromSeconds(10);

    private static DeviceCandidate Cand() =>
        new(TransportChoice.Wch, 0x1234, 0x5678, "SN-S16", @"\\?\usb#vid_1234&pid_5678#SN-S16");

    private static DeviceRuntimeState StateOf(DeviceRuntime rt)
    {
        DeviceRuntimeEntry entry = Assert.Single(rt.Devices);
        return entry.State;
    }

    private static DeviceRuntime NewRuntime(OwnedLink link, ManualScheduler sched) =>
        new(() => new[] { Cand() }, _ => link, sched);

    // Fake scheduler: Advance runs every due tick in due-time order (same contract as DeviceRuntimeTests).
    private sealed class ManualScheduler : IDeviceScheduler
    {
        private sealed class Job
        {
            public TimeSpan Period;
            public TimeSpan Due;
            public Action Tick = () => { };
            public bool Cancelled;
        }

        private readonly List<Job> _jobs = new();
        public TimeSpan Now { get; private set; } = TimeSpan.Zero;

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var job = new Job { Period = period, Due = Now + period, Tick = tick };
            _jobs.Add(job);
            return new Handle(() => job.Cancelled = true);
        }

        public void Advance(TimeSpan by)
        {
            TimeSpan end = Now + by;
            while (true)
            {
                Job? next = _jobs.Where(j => !j.Cancelled && j.Due <= end).OrderBy(j => j.Due).FirstOrDefault();
                if (next is null) break;
                Now = next.Due;
                next.Due += next.Period;
                next.Tick();
            }
            Now = end;
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _cancel;
            public Handle(Action cancel) => _cancel = cancel;
            public void Dispose() => _cancel();
        }
    }

    // Fake link. While foreignOwner() is true, Open fails with access-denied (another program holds the port).
    private sealed class OwnedLink : IDeviceLink
    {
        private readonly Func<bool> _foreignOwner;
        public OwnedLink(Func<bool> foreignOwner) => _foreignOwner = foreignOwner;

        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public int OpenCalls { get; private set; }
        public int WriteCalls { get; private set; }
        public int CloseCalls { get; private set; }
        public int PowerOffCalls { get; private set; }
        public int ZeroBrightnessCalls { get; private set; }

        public bool Open()
        {
            OpenCalls++;
            if (_foreignOwner()) throw new UnauthorizedAccessException("Access to the port is denied.");
            return true;
        }

        public void Close() { CloseCalls++; }
        public bool SetBrightness(int percent) { WriteCalls++; if (percent == 0) ZeroBrightnessCalls++; return true; }
        public bool SetRotation(int degrees) { WriteCalls++; return true; }
        public bool PowerOff() { WriteCalls++; PowerOffCalls++; return true; }
        public bool Wake() { WriteCalls++; return true; }
        public bool Send(FrameDecisionKind kind, byte[] payload) { WriteCalls++; return true; }
    }

    // S16-00-1: foreign owner present -> no Write, no Open after the owner is detected, state Busy.
    [Fact]
    public void S16_00_1_ForeignOwnerPresent_NoWriteAndNoReopenWithinRecheck()
    {
        var sched = new ManualScheduler();
        var link = new OwnedLink(() => true);
        DeviceRuntime rt = NewRuntime(link, sched);

        rt.StartDiscovery();
        int opensAfterDetection = link.OpenCalls;
        sched.Advance(TimeSpan.FromSeconds(9));

        Assert.Equal(opensAfterDetection, link.OpenCalls);
        Assert.Equal(0, link.WriteCalls);
        Assert.Equal(DeviceRuntimeState.Busy, StateOf(rt));
    }

    // S16-00-2: owner exits -> link opens within one recheck tick (10 s).
    [Fact]
    public void S16_00_2_OwnerExits_LinkOpensWithinOneRecheckTick()
    {
        var sched = new ManualScheduler();
        bool owned = true;
        var link = new OwnedLink(() => owned);
        DeviceRuntime rt = NewRuntime(link, sched);

        rt.StartDiscovery();
        sched.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(DeviceRuntimeState.Busy, StateOf(rt));

        owned = false;
        sched.Advance(Recheck);

        Assert.Equal(DeviceRuntimeState.Connected, StateOf(rt));
        Assert.True(link.OpenCalls >= 2, $"expected a successful reopen after owner exit, Open calls={link.OpenCalls}");
    }

    // S16-00-3: no retry storm. At most one probe (Open) per 10 s recheck interval while owned.
    [Fact]
    public void S16_00_3_NoRetryStorm_AtMostOneProbePerRecheckInterval()
    {
        var sched = new ManualScheduler();
        var link = new OwnedLink(() => true);
        DeviceRuntime rt = NewRuntime(link, sched);

        rt.StartDiscovery();
        int afterStart = link.OpenCalls;
        sched.Advance(TimeSpan.FromSeconds(60));
        int probes = link.OpenCalls - afterStart;

        // 60 s window at one probe per 10 s = at most 6.
        Assert.True(probes <= 6, $"retry storm: {probes} probes in 60 s, limit is 1 per 10 s recheck");
        Assert.Equal(0, link.WriteCalls);
    }

    // S16-00-4: port open fails access-denied -> Busy, backoff, no rapid retries (default options).
    [Fact]
    public void S16_00_4_AccessDeniedOnOpen_MappedToBusyWithBackoff()
    {
        var sched = new ManualScheduler();
        var link = new OwnedLink(() => true);
        DeviceRuntime rt = NewRuntime(link, sched);

        rt.StartDiscovery();
        Assert.Equal(DeviceRuntimeState.Busy, StateOf(rt));

        int afterStart = link.OpenCalls;
        sched.Advance(TimeSpan.FromSeconds(30));
        int probes = link.OpenCalls - afterStart;

        // 30 s window at one probe per 10 s = at most 3.
        Assert.True(probes <= 3, $"access-denied retried {probes} times in 30 s, expected backoff to one per 10 s");
        Assert.Equal(0, link.WriteCalls);
    }

    // Fake foreign-owner probe (UR10 a). Owned = panel held by another program (TURZX.exe or other OpenTURZX).
    private sealed class FakeProbe : IForeignOwnerProbe
    {
        public bool Owned;
        public int Calls;
        public bool IsPanelOwnedByOther() { Calls++; return Owned; }
    }

    private static DeviceCandidate SecondCand() =>
        new(TransportChoice.Wch, 0x1234, 0x5679, "SN-S16-B", @"\\?\usb#vid_1234&pid_5679#SN-S16-B");

    private static DeviceRuntime NewRuntimeWithProbe(OwnedLink link, ManualScheduler sched, IForeignOwnerProbe probe, IReadOnlyList<DeviceCandidate> cands) =>
        new(() => cands, _ => link, sched, new DeviceRuntimeOptions { ForeignOwnerProbe = probe });

    // S16-00-5: probe reports foreign owner -> zero Open, zero Write, every candidate Busy.
    // The port itself is free here, so only the probe can explain a refusal to open.
    [Fact]
    public void S16_00_5_ProbeOwned_ZeroOpenZeroWriteAndBusyForEveryCandidate()
    {
        var sched = new ManualScheduler();
        var link = new OwnedLink(() => false);
        var probe = new FakeProbe { Owned = true };
        DeviceRuntime rt = NewRuntimeWithProbe(link, sched, probe, new[] { Cand(), SecondCand() });

        rt.StartDiscovery();
        sched.Advance(TimeSpan.FromSeconds(30));

        Assert.True(probe.Calls > 0, "foreign-owner probe was never consulted");
        Assert.Equal(0, link.OpenCalls);
        Assert.Equal(0, link.WriteCalls);
        Assert.Equal(2, rt.Devices.Count());
        foreach (DeviceRuntimeEntry entry in rt.Devices)
            Assert.Equal(DeviceRuntimeState.Busy, entry.State);
    }

    // S16-00-6: probe true then false -> link opens within one busy recheck (10 s), state Connected.
    [Fact]
    public void S16_00_6_ProbeClears_LinkOpensWithinOneBusyRecheck()
    {
        var sched = new ManualScheduler();
        var link = new OwnedLink(() => false);
        var probe = new FakeProbe { Owned = true };
        DeviceRuntime rt = NewRuntimeWithProbe(link, sched, probe, new[] { Cand() });

        rt.StartDiscovery();
        sched.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(DeviceRuntimeState.Busy, StateOf(rt));
        Assert.Equal(0, link.OpenCalls);

        probe.Owned = false;
        sched.Advance(Recheck);

        Assert.Equal(DeviceRuntimeState.Connected, StateOf(rt));
        Assert.True(link.OpenCalls >= 1, $"expected Open after probe cleared, Open calls={link.OpenCalls}");
    }

    // S16-00-7: no probe storm. Probe is re-evaluated at most once per 10 s busy recheck interval.
    [Fact]
    public void S16_00_7_ProbeEvaluatedAtMostOncePerRecheckInterval()
    {
        var sched = new ManualScheduler();
        var link = new OwnedLink(() => false);
        var probe = new FakeProbe { Owned = true };
        DeviceRuntime rt = NewRuntimeWithProbe(link, sched, probe, new[] { Cand() });

        rt.StartDiscovery();
        int afterStart = probe.Calls;
        sched.Advance(TimeSpan.FromSeconds(60));
        int evaluations = probe.Calls - afterStart;

        Assert.True(evaluations >= 1, "probe never re-evaluated while Busy (recheck not wired to probe)");
        // 60 s window at one evaluation per 10 s = at most 6.
        Assert.True(evaluations <= 6, $"probe storm: {evaluations} evaluations in 60 s, limit is 1 per 10 s");
        Assert.Equal(0, link.OpenCalls);
    }

    // S16-00-8: probe turns true while Connected -> link closed, no power-off or brightness-0 writes, state Busy.
    // We must not send exit commands into another app's session.
    [Fact]
    public void S16_00_8_ProbeTrueWhileConnected_ClosesWithoutPowerOffOrBrightnessZero()
    {
        var sched = new ManualScheduler();
        var link = new OwnedLink(() => false);
        var probe = new FakeProbe { Owned = false };
        DeviceRuntime rt = NewRuntimeWithProbe(link, sched, probe, new[] { Cand() });

        rt.StartDiscovery();
        Assert.Equal(DeviceRuntimeState.Connected, StateOf(rt));
        int writesBeforeOwner = link.WriteCalls;

        probe.Owned = true;
        sched.Advance(Recheck);

        Assert.Equal(DeviceRuntimeState.Busy, StateOf(rt));
        Assert.True(link.CloseCalls >= 1, "link was not closed after foreign owner appeared");
        Assert.Equal(writesBeforeOwner, link.WriteCalls);
        Assert.Equal(0, link.PowerOffCalls);
        Assert.Equal(0, link.ZeroBrightnessCalls);
    }
}
