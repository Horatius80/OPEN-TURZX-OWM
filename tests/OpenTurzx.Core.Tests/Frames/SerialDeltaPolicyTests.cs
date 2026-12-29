// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S01 2.6a: the original serial path has no run-count limit, no delta>full fallback and no periodic FULL
// (each serial FULL runs the ~2.2 s restart sequence, which re-inits the panel).
public class SerialDeltaPolicyTests
{
    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class SerialLink : IDeviceLink
    {
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public List<FrameDecisionKind> Kinds { get; } = new();
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) { Kinds.Add(kind); return true; }
    }

    private sealed class Src : IFrameSource
    {
        public Bgra32Image Img { get; set; } = new(1, 1, new uint[] { 0xFF000000u });
        public Bgra32Image RenderNext() => Img;
    }

    private const int W = 480, H = 480;

    private static Bgra32Image Canvas(uint color, int count)
    {
        var px = new uint[W * H];
        Array.Fill(px, 0xFF000000u);
        for (int i = 0; i < count; i++) px[i * 200] = color; // separate single-pixel runs
        return new Bgra32Image(W, H, px);
    }

    private static void RunFor(Clock c, FramePipelineController ctrl, long ms)
    {
        for (long t = 0; t < ms; t += 10) { c.Advance(10); ctrl.Tick(); }
    }

    private static (Clock, SerialLink, Src, FramePipelineController) Start()
    {
        var clock = new Clock();
        var link = new SerialLink();
        var src = new Src { Img = Canvas(0xFF000000u, 0) };
        var ctrl = new FramePipelineController(clock, () => TimeSpan.FromHours(12), link, new FrameDeviceSettings());
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);
        return (clock, link, src, ctrl);
    }

    [Fact]
    public void Serial_frame_with_1000_separate_changed_pixels_is_Delta_not_Full()
    {
        var (clock, link, src, ctrl) = Start();
        Assert.Equal(FrameDecisionKind.Full, link.Kinds[0]);

        src.Img = Canvas(0xFF445566u, 1000);
        RunFor(clock, ctrl, 1100);

        Assert.True(link.Kinds.Count >= 2);
        Assert.Equal(FrameDecisionKind.Delta, link.Kinds[1]);
    }

    [Fact]
    public void Serial_200_changing_ticks_produce_no_further_Full()
    {
        var (clock, link, src, ctrl) = Start();
        for (int n = 1; n <= 200; n++)
        {
            src.Img = Canvas(0xFF000000u | (uint)(n * 0x010203 & 0xFFFFFF), 1 + n % 5);
            RunFor(clock, ctrl, 1000);
        }

        Assert.True(link.Kinds.Count >= 100, "expected many frames, got " + link.Kinds.Count);
        Assert.Equal(1, link.Kinds.Count(k => k == FrameDecisionKind.Full));
    }
}
