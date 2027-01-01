// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// R1-A4: off window starts while disconnected; reconnect goes Active at brightness 0; nothing restores it at window end.
public class OffWindowBrightnessTests
{
    private const long DayMs = 86_400_000;

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public long LocalMs { get; set; }
        public TimeSpan LocalTimeOfDay => TimeSpan.FromMilliseconds(LocalMs % DayMs);
        public void Advance(long ms) { MonotonicMs += ms; LocalMs += ms; }
    }

    private sealed class FakeLink : IDeviceLink
    {
        public DeviceTransportKind Kind { get; }
        public FakeLink(DeviceTransportKind kind) => Kind = kind;
        public int MinPeriodMs => 0;
        public System.Collections.Generic.List<string> Log { get; } = new();
        public bool FailOpens { get; set; }
        public bool Open() { Log.Add("open"); return !FailOpens; }
        public void Close() => Log.Add("close");
        public bool SetBrightness(int percent) { Log.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { Log.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() { Log.Add("power_off"); return true; }
        public bool Wake() { Log.Add("wake"); return true; }
        public bool Send(FrameDecisionKind kind, byte[] payload) { Log.Add($"send:{kind}"); return true; }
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
        for (long t = 0; t < ms; t += step) { clock.Advance(step); ctrl.Tick(); }
    }

    private static long Hm(int h, int m) => (h * 60L + m) * 60_000L;

    [Fact]
    public void OffWindowEndingIntoDimWindowRestoresTheDimLevel()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        clock.LocalMs = Hm(6, 50);
        ctrl.SetSchedule(new[]
        {
            new ScheduleWindow(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: true),
            new ScheduleWindow(TimeSpan.FromHours(7), TimeSpan.FromHours(9), Off: false, DimPercent: 30),
        });
        ctrl.SetBrightness(50);
        link.FailOpens = true;
        ctrl.Start(null, 0);
        link.FailOpens = false;
        RunFor(clock, ctrl, 30_000);
        link.Log.Clear();

        RunFor(clock, ctrl, 900_000, step: 1000);

        Assert.Equal("brightness:30", link.Log.Last(s => s.StartsWith("brightness:")));
    }

    // Window starts while disconnected, reconnect, window ends: normal brightness sent once at window end.
    [Fact]
    public void WindowStartsDisconnectedReconnectWindowEndSendsBrightnessOnce()
    {
        var (clock, link, ctrl) = Make(DeviceTransportKind.Serial);
        clock.LocalMs = Hm(22, 30);
        ctrl.SetSchedule(new[] { new ScheduleWindow(TimeSpan.FromHours(22), TimeSpan.FromHours(7), Off: true) });
        ctrl.SetBrightness(50);
        
        // Start while disconnected
        link.FailOpens = true;
        ctrl.Start(null, 0);
        Assert.Equal(PipelineState.Disconnected, ctrl.State);
        
        link.FailOpens = false;
        link.Log.Clear();
        
        // Reconnect (now in off window)
        RunFor(clock, ctrl, 30_000);
        Assert.Equal(PipelineState.Active, ctrl.State);
        
        // Should have brightness:0 from reconnect inside off window
        Assert.Contains("brightness:0", link.Log);
        Assert.DoesNotContain("brightness:50", link.Log); // the panel stays dark until the window ends
        link.Log.Clear();
        
        // Run until window ends (07:00)
        RunFor(clock, ctrl, 38_000_000, step: 1000);
        
        // At window end, brightness:50 sent once
        var brightnessOps = link.Log.Where(s => s.StartsWith("brightness:")).ToArray();
        Assert.Single(brightnessOps);
        Assert.Equal("brightness:50", brightnessOps[0]);
    }
}
