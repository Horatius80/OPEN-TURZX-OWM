// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S02 sec 3.2-3.4 + sec 5 T1-T6 (pacing). Fake clock + fake transport + fake source; no threads, no timers.
public class FramePacingTests
{
    private const int W = 4;
    private const int H = 2;
    private const int Step = 10;

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class FakeTransport : IFrameTransport
    {
        private readonly FakeClock _clock;

        public FakeTransport(FakeClock clock, int minPeriodMs)
        {
            _clock = clock;
            MinPeriodMs = minPeriodMs;
        }

        public int MinPeriodMs { get; }
        public long SendDurationMs { get; set; }
        public long BusyUntilMs { get; set; }
        public bool IsBusy => _clock.MonotonicMs < BusyUntilMs;
        public List<(long AtMs, FrameDecisionKind Kind)> Sent { get; } = new();
        public List<long> SendStartTimes => Sent.Select(s => s.AtMs).ToList();

        public void BeginSend(FrameDecisionKind kind, byte[] payload)
        {
            Sent.Add((_clock.MonotonicMs, kind));
            BusyUntilMs = _clock.MonotonicMs + SendDurationMs;
        }
    }

    private sealed class FakeSource : IFrameSource
    {
        private readonly FakeClock _clock;

        public FakeSource(FakeClock clock) => _clock = clock;

        public long RenderCostMs { get; set; }
        public int Renders { get; private set; }

        // Every render differs from the previous one, so every tick has a new frame to send.
        public Bgra32Image RenderNext()
        {
            Renders++;
            _clock.Advance(RenderCostMs);
            uint[] px = new uint[W * H];
            for (int i = 0; i < px.Length; i++) px[i] = 0xFF000000u | (uint)Renders;
            return new Bgra32Image(W, H, px);
        }
    }

    private static (FakeClock Clock, FakeTransport Tx, FakeSource Src, FramePipeline Pipe) Make(
        int refreshMs = 1000, int minPeriodMs = 0)
    {
        var clock = new FakeClock();
        var tx = new FakeTransport(clock, minPeriodMs);
        var src = new FakeSource(clock);
        var pipe = new FramePipeline(clock, tx, src, new FramePacingOptions(RefreshMs: refreshMs));
        return (clock, tx, src, pipe);
    }

    // Simulated scheduler loop: calls Tick() every Step ms of fake time up to and including endMs.
    private static void RunUntil(FakeClock clock, FramePipeline pipe, long endMs)
    {
        while (clock.MonotonicMs <= endMs)
        {
            pipe.Tick();
            clock.Advance(Step);
        }
    }

    private static void RunUntilTicks(FakeClock clock, FramePipeline pipe, int ticks)
    {
        for (int guard = 0; pipe.TickCount < ticks; guard++)
        {
            Assert.True(guard < 1_000_000, "TickCount never reached the target");
            pipe.Tick();
            clock.Advance(Step);
        }
    }

    // T1. Period 1000, send takes 100: ticks at 0, 1000, 2000.
    [Fact]
    public void T1_PeriodOf1000WithFastSendStartsSendsOnEachTick()
    {
        var (clock, tx, _, pipe) = Make(refreshMs: 1000);
        tx.SendDurationMs = 100;
        pipe.Connect();

        RunUntil(clock, pipe, 2999);

        Assert.Equal(1000, pipe.EffectivePeriodMs);
        Assert.Equal(new long[] { 0, 1000, 2000 }, tx.SendStartTimes);
    }

    // T2. Send takes 2500 at t=0: ticks at 1000 and 2000 start no send; one pending frame kept; next send at 3000.
    [Fact]
    public void T2_SlowSendSuppressesTicksAndNextSendStartsAtNextTickAfterBusyEnd()
    {
        var (clock, tx, _, pipe) = Make(refreshMs: 1000);
        tx.SendDurationMs = 2500;
        pipe.Connect();

        RunUntil(clock, pipe, 2000);

        Assert.Equal(new long[] { 0 }, tx.SendStartTimes);
        Assert.Equal(1, pipe.PendingCount);
        Assert.Equal(1, pipe.DroppedCount);

        RunUntil(clock, pipe, 3000);

        Assert.Equal(new long[] { 0, 3000 }, tx.SendStartTimes);
    }

    // T3. refreshMs 100 with transport min 250: effective period 250.
    [Fact]
    public void T3_EffectivePeriodIsTransportMinWhenRefreshIsSmaller()
    {
        var (clock, tx, _, pipe) = Make(refreshMs: 100, minPeriodMs: 250);
        pipe.Connect();

        RunUntil(clock, pipe, 999);

        Assert.Equal(250, pipe.EffectivePeriodMs);
        Assert.Equal(new long[] { 0, 250, 500, 750 }, tx.SendStartTimes);
    }

    // T4. First FULL after connect is never dropped, even when ticks fire while connect-time commands are in flight.
    [Fact]
    public void T4_FirstFullFrameAfterConnectIsNotDroppedWhenTickFiresDuringConnect()
    {
        var (clock, tx, _, pipe) = Make(refreshMs: 1000);
        tx.BusyUntilMs = 1500; // brightness/rotation commands still in flight
        pipe.Connect();

        RunUntil(clock, pipe, 2000);

        Assert.NotEmpty(tx.Sent);
        Assert.Equal(FrameDecisionKind.Full, tx.Sent[0].Kind);
        Assert.Equal(0, pipe.FullDroppedCount);
    }

    // T5. Pending slot holds at most one frame; a newer frame replaces the older and dropped increments.
    [Fact]
    public void T5_PendingSlotHoldsOneFrameAndNewerFrameReplacesOlder()
    {
        var (clock, tx, _, pipe) = Make(refreshMs: 1000);
        tx.SendDurationMs = 5000;
        pipe.Connect();

        int maxPending = 0;
        while (clock.MonotonicMs <= 4000)
        {
            pipe.Tick();
            maxPending = Math.Max(maxPending, pipe.PendingCount);
            clock.Advance(Step);
        }

        Assert.Equal(1, maxPending);
        Assert.Equal(1, pipe.PendingCount);
        Assert.Equal(3, pipe.DroppedCount); // 1000 replaced by 2000, 2000 by 3000, 3000 by 4000
        Assert.Equal(new long[] { 0 }, tx.SendStartTimes);
    }

    // T6. Five consecutive ticks over 50% of the period double the period; 30 in-budget ticks restore it.
    [Fact]
    public void T6_FiveOverBudgetTicksDoublePeriodAndThirtyInBudgetTicksRestore()
    {
        var (clock, _, src, pipe) = Make(refreshMs: 1000);
        src.RenderCostMs = 600; // 60% of 1000 ms, over the 50% budget
        pipe.Connect();

        RunUntilTicks(clock, pipe, 4);
        Assert.Equal(1000, pipe.EffectivePeriodMs);

        RunUntilTicks(clock, pipe, 5);
        Assert.Equal(2000, pipe.EffectivePeriodMs);

        src.RenderCostMs = 0; // in budget from here on
        RunUntilTicks(clock, pipe, 34);
        Assert.Equal(2000, pipe.EffectivePeriodMs);

        RunUntilTicks(clock, pipe, 35);
        Assert.Equal(1000, pipe.EffectivePeriodMs);
    }

    // T7. SetRefreshMs lowers period to 250 ms immediately (4 FPS) and resets backoff.
    [Fact]
    public void T7_SetRefreshMsUpdatesEffectivePeriodAndSendsAt250Ms()
    {
        var (clock, tx, _, pipe) = Make(refreshMs: 1000, minPeriodMs: 250);
        pipe.Connect();
        Assert.Equal(1000, pipe.EffectivePeriodMs);

        pipe.SetRefreshMs(250);
        Assert.Equal(250, pipe.EffectivePeriodMs);

        RunUntil(clock, pipe, 1000);
        Assert.Equal(new long[] { 0, 250, 500, 750, 1000 }, tx.SendStartTimes);
    }
}
