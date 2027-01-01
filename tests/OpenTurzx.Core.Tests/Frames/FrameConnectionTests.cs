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

// S02 sec 3.5, 3.6, 4, 4.1 + sec 5 C1-C10, R7, D7. Fake clock + fake link (failure injection, command log)
// + static sources. No threads, no timers, no hardware.
public class FrameConnectionTests
{
    private const long DayMs = 86_400_000;

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public long LocalMs { get; set; }
        public TimeSpan LocalTimeOfDay => TimeSpan.FromMilliseconds(LocalMs % DayMs);
        public void Advance(long ms)
        {
            MonotonicMs += ms;
            LocalMs += ms;
        }
    }

    private sealed class FakeLink : IDeviceLink
    {
        public FakeLink(DeviceTransportKind kind) => Kind = kind;

        public DeviceTransportKind Kind { get; }
        public int MinPeriodMs => 0;
        public List<string> Log { get; } = new();
        public List<FrameDecisionKind> SendCalls { get; } = new();
        public int FailNextSends { get; set; }
        public bool FailSends { get; set; }
        public bool FailOpens { get; set; }
        public byte[]? LastPayload { get; private set; }

        public bool Open()
        {
            Log.Add("open");
            return !FailOpens;
        }

        public void Close() => Log.Add("close");

        public bool SetBrightness(int percent)
        {
            Log.Add($"brightness:{percent}");
            return true;
        }

        public bool SetRotation(int degrees)
        {
            Log.Add($"rotation:{degrees}");
            return true;
        }

        public bool PowerOff()
        {
            Log.Add("power_off");
            return true;
        }

        public bool Wake()
        {
            Log.Add("wake");
            return true;
        }

        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            SendCalls.Add(kind);
            if (FailSends || FailNextSends > 0)
            {
                if (FailNextSends > 0) FailNextSends--;
                Log.Add("send_fail");
                return false;
            }
            LastPayload = payload;
            Log.Add("send:" + kind);
            return true;
        }
    }

    private sealed class StaticSource : IFrameSource
    {
        private readonly Bgra32Image _img;
        public StaticSource(Bgra32Image img) => _img = img;
        public Bgra32Image RenderNext() => _img;
    }

    // Every render differs from the previous one (3x2 canvas), so each tick has a changed frame.
    private sealed class ChangingSource : IFrameSource
    {
        private int _n;

        public Bgra32Image RenderNext()
        {
            _n++;
            uint[] px = new uint[6];
            for (int i = 0; i < px.Length; i++) px[i] = 0xFF000000u | (uint)((_n + i) & 0xFF);
            return new Bgra32Image(3, 2, px);
        }
    }

    private sealed class FakeVideo : IVideoFrameSource
    {
        private readonly FakeClock _clock;
        private readonly long _decodeMs;

        public FakeVideo(FakeClock clock, long decodeMs)
        {
            _clock = clock;
            _decodeMs = decodeMs;
        }

        public int LatestFrameId => (int)(_clock.MonotonicMs / _decodeMs);
    }

    // 3x2 canvas, pixel k has B byte = k+1 (row 0 = 1 2 3, row 1 = 4 5 6).
    private static Bgra32Image Canvas()
    {
        uint[] px = new uint[6];
        for (int i = 0; i < px.Length; i++) px[i] = 0xFF000000u | (uint)(i + 1);
        return new Bgra32Image(3, 2, px);
    }

    private static (FakeClock Clock, FakeLink Link, FramePipelineController Ctrl) Make(
        DeviceTransportKind kind, FrameDeviceSettings? settings = null)
    {
        var clock = new FakeClock();
        var link = new FakeLink(kind);
        var ctrl = new FramePipelineController(clock, () => clock.LocalTimeOfDay, link, settings ?? new FrameDeviceSettings());
        return (clock, link, ctrl);
    }

    private static void RunFor(FakeClock clock, FramePipelineController ctrl, long ms, long step = 10)
    {
        for (long t = 0; t < ms; t += step)
        {
            clock.Advance(step);
            ctrl.Tick();
        }
    }

    private static long Hm(int h, int m) => (h * 60L + m) * 60_000L;

    // Serial/full payload is 4 bytes per pixel (B,G,R,A); index B byte per pixel.
    private static int[] PixelBs(byte[]? payload)
        => payload is null ? Array.Empty<int>() : Enumerable.Range(0, payload.Length / 4).Select(i => (int)payload[i * 4]).ToArray();

    // C1. Write failure: close, reopen, resend once. Second failure -> Disconnected with backoff.
    [Fact]
    public void C1a_SingleSendFailureClosesReopensAndResendsOnce()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Contains("send:Full", link.Log);
        link.Log.Clear();

        link.FailNextSends = 1;
        RunFor(clock, ctrl, 1000);

        Assert.Equal(new[] { "send_fail", "close", "open" }, link.Log.Take(3).ToArray());
        Assert.Equal(1, link.Log.Count(s => s == "send:Full"));
        Assert.Equal(PipelineState.Active, ctrl.State);
    }

    [Fact]
    public void C1b_SecondFailureMarksDisconnectedWithBackoff_1000_2000_5000_5000()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);

        link.FailSends = true;
        RunFor(clock, ctrl, 1000);
        Assert.Equal(PipelineState.Disconnected, ctrl.State);

        RunFor(clock, ctrl, 30_000);
        Assert.Equal(new long[] { 1000, 2000, 5000, 5000 }, ctrl.BackoffDelaysMs.Take(4).ToArray());
        Assert.Contains("close", link.Log);
    }

    // C2. Reconnect order: connect, brightness, rotation, FULL frame; delta state cleared.
    [Fact]
    public void C2_ReconnectOrderIsOpenBrightnessRotationFullFrame()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.SetBrightness(50);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);

        link.FailSends = true;
        RunFor(clock, ctrl, 1000);
        Assert.Equal(PipelineState.Disconnected, ctrl.State);

        link.FailSends = false;
        link.FailOpens = false;
        link.Log.Clear();
        RunFor(clock, ctrl, 30_000);

        Assert.Equal(PipelineState.Active, ctrl.State);
        Assert.Equal(new[] { "open", "brightness:50", "rotation:0", "send:Full" }, link.Log.Take(4).ToArray());
    }

    // C3. Off: no frames; WCH gets brightness 0; leaving Off restores brightness then FULL.
    [Fact]
    public void C3_OffStopsFramesWchBrightnessZeroAndWakeRestoresBrightnessThenFull()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Wch);
        ctrl.SetBrightness(50);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        link.Log.Clear();

        ctrl.TurnOff();
        Assert.Equal(PipelineState.Off, ctrl.State);
        Assert.Equal(new[] { "brightness:0" }, link.Log.ToArray());

        link.Log.Clear();
        RunFor(clock, ctrl, 10_000);
        Assert.Empty(link.Log);

        ctrl.TurnOn();
        RunFor(clock, ctrl, 100);
        Assert.Equal(new[] { "brightness:50", "send:Full" }, link.Log.Take(2).ToArray());
    }

    // C4. Schedule 22:00-07:00 off: one off at 22:00:00, one wake at 07:00:00; manual brightness inside window is kept and sent after it.
    [Fact]
    public void C4_ScheduleOffWindowPowersOffOnceWakesOnceAndKeepsManualBrightnessSetInside()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(RealPowerOff: true));
        clock.LocalMs = Hm(21, 59);
        ctrl.SetSchedule(new[] { new ScheduleWindow(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: true) });
        ctrl.Start(new ChangingSource(), 0);

        RunFor(clock, ctrl, 60_000, step: 1000);
        Assert.Equal(1, link.Log.Count(s => s == "power_off"));
        Assert.Equal(0, link.Log.Count(s => s == "wake"));

        ctrl.SetBrightness(40);
        RunFor(clock, ctrl, 3_600_000, step: 1000);
        Assert.DoesNotContain("brightness:40", link.Log);

        RunFor(clock, ctrl, 28_801_000, step: 1000);
        Assert.Equal(1, link.Log.Count(s => s == "power_off"));
        Assert.Equal(1, link.Log.Count(s => s == "wake"));
        Assert.Equal(1, link.Log.Count(s => s == "brightness:40"));
    }

    // C4b. Schedule 22:00-07:00 dim 30%: one brightness:30 at 22:00:00, manual changes inside not sent, newest value sent at 07:00:00.
    [Fact]
    public void C4b_ScheduleDimWindowDimsOnceAndSendsNewestManualValueAtEnd()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        clock.LocalMs = Hm(21, 59);
        ctrl.SetBrightness(50);
        ctrl.SetSchedule(new[] { new ScheduleWindow(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: false, DimPercent: 30) });
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Equal(0, link.Log.Count(s => s == "brightness:30"));

        RunFor(clock, ctrl, 60_000, step: 1000);
        Assert.Equal(1, link.Log.Count(s => s == "brightness:30"));
        Assert.NotEqual(PipelineState.Off, ctrl.State);

        ctrl.SetBrightness(40);
        RunFor(clock, ctrl, 3_600_000, step: 1000);
        Assert.DoesNotContain("brightness:40", link.Log);
        Assert.Equal(1, link.Log.Count(s => s == "brightness:30"));

        link.Log.Clear();
        RunFor(clock, ctrl, 28_801_000, step: 1000);
        Assert.Equal(1, link.Log.Count(s => s == "brightness:40"));
        Assert.DoesNotContain("brightness:50", link.Log);
        Assert.DoesNotContain("brightness:30", link.Log);
    }

    // C4c. Overlapping off + dim windows: off wins; no dim brightness op.
    [Fact]
    public void C4c_OverlappingOffAndDimWindowsOffWins()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        clock.LocalMs = Hm(23, 0);
        ctrl.SetSchedule(new[]
        {
            new ScheduleWindow(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: false, DimPercent: 30),
            new ScheduleWindow(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: true),
        });
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 5000, step: 1000);

        Assert.Equal(PipelineState.Off, ctrl.State);
        Assert.DoesNotContain("brightness:30", link.Log);
    }

    private static readonly ScheduleWindow[] DimNight = { new(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: false, DimPercent: 30) };

    // C4d. Reconnect inside a dim window sends the dim value, not the stored manual brightness.
    [Fact]
    public void C4d_ReconnectInsideDimWindowSendsDimBrightness()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        clock.LocalMs = Hm(22, 30);
        ctrl.SetBrightness(50);
        ctrl.SetSchedule(DimNight);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 3000, step: 1000);
        link.Log.Clear();

        link.FailNextSends = 1;
        RunFor(clock, ctrl, 1000);

        Assert.Contains("open", link.Log);
        Assert.Contains("brightness:30", link.Log);
        Assert.DoesNotContain("brightness:50", link.Log);
    }

    // C4e. System resume inside a dim window restores the dim value, then the FULL frame.
    [Fact]
    public void C4e_ResumeInsideDimWindowSendsDimBrightness()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings());
        clock.LocalMs = Hm(22, 30);
        ctrl.SetBrightness(50);
        ctrl.SetSchedule(DimNight);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 3000, step: 1000);
        ctrl.OnSystemSuspend();
        RunFor(clock, ctrl, 500);
        link.Log.Clear();

        ctrl.OnSystemResume();
        RunFor(clock, ctrl, 100);

        Assert.Equal("brightness:30", link.Log[0]);
        Assert.Contains("send:Full", link.Log);
        Assert.DoesNotContain("brightness:50", link.Log);
    }

    // C4f. Manual TurnOn inside a dim window sends the dim value.
    [Fact]
    public void C4f_TurnOnInsideDimWindowSendsDimBrightness()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        clock.LocalMs = Hm(22, 30);
        ctrl.SetBrightness(50);
        ctrl.SetSchedule(DimNight);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 3000, step: 1000);
        ctrl.TurnOff();
        link.Log.Clear();

        ctrl.TurnOn();
        RunFor(clock, ctrl, 100);

        Assert.Equal("brightness:30", link.Log.First(s => s.StartsWith("brightness:")));
        Assert.DoesNotContain("brightness:50", link.Log);
    }

    // C4g. Resume after the window ended sends the manual value.
    [Fact]
    public void C4g_ResumeAfterWindowEndSendsManualBrightness()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings());
        clock.LocalMs = Hm(22, 30);
        ctrl.SetBrightness(50);
        ctrl.SetSchedule(DimNight);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 3000, step: 1000);
        ctrl.OnSystemSuspend();
        RunFor(clock, ctrl, 9 * 3_600_000, step: 1000);
        link.Log.Clear();

        ctrl.OnSystemResume();
        RunFor(clock, ctrl, 100);

        Assert.Equal("brightness:50", link.Log.First(s => s.StartsWith("brightness:")));
        Assert.DoesNotContain("brightness:30", link.Log);
    }

    // C4h. SetRotation while Active: no link call before Tick, then one rotation op, then one FULL frame in the new orientation.
    [Fact]
    public void C4h_SetRotationWhileActiveSendsOneRotationThenFullFrameFromTick()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.Start(new StaticSource(Canvas()), 0);
        RunFor(clock, ctrl, 100);
        link.Log.Clear();

        ctrl.SetRotation(180);
        Assert.Empty(link.Log);

        RunFor(clock, ctrl, 1000);
        Assert.Equal(new[] { "rotation:180", "send:Full" }, link.Log.ToArray());

        link.Log.Clear();
        ctrl.SetRotation(180);
        RunFor(clock, ctrl, 1000);
        Assert.Empty(link.Log);
    }

    // C4i. Host mode: no link rotation op, only the FULL frame, rotated by the host.
    [Fact]
    public void C4i_SetRotationHostModeSendsOnlyRotatedFullFrame()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(RotationMode: RotationMode.Host));
        ctrl.Start(new StaticSource(Canvas()), 0);
        RunFor(clock, ctrl, 100);
        link.Log.Clear();

        ctrl.SetRotation(180);
        Assert.Empty(link.Log);

        RunFor(clock, ctrl, 1000);
        Assert.Equal(new[] { "send:Full" }, link.Log.ToArray());
        Assert.Equal(new[] { 6, 5, 4, 3, 2, 1 }, PixelBs(link.LastPayload));
    }

    // C4j. SetRotation while Off is kept and applied once after wake.
    [Fact]
    public void C4j_SetRotationWhileOffIsAppliedOnceAfterWake()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.Start(new StaticSource(Canvas()), 0);
        RunFor(clock, ctrl, 100);
        ctrl.TurnOff();
        link.Log.Clear();

        ctrl.SetRotation(90);
        RunFor(clock, ctrl, 1000);
        Assert.Empty(link.Log);

        ctrl.TurnOn();
        RunFor(clock, ctrl, 1000);
        Assert.Equal(1, link.Log.Count(s => s == "rotation:90"));
        Assert.Equal(1, link.Log.Count(s => s == "send:Full"));
    }

    // C4k. SetRotation while Disconnected is sent once, by the reconnect.
    [Fact]
    public void C4k_SetRotationWhileDisconnectedIsSentOnceByReconnect()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        link.FailSends = true;
        RunFor(clock, ctrl, 1000);
        Assert.Equal(PipelineState.Disconnected, ctrl.State);

        link.FailSends = false;
        link.Log.Clear();
        ctrl.SetRotation(90);
        Assert.Empty(link.Log);
        RunFor(clock, ctrl, 30_000);

        Assert.Equal(PipelineState.Active, ctrl.State);
        Assert.Equal(1, link.Log.Count(s => s == "rotation:90"));
    }

    // C4l. ApplyTheme with another rotation before the pending one is sent: only the newest, once.
    [Fact]
    public void C4l_ApplyThemeRotationSupersedesPendingRotation()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.Start(new StaticSource(Canvas()), 0);
        RunFor(clock, ctrl, 100);
        link.Log.Clear();

        ctrl.SetRotation(90);
        ctrl.ApplyTheme(new StaticSource(Canvas()), 180);
        RunFor(clock, ctrl, 1000);

        Assert.Equal(new[] { "rotation:180" }, link.Log.Where(s => s.StartsWith("rotation:")).ToArray());
    }

    // C5. Brightness changes within 200 ms coalesce into one command with the last value.
    [Fact]
    public void C5_BrightnessChangesWithin200msCoalesceIntoOneCommandWithLastValue()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        link.Log.Clear();

        ctrl.SetBrightness(10);
        RunFor(clock, ctrl, 50);
        ctrl.SetBrightness(20);
        RunFor(clock, ctrl, 50);
        ctrl.SetBrightness(30);
        RunFor(clock, ctrl, 400);

        Assert.Equal(new[] { "brightness:30" }, link.Log.Where(s => s.StartsWith("brightness:")).ToArray());
    }

    [Fact]
    public void T1301_LongOutage_KeepsOnlyABoundedBackoffHistory()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        link.FailSends = true;

        RunFor(clock, ctrl, 1_000_000);

        Assert.Equal(new long[] { 1000, 2000, 5000, 5000 }, ctrl.BackoffDelaysMs.Take(4).ToArray());
        Assert.InRange(ctrl.BackoffDelaysMs.Count, 4, 64);
    }

    [Fact]
    public void T1301_LongVideoRun_KeepsOnlyABoundedFrameIdHistory()
    {
        var (clock, _, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.SetVideo(new FakeVideo(clock, 2500));
        ctrl.Start(new ChangingSource(), 0);

        RunFor(clock, ctrl, 200_000);

        Assert.InRange(ctrl.VideoFrameIdsPerTick.Count, 6, 64);
    }

    // C6. Slow video decoder (2.5 periods per frame): previous video frame repeated, tick never delayed.
    [Fact]
    public void C6_SlowVideoDecoderRepeatsPreviousFrameWithoutDelayingTicks()
    {
        var (clock, _, ctrl) = Make(DeviceTransportKind.Serial);
        ctrl.SetVideo(new FakeVideo(clock, 2500));
        ctrl.Start(new ChangingSource(), 0);

        RunFor(clock, ctrl, 5_000);

        Assert.Equal(6, ctrl.TickCount);
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 2 }, ctrl.VideoFrameIdsPerTick.ToArray());
    }

    // C7. startMode 0: active theme -> brightness, rotation, theme FULL; none -> black FULL.
    [Fact]
    public void C7a_StartMode0WithActiveThemeSendsBrightnessRotationAndThemeFullFrame()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(StartMode: 0));
        ctrl.SetBrightness(50);
        ctrl.Start(new StaticSource(Canvas()), 0);
        RunFor(clock, ctrl, 10);

        Assert.Equal(new[] { "open", "brightness:50", "rotation:0", "send:Full" }, link.Log.Take(4).ToArray());
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, PixelBs(link.LastPayload));
    }

    [Fact]
    public void C7b_StartMode0WithoutThemeSendsBlackFullFrame()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(StartMode: 0));
        ctrl.Start(null, 0);
        RunFor(clock, ctrl, 10);

        Assert.Contains("send:Full", link.Log);
        Assert.NotEmpty(PixelBs(link.LastPayload));
        Assert.All(PixelBs(link.LastPayload), b => Assert.Equal(0, b));
    }

    // C8. startMode 1: black FULL despite active theme; applying a theme starts frames. startMode 2: Off.
    [Fact]
    public void C8a_StartMode1ShowsBlackFullIgnoresActiveThemeUntilThemeApplied()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(StartMode: 1));
        ctrl.Start(new StaticSource(Canvas()), 0);
        RunFor(clock, ctrl, 10);

        Assert.Contains("send:Full", link.Log);
        Assert.NotEmpty(PixelBs(link.LastPayload));
        Assert.All(PixelBs(link.LastPayload), b => Assert.Equal(0, b));

        link.Log.Clear();
        ctrl.ApplyTheme(new StaticSource(Canvas()), 0);
        RunFor(clock, ctrl, 1000);

        Assert.Equal(PipelineState.Active, ctrl.State);
        Assert.Contains("send:Full", link.Log);
    }

    [Fact]
    public void C8b_StartMode2EntersOffAndSendsNoFramesUntilTurnOn()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(StartMode: 2));
        ctrl.Start(new ChangingSource(), 0);
        Assert.Equal(PipelineState.Off, ctrl.State);

        RunFor(clock, ctrl, 10_000);
        Assert.Empty(link.SendCalls);

        ctrl.TurnOn();
        RunFor(clock, ctrl, 100);
        Assert.Equal(PipelineState.Active, ctrl.State);
        Assert.Contains("send:Full", link.Log);
    }

    // C9. offlineMode on Exit (fake transport command log).
    [Fact]
    public void C9a_OfflineMode0OnExitSendsNothingForWch()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Wch, new FrameDeviceSettings(OfflineMode: 0));
        ctrl.SetBrightness(50);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Contains("send:Full", link.Log);
        link.Log.Clear();

        ctrl.Exit();

        Assert.Empty(link.Log);
    }

    [Fact]
    public void C9b_OfflineMode1HoldSendsNothingOnExit()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(OfflineMode: 1));
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Contains("send:Full", link.Log);
        link.Log.Clear();

        ctrl.Exit();

        Assert.Empty(link.Log);
    }

    [Fact]
    public void C9c_OfflineMode2SendsOneBlackFullFrameOnExitThenNothing()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(OfflineMode: 2));
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Contains("send:Full", link.Log);
        link.Log.Clear();

        ctrl.Exit();

        Assert.Equal(new[] { "send:Full" }, link.Log.ToArray());
        Assert.NotEmpty(PixelBs(link.LastPayload));
        Assert.All(PixelBs(link.LastPayload), b => Assert.Equal(0, b));
    }

    [Fact]
    public void C9d_ExitAndTurnOffOverridesOfflineModeHoldWithPowerOff()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(OfflineMode: 1));
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Contains("send:Full", link.Log);
        link.Log.Clear();

        ctrl.Exit(turnOffScreen: true);

        Assert.Equal(new[] { "power_off" }, link.Log.ToArray());
    }

    // S02 sec 4.2 P1-P5 (RED). Fake link log: "brightness:N", "power_off", "send:<kind>".
    [Fact]
    public void PR1_PlainExitSerialSendsNoPowerOrBrightnessOps()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(OfflineMode: 0));
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Contains("send:Full", link.Log);
        link.Log.Clear();

        ctrl.Exit();

        Assert.Empty(link.Log);
    }

    [Fact]
    public void PR1b_PlainExitWchSendsNoBrightnessZero()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Wch, new FrameDeviceSettings(OfflineMode: 0));
        ctrl.SetBrightness(50);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Contains("send:Full", link.Log);
        link.Log.Clear();

        ctrl.Exit();

        Assert.Empty(link.Log);
    }

    [Fact]
    public void PR4a_PcSuspendSendsOnlyBrightnessZeroAndNoFrames()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings());
        ctrl.SetBrightness(50);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        Assert.Contains("send:Full", link.Log);
        link.Log.Clear();

        ctrl.OnSystemSuspend();
        RunFor(clock, ctrl, 500);

        Assert.Equal(new[] { "brightness:0" }, link.Log.ToArray());
    }

    [Fact]
    public void PR4b_PcResumeRestoresStoredBrightnessThenFullFrame()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings());
        ctrl.SetBrightness(50);
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 100);
        ctrl.OnSystemSuspend();
        RunFor(clock, ctrl, 500);
        link.Log.Clear();

        ctrl.OnSystemResume();
        RunFor(clock, ctrl, 100);

        Assert.NotEmpty(link.Log);
        Assert.Equal("brightness:50", link.Log[0]);
        Assert.Contains("send:Full", link.Log);
        Assert.DoesNotContain("power_off", link.Log);
    }

    [Fact]
    public void PT5a_ScheduleOffRealPowerOffFalseSendsBrightnessZeroNoPowerOff()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(RealPowerOff: false));
        clock.LocalMs = 23 * 3_600_000L;
        ctrl.SetSchedule(new[] { new ScheduleWindow(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: true) });
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 1500);

        Assert.Equal(PipelineState.Off, ctrl.State);
        Assert.Contains("brightness:0", link.Log);
        Assert.DoesNotContain("power_off", link.Log);
    }

    [Fact]
    public void PT5b_ScheduleOffRealPowerOffTrueSendsPowerOffToDisplayLink()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(RealPowerOff: true));
        clock.LocalMs = 23 * 3_600_000L;
        ctrl.SetSchedule(new[] { new ScheduleWindow(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: true) });
        ctrl.Start(new ChangingSource(), 0);
        RunFor(clock, ctrl, 1500);

        Assert.Equal(PipelineState.Off, ctrl.State);
        Assert.Single(link.Log, e => e == "power_off");
    }

    [Fact]
    public void PT5c_RealPowerOffLoadsFromDevicesJsonWithDefaultFalse()
    {
        const string json = "{\"devices\":[{\"id\":\"on\",\"realPowerOff\":true},{\"id\":\"off\"}]}";

        var map = FrameDeviceSettingsLoader.FromJson(json);

        Assert.True(map["on"].RealPowerOff);
        Assert.False(map["off"].RealPowerOff);
    }

    // C10. Invalid devices.json values (startMode 7, offlineMode -1) load as 0; valid values load as given.
    [Fact]
    public void C10_InvalidDevicesJsonValuesLoadAsZeroAndValidValuesLoad()
    {
        const string json = "{\"devices\":[{\"id\":\"bad\",\"startMode\":7,\"offlineMode\":-1},{\"id\":\"good\",\"startMode\":1,\"offlineMode\":2}]}";

        var map = FrameDeviceSettingsLoader.FromJson(json);

        Assert.True(map.ContainsKey("bad") && map.ContainsKey("good"));
        Assert.Equal(0, map["bad"].StartMode);
        Assert.Equal(0, map["bad"].OfflineMode);
        Assert.Equal(1, map["good"].StartMode);
        Assert.Equal(2, map["good"].OfflineMode);
    }

    // R7. Rotation mode: device = canvas unchanged + one rotation command; host = pixels rotated, rotation 0 only.
    [Fact]
    public void R7a_DeviceRotationModeKeepsCanvasBytesAndSendsOneRotationCommand()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(RotationMode: RotationMode.Device));
        ctrl.Start(new StaticSource(Canvas()), 90);
        RunFor(clock, ctrl, 10);

        Assert.Contains("rotation:90", link.Log);
        Assert.Equal(1, link.Log.Count(s => s.StartsWith("rotation:")));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, PixelBs(link.LastPayload));
    }

    [Fact]
    public void R7b_HostRotationModeRotatesPixelsAndSendsOnlyRotationZero()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial, new FrameDeviceSettings(RotationMode: RotationMode.Host));
        ctrl.Start(new StaticSource(Canvas()), 90);
        RunFor(clock, ctrl, 10);

        Assert.Contains("rotation:0", link.Log);
        Assert.All(link.Log.Where(s => s.StartsWith("rotation:")), s => Assert.Equal("rotation:0", s));
        Assert.Equal(new[] { 4, 1, 5, 2, 6, 3 }, PixelBs(link.LastPayload));
    }

    // D7. WCH and 207 profiles get no delta calls over 100 frames.
    [Theory]
    [InlineData(DeviceTransportKind.Wch)]
    [InlineData(DeviceTransportKind.Dev207)]
    public void D7_WchAnd207ProfilesNeverReceiveDeltaCalls(DeviceTransportKind kind)
    {
        var (clock, link, ctrl) = Make(kind);
        ctrl.Start(new ChangingSource(), 0);

        RunFor(clock, ctrl, 100_000);

        Assert.True(link.SendCalls.Count >= 50, $"expected frames to be sent, got {link.SendCalls.Count}");
        Assert.Equal(0, link.SendCalls.Count(k => k == FrameDecisionKind.Delta));
    }
}
