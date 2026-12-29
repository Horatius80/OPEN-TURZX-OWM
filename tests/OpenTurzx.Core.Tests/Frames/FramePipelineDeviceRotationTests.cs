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

// S02 2.2a + 2.2 "two distinct rotations" (host pixel step vs device rotation command), R7.
// Gap: with rotationMode=device on a known panel the host pixel step may apply u AND the device gets u.
// Fakes only, no hardware. Each test states whether it is RED (gap) or GUARD (behaviour already correct).
public class FramePipelineDeviceRotationTests
{
    private const uint Marker = 0xFF112233u; // canvas (0,0)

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
        public List<int> Rotations { get; } = new();
        public List<byte[]> Payloads { get; } = new();
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) { Rotations.Add(degrees); return true; }
        public bool PowerOff() => true;
        public bool Wake() => true;

        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            Payloads.Add(payload);
            return true;
        }
    }

    private sealed class Src : IFrameSource
    {
        public Bgra32Image Img { get; set; } = new(1, 1, new uint[] { 0xFF000000u });
        public Bgra32Image RenderNext() => Img;
    }

    private static Bgra32Image Canvas(int w, int h)
    {
        var px = new uint[w * h];
        Array.Fill(px, 0xFF000000u);
        px[0] = Marker;
        return new Bgra32Image(w, h, px);
    }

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

    private static (Clock Clock, PanelLink Link, Src Src, FramePipelineController Ctrl) Session(
        string panel, Bgra32Image canvas, FrameDeviceSettings settings)
    {
        var clock = new Clock();
        var link = new PanelLink(panel);
        var src = new Src { Img = canvas };
        var ctrl = new FramePipelineController(clock, () => TimeSpan.FromHours(12), link, settings);
        return (clock, link, src, ctrl);
    }

    // S02 ROT7: device mode, 88inch, 1920x480 theme, u=180. Device gets op 180 once; host applies m+u = 270 CW.
    // Origin (0,0) -> buffer (0,1919).
    [Fact]
    public void Inch88_device_mode_u180_device_gets_180_once_and_host_applies_m_plus_u()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(1920, 480), new FrameDeviceSettings());
        ctrl.Start(src, 180);
        RunFor(clock, ctrl, 10);

        Assert.Equal(1, link.Rotations.Count(r => r == 180));
        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 0, 1919));
    }

    // S02 ROT7: device mode, 88inch, 480x1920 theme, u=180. Device gets op 180 once; host applies m+u = 180 CW.
    // Origin (0,0) -> buffer (479,1919).
    [Fact]
    public void Inch88_device_mode_portrait_480x1920_u180_device_gets_180_once_and_host_applies_180()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(480, 1920), new FrameDeviceSettings());
        ctrl.Start(src, 180);
        RunFor(clock, ctrl, 10);

        Assert.Equal(1, link.Rotations.Count(r => r == 180));
        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 479, 1919));
    }

    // S02 ROT7: host mode, 88inch, 1920x480 theme, u=0. Host applies 90 CW only; device gets op 0 once.
    // Origin (0,0) -> buffer (479,0).
    [Fact]
    public void Inch88_host_mode_u0_device_gets_0_and_host_applies_90()
    {
        var settings = new FrameDeviceSettings(RotationMode: RotationMode.Host);
        var (clock, link, src, ctrl) = Session("88inch", Canvas(1920, 480), settings);
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);

        Assert.Equal(1, link.Rotations.Count(r => r == 0));
        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 479, 0));
    }

    // GUARD: device mode, u=0. Device gets 0 once, host applies only the orientation step (m = 90 CW).
    [Fact]
    public void Inch88_device_mode_u0_device_gets_0_once_and_host_applies_only_orientation_step()
    {
        var (clock, link, src, ctrl) = Session("88inch", Canvas(1920, 480), new FrameDeviceSettings());
        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);

        Assert.Equal(1, link.Rotations.Count(r => r == 0));
        Assert.NotEmpty(link.Payloads);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 479, 0));
    }

    // GUARD: host mode, u=180. Host applies the full 270 CW once and the device gets rotation 0 only (S02 R7).
    [Fact]
    public void Inch88_host_mode_u180_device_gets_0_and_host_applies_full_rotation_once()
    {
        var settings = new FrameDeviceSettings(RotationMode: RotationMode.Host);
        var (clock, link, src, ctrl) = Session("88inch", Canvas(1920, 480), settings);
        ctrl.Start(src, 180);
        RunFor(clock, ctrl, 10);

        Assert.Equal(0, link.Rotations.Count(r => r == 180));
        Assert.Contains(0, link.Rotations);
        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
        Assert.Equal(Marker, PixelAt(link.Payloads[0], 480, 0, 1919));
    }
}
