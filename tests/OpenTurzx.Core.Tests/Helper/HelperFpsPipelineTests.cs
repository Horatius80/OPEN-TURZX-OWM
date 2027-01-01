// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP-I3d RED: Core adapters EtwHelperSessionFactory (IHelperEtwSessionFactory over ITraceSessionFactory)
// and EtwHelperFpsPipeline (IHelperFpsPipeline over IPresentSource + FpsWindow). Moved from src/OpenTurzx.Helper/Program.cs.
// Tests: HLP2 (same Core pipeline, parity), HLP4 (start idempotent, stop idempotent, fps reading fields, no-target),
// HLP9 (stop/dispose stops the named session). Fakes only: no ETW, no pipe, headless.
public sealed class HelperFpsPipelineTests
{
    private const int PidA = 100;
    private const int PidB = 200;
    private const int UnknownPid = 999;

    // Fake present stream (S13 sec 7 shape): raises PresentEvent on demand, like the ETW dispatch thread.
    private sealed class FakePresents : IPresentSource
    {
        private Action<PresentEvent>? _frame;

        public event Action<PresentEvent> Frame
        {
            add => _frame += value;
            remove => _frame -= value;
        }

        public void Raise(PresentEvent e) => _frame?.Invoke(e);
    }

    // Fake ITraceSessionFactory: records every named start/stop, no real trace session.
    private sealed class FakeTraceFactory : ITraceSessionFactory
    {
        public TraceProviderInfo Provider { get; } = new(RequiresRing0: false, SafeModeLoaded: true);

        public List<(string Name, bool SafeMode)> Starts { get; } = new();

        public List<string> Stops { get; } = new();

        public TraceStartResult Start(string name, bool safeMode)
        {
            Starts.Add((name, safeMode));
            return TraceStartResult.Ok;
        }

        public void Stop(string name) => Stops.Add(name);

        public event Action<string>? SessionEnded { add { } remove { } }

        public event Action<long>? EventsLost { add { } remove { } }
    }

    // 2 s of frames at 60 Hz for one pid: 121 presents, last at 2000 ms.
    private static IEnumerable<PresentEvent> Sixty(int pid)
    {
        for (var i = 0; i <= 120; i++)
        {
            yield return new PresentEvent(i * 1000.0 / 60.0, pid, 1, "flip");
        }
    }

    [Fact]
    public void Start_OpensOneNamedSession()
    {
        var traces = new FakeTraceFactory();
        var sessions = new EtwHelperSessionFactory(traces);

        var session = sessions.Create(HelperServer.SessionName);
        session.Start("safe");

        Assert.Equal(new[] { HelperServer.SessionName }, traces.Starts.Select(s => s.Name).ToArray());
        Assert.StartsWith("OpenTURZX-FPS-", HelperServer.SessionName, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_TwiceIsIdempotent()
    {
        var traces = new FakeTraceFactory();
        var session = new EtwHelperSessionFactory(traces).Create(HelperServer.SessionName);

        session.Start("safe");
        session.Start("safe");

        // HLP4: start is idempotent, so the trace session is opened exactly once.
        Assert.Single(traces.Starts);
        Assert.Equal(HelperServer.SessionName, traces.Starts[0].Name);
    }

    [Fact]
    public void Stop_DisposesSession()
    {
        var traces = new FakeTraceFactory();
        var session = new EtwHelperSessionFactory(traces).Create(HelperServer.SessionName);
        session.Start("safe");

        session.Stop();

        // HLP4 stop + HLP9 cleanup: the named session is stopped through the Core trace factory.
        Assert.Contains(HelperServer.SessionName, traces.Stops);
    }

    [Fact]
    public void Dispose_StopsNamedSession()
    {
        var traces = new FakeTraceFactory();
        var session = new EtwHelperSessionFactory(traces).Create(HelperServer.SessionName);
        session.Start("safe");

        session.Dispose();

        // HLP9: every exit path disposes the ETW session, which stops the named session.
        Assert.Contains(HelperServer.SessionName, traces.Stops);
    }

    [Fact]
    public void Start_SafeMode_PassesSafeModeTrue()
    {
        var traces = new FakeTraceFactory();
        var session = new EtwHelperSessionFactory(traces).Create(HelperServer.SessionName);

        session.Start("safe");

        // S13 F18 / S06 3.3: safe mode loads the provider with safe mode on. Only "safe" is asserted:
        // S08 HLP4 and S13 do not define the set of mode strings, so the "fps" mapping is not asserted here.
        Assert.Single(traces.Starts);
        Assert.True(traces.Starts[0].SafeMode);
    }

    [Fact]
    public void Frames_ForPidA_GiveSameFpsAsInProcessPipeline()
    {
        var presents = new FakePresents();
        var clock = new FakeClock();
        var pipeline = new EtwHelperFpsPipeline(presents, clock);
        var reference = new FpsWindow(); // in-process S13 window fed the same stream (EtwFpsSource uses FpsWindow)

        foreach (var e in Sixty(PidA))
        {
            presents.Raise(e);
            reference.Add(e);
        }

        clock.NowMs = 2000;
        var expected = reference.Compute(2000.0).Fps;
        var reading = pipeline.Read(PidA);

        // Sanity on the reference so the parity check cannot pass on two nulls or two zeros.
        Assert.NotNull(expected);
        Assert.InRange(expected!.Value, 59.0, 61.0);
        Assert.NotNull(reading);
        Assert.NotNull(reading!.Fps);
        Assert.Equal(expected.Value, reading.Fps!.Value, 6);
    }

    [Fact]
    public void Read_KnownPidWithFrames_ReportsStateOk()
    {
        var presents = new FakePresents();
        var pipeline = new EtwHelperFpsPipeline(presents, new FakeClock { NowMs = 2000 });

        foreach (var e in Sixty(PidA))
        {
            presents.Raise(e);
        }

        var reading = pipeline.Read(PidA);

        // HLP4 fps state set: ok | no-target | events-lost. No loss was reported, so "ok".
        Assert.NotNull(reading);
        Assert.Equal("ok", reading!.State);
    }

    [Fact]
    public void Read_UnknownPid_GivesNoTarget()
    {
        var presents = new FakePresents();
        var pipeline = new EtwHelperFpsPipeline(presents, new FakeClock { NowMs = 2000 });

        foreach (var e in Sixty(PidA))
        {
            presents.Raise(e);
        }

        // HLP4 / HelperFpsReading contract: a pid with no frames is no-target, reported as null.
        Assert.Null(pipeline.Read(UnknownPid));
        Assert.NotNull(pipeline.Read(PidA));
    }

    [Fact]
    public void Read_Seq_IncreasesWithEachFrame()
    {
        var presents = new FakePresents();
        var pipeline = new EtwHelperFpsPipeline(presents, new FakeClock { NowMs = 2000 });
        var seqs = new List<int>();

        foreach (var e in Sixty(PidA).Take(3))
        {
            presents.Raise(e);
            var reading = pipeline.Read(PidA);
            Assert.NotNull(reading);
            seqs.Add(reading!.Seq);
        }

        // HLP4 seq:int; the counter must grow with each frame seen for the pid.
        Assert.Equal(3, seqs.Count);
        Assert.True(seqs[0] > 0);
        Assert.True(seqs[1] > seqs[0]);
        Assert.True(seqs[2] > seqs[1]);
    }

    [Fact]
    public void Frames_OfOtherPid_DoNotCreateTargetForPidA()
    {
        var presents = new FakePresents();
        var pipeline = new EtwHelperFpsPipeline(presents, new FakeClock { NowMs = 2000 });

        foreach (var e in Sixty(PidB))
        {
            presents.Raise(e);
        }

        // One FpsWindow per pid (Program.cs contract moved to Core): pid B frames never feed pid A.
        Assert.Null(pipeline.Read(PidA));
        Assert.NotNull(pipeline.Read(PidB));
    }

    [Fact]
    public void Read_PidIdleForMinutes_IsEvicted()
    {
        var presents = new FakePresents();
        var clock = new FakeClock { NowMs = 2000 };
        var pipeline = new EtwHelperFpsPipeline(presents, clock, isSystemProcess: _ => false, isLiveNonSystemApp: _ => false);
        presents.Raise(new PresentEvent(2000.0, PidA, 1, "flip"));

        clock.NowMs = 400_000;
        presents.Raise(new PresentEvent(400_000.0, PidB, 1, "flip"));

        Assert.Null(pipeline.Read(PidA));
    }

    [Fact]
    public void Read_LastAskedPidIdleForMinutes_KeepsItsSeq()
    {
        var presents = new FakePresents();
        var clock = new FakeClock { NowMs = 2000 };
        var pipeline = new EtwHelperFpsPipeline(presents, clock, isSystemProcess: _ => false, isLiveNonSystemApp: _ => false);
        presents.Raise(new PresentEvent(2000.0, PidA, 1, "flip"));
        Assert.NotNull(pipeline.Read(PidA));

        clock.NowMs = 400_000;
        presents.Raise(new PresentEvent(400_000.0, PidB, 1, "flip"));

        var reading = pipeline.Read(PidA);
        Assert.NotNull(reading);
        Assert.Equal(1, reading!.Seq);
    }

    [Fact]
    public void Read_PidStillPresenting_KeepsItsSeqAcrossSweeps()
    {
        var presents = new FakePresents();
        var clock = new FakeClock { NowMs = 2000 };
        var pipeline = new EtwHelperFpsPipeline(presents, clock, isSystemProcess: _ => false, isLiveNonSystemApp: _ => false);
        for (int t = 2000; t <= 602_000; t += 100_000)
        {
            clock.NowMs = t;
            presents.Raise(new PresentEvent(t, PidA, 1, "flip"));
        }

        Assert.Equal(7, pipeline.Read(PidA)!.Seq);
    }

    [Fact]
    public void Read_SystemDesktopPid_IgnoresDesktopPresentsAndSpikes()
    {
        var presents = new FakePresents();
        var clock = new FakeClock { NowMs = 2000 };
        const int explorerPid = 500;
        var pipeline = new EtwHelperFpsPipeline(presents, clock, isSystemProcess: p => p == explorerPid, isLiveNonSystemApp: _ => false);

        // 2-event <1 ms burst (would clamp to 1000 FPS) + 3 Hz taskbar repaints on explorer.exe.
        presents.Raise(new PresentEvent(1500.0, explorerPid, 1, "composed"));
        presents.Raise(new PresentEvent(1500.5, explorerPid, 1, "composed"));
        presents.Raise(new PresentEvent(1833.0, explorerPid, 1, "composed"));
        presents.Raise(new PresentEvent(2000.0, explorerPid, 1, "composed"));

        Assert.Null(pipeline.Read(explorerPid));
    }

    [Fact]
    public void Read_TwoEventSubMsSpikeOnApp_ReturnsZeroNot1000()
    {
        var presents = new FakePresents();
        var clock = new FakeClock { NowMs = 2000 };
        var pipeline = new EtwHelperFpsPipeline(presents, clock, isSystemProcess: _ => false, isLiveNonSystemApp: _ => false);

        // Isolated 2-event <1 ms pair (e.g. DXGI 171+184) must not report 1000 FPS.
        presents.Raise(new PresentEvent(1999.0, PidA, 1, "flip"));
        presents.Raise(new PresentEvent(1999.4, PidA, 1, "flip"));

        var reading = pipeline.Read(PidA);
        Assert.NotNull(reading);
        Assert.Equal(0.0, reading!.Fps);
    }

    [Fact]
    public void Read_IdleDesktop_Ignores3FpsBackgroundApp_Reports30FpsBackgroundGame()
    {
        var presents = new FakePresents();
        var clock = new FakeClock { NowMs = 2000 };
        const int explorerPid = 500;
        const int idleTrayPid = 600;
        const int bgGamePid = 700;
        var pipeline = new EtwHelperFpsPipeline(
            presents,
            clock,
            isSystemProcess: p => p == explorerPid,
            isLiveNonSystemApp: p => p is idleTrayPid or bgGamePid);

        // Idle tray app repainting at ~3 FPS (4 frames over 1 s) must NOT leak onto desktop.
        for (int i = 0; i < 4; i++)
            presents.Raise(new PresentEvent(1000.0 + i * 333.0, idleTrayPid, 1, "composed"));

        Assert.Null(pipeline.Read(explorerPid));

        // Background game capped at 30 FPS (31 frames over 1 s) SHOULD be reported.
        for (int i = 0; i <= 30; i++)
            presents.Raise(new PresentEvent(1000.0 + i * (1000.0 / 30.0), bgGamePid, 1, "flip"));

        var reading = pipeline.Read(explorerPid);
        Assert.NotNull(reading);
        Assert.InRange(reading!.Fps!.Value, 29.0, 31.0);
    }

    [Fact]
    public void Read_ForegroundGameAt8Fps_StillReported()
    {
        var presents = new FakePresents();
        var clock = new FakeClock { NowMs = 2000 };
        var pipeline = new EtwHelperFpsPipeline(presents, clock, isSystemProcess: _ => false, isLiveNonSystemApp: p => p == PidA);

        // Foreground game at 8 FPS (e.g. heavy loading screen) has no 15 FPS floor.
        for (int i = 0; i <= 8; i++)
            presents.Raise(new PresentEvent(1000.0 + i * 125.0, PidA, 1, "flip"));

        var reading = pipeline.Read(PidA);
        Assert.NotNull(reading);
        Assert.InRange(reading!.Fps!.Value, 7.5, 8.5);
    }
}
