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

// S02 sec 2.2a wired into the frame pipeline (FramePipelineController -> IDeviceLink), S01 A8 model table.
// Panel name comes from IDeviceIdentity.PanelName on the link (same seam DeviceRuntime uses for logging).
// Fakes only, no hardware. RED: the controller does not yet apply the 2.2a rule to the frame it sends.
public class FramePipelineOrientationTests
{
    private const uint Marker = 0xFF112233u; // canvas (0,0): B=0x33 G=0x22 R=0x11
    private const uint Fill = 0xFF000000u;
    private const uint Moved = 0xFF445566u;

    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class PanelLink : IDeviceLink, IDeviceIdentity
    {
        public PanelLink(string panel) => PanelName = panel;
        public string? PanelName { get; }
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public List<FrameDecisionKind> Kinds { get; } = new();
        public List<byte[]> Payloads { get; } = new();
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;

        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            Kinds.Add(kind);
            Payloads.Add(payload);
            return true;
        }
    }

    private sealed class Src : IFrameSource
    {
        public Bgra32Image Img { get; set; } = new(1, 1, new uint[] { Fill });
        public Bgra32Image RenderNext() => Img;
    }

    private static Bgra32Image Canvas(int w, int h, uint origin = Marker)
    {
        var px = new uint[w * h];
        Array.Fill(px, Fill);
        px[0] = origin;
        return new Bgra32Image(w, h, px);
    }

    // Serial full frame: 4 bytes per pixel (B,G,R,A), row-major over the sent buffer width.
    private static uint PixelAt(byte[] payload, int width, int x, int y)
    {
        int i = ((y * width) + x) * 4;
        return (uint)(payload[i] | (payload[i + 1] << 8) | (payload[i + 2] << 16) | (payload[i + 3] << 24));
    }

    private static void RunFor(Clock clock, FramePipelineController ctrl, long ms, long step = 10)
    {
        for (long t = 0; t < ms; t += step)
        {
            clock.Advance(step);
            ctrl.Tick();
        }
    }

    // Serial full-frame byte count for a buffer of width x height.
    private static int PayloadBytes(int width, int height) => width * height * 4;

    private static (Clock Clock, PanelLink Link, Src Src, FramePipelineController Ctrl) Session(
        string panel, Bgra32Image canvas, FrameDeviceSettings? settings = null)
    {
        var clock = new Clock();
        var link = new PanelLink(panel);
        var src = new Src { Img = canvas };
        var ctrl = new FramePipelineController(clock, () => TimeSpan.FromHours(12), link,
            settings ?? new FrameDeviceSettings());
        return (clock, link, src, ctrl);
    }

    private static FrameDeviceSettings HostMode() => new(RotationMode: RotationMode.Host);

    // ---- 88inch (B 480x1920, panel landscape) with a 1920x480 landscape theme (S02 2.2a examples) ----

    [Fact]
    public void Inch88_landscape_theme_u0_is_sent_as_480x1920_with_canvas_origin_at_buffer_479_0()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(1920, 480));
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 479, 0));
    }

    [Fact]
    public void Inch88_landscape_theme_u180_is_sent_as_480x1920_with_canvas_origin_at_buffer_0_1919()
    {
        // u=180 on a non-square panel -> total (90 + 180) % 360 = 270 CW: (x,y) -> (y, W-1-x).
        var (clock, link, src, ctrl) = Session("88inch", Canvas(1920, 480));
        ctrl.Start(src, 180);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 0, 1919));
    }

    [Fact]
    public void Inch88_landscape_theme_host_mode_u0_is_sent_as_480x1920()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(1920, 480), HostMode());
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 479, 0));
    }

    // ---- 88inch with a 480x1920 portrait theme: no rotation (guard, must stay green) ----

    [Fact]
    public void Inch88_portrait_theme_u0_is_sent_unrotated_480x1920()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(480, 1920), HostMode());
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 0, 0));
    }

    // ---- Non-square user rotation clamp (CEO ruling: 90 -> 0, 270 -> 180) ----

    [Fact]
    // Portrait theme on 88inch: u=90 clamps to 0, m=0 -> identity. A literal +90 would move the origin.
    public void Inch88_portrait_theme_u90_clamps_to_0_and_is_not_rotated()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(480, 1920), HostMode());
        ctrl.Start(src, 90);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 0, 0));
    }

    [Fact]
    public void Inch88_portrait_theme_u270_clamps_to_180_and_moves_origin_to_479_1919()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(480, 1920), HostMode());
        ctrl.Start(src, 270);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 479, 1919));
    }

    // ---- Square panel rotates by u directly (S02 2.2a rule 1) ----

    [Fact]
    public void Square_panel_320x320_canvas_u90_rotates_clockwise_origin_to_319_0()
    {
        var (clock, link, src, ctrl) = Session("G-GEAR aio", Canvas(320, 320), HostMode());
        ctrl.Start(src, 90);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(320 * 320 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 320, 319, 0));
    }

    // ---- Delta encoder compares rotated buffers: one full frame, then deltas only ----

    [Fact]
    public void Rotated_88inch_static_canvas_sends_one_full_then_a_delta_for_a_changed_origin_pixel()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(1920, 480));
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 3000);

        Assert.Equal(1, link.Kinds.Count(k => k == FrameDecisionKind.Full));
        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 479, 0));

        src.Img = Canvas(1920, 480, Moved);
        RunFor(clock, ctrl, 3000);

        Assert.Equal(1, link.Kinds.Count(k => k == FrameDecisionKind.Full));
        Assert.Contains(FrameDecisionKind.Delta, link.Kinds);
    }

    // ---- T700: odd-size theme on a known panel is FITted to the DisplayModelTable size before transport (S02 2.3) ----

    [Fact]
    public void Inch46_odd_size_963x320_theme_is_letterboxed_to_native_320x960()
    {
        // 46inch native buffer is 320x960. A landscape 960x320 theme is rotated 90 CW to 320x960;
        // an odd 963x320 theme must still leave at exactly the native size (letterbox), not at 963x320.
        var (clock, link, src, ctrl) = Session("46inch", Canvas(963, 320));
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(PayloadBytes(320, 960), link.Payloads[0].Length);
    }

    [Fact]
    public void Inch46_native_size_960x320_theme_is_sent_byte_identical_at_320x960()
    {
        var (clock, link, src, ctrl) = Session("46inch", Canvas(960, 320));
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);

        Assert.NotEmpty(link.Payloads);
        Assert.Equal(PayloadBytes(320, 960), link.Payloads[0].Length);
        // Rotation 270 CW maps canvas (0,0) to buffer (319,0); no FIT resampling may change that pixel.
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 320, 319, 0));
    }

    // ---- Preview/thumbnail canvas orientation is covered in App.Tests (not in this Core file) ----
}
