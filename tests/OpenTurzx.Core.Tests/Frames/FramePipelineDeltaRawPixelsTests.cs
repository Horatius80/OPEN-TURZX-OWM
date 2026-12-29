// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S01 2.6 / A4 / S10 + S02 2.6: delta pixel format on serial depends on the wide-gate panel set and ROM >= 1.89.
// Wide gate (88inch, 8inch, 113inch, 4inch, 65inch, 68inch, 62inch) with ROM >= 1.89 -> raw 4-byte B,G,R,A pixels.
// Otherwise -> compact 3-byte pixels. Driven through FramePipelineController with a fake serial-kind link.
// RED: FramePipeline.cs:53 builds DeltaOptions without RawPixels, so production always sends compact pixels.
public class FramePipelineDeltaRawPixelsTests
{
    private const uint Marker = 0xFF112233u; // source canvas (0,0) before the change
    private const uint Fill = 0xFF000000u;
    private const uint Moved = 0xFF445566u;  // source canvas (0,0) after the change: B=0x66 G=0x55 R=0x44 A=0xFF

    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class SerialLink : IDeviceLink, IDeviceIdentity
    {
        public SerialLink(string panel, string? rom)
        {
            PanelName = panel;
            RomVersion = rom;
        }

        public string? PanelName { get; }
        public string? RomVersion { get; }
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

    private static Bgra32Image Canvas(int w, int h, uint origin)
    {
        var px = new uint[w * h];
        Array.Fill(px, Fill);
        px[0] = origin;
        return new Bgra32Image(w, h, px);
    }

    private static void RunFor(Clock clock, FramePipelineController ctrl, long ms, long step = 10)
    {
        for (long t = 0; t < ms; t += step)
        {
            clock.Advance(step);
            ctrl.Tick();
        }
    }

    // Buffer index of the marker pixel in the first (FULL) frame: orientation-agnostic locator for the changed pixel.
    private static int IndexOfPixel(byte[] full, uint value)
    {
        for (int i = 0; i + 3 < full.Length; i += 4)
            if (BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(i, 4)) == value) return i / 4;
        return -1;
    }

    // Expected single-pixel delta record (S10): start with 0x80 flag on the high byte, then the pixel, then trailer EF 69.
    private static byte[] ExpectedSinglePixelDelta(int start, uint px, bool raw)
    {
        var b = new List<byte> { (byte)((start >> 16) | 0x80), (byte)(start >> 8), (byte)start };
        byte bl = (byte)px, g = (byte)(px >> 8), r = (byte)(px >> 16), al = (byte)(px >> 24);
        if (raw)
        {
            b.Add(bl); b.Add(g); b.Add(r); b.Add(al);
        }
        else
        {
            b.Add((byte)((bl & 0xFC) | ((al >> 4) >> 2)));
            b.Add((byte)((g & 0xFC) | ((al >> 4) & 3)));
            b.Add(r);
        }
        b.Add(0xEF); b.Add(0x69);
        return b.ToArray();
    }

    // Runs: FULL frame at first tick, then one source pixel changes, next grid tick sends the delta.
    private static (byte[] Full, FrameDecisionKind DeltaKind, byte[] Delta, int Index) RunOneChangedPixel(
        string panel, string? rom, int w, int h)
    {
        var clock = new Clock();
        var link = new SerialLink(panel, rom);
        var src = new Src { Img = Canvas(w, h, Marker) };
        var ctrl = new FramePipelineController(clock, () => TimeSpan.FromHours(12), link, new FrameDeviceSettings());

        ctrl.Start(src, 0);
        RunFor(clock, ctrl, 10);
        Assert.NotEmpty(link.Payloads);
        byte[] full = link.Payloads[0];
        Assert.Equal(FrameDecisionKind.Full, link.Kinds[0]);

        int index = IndexOfPixel(full, Marker);
        Assert.True(index >= 0, "marker pixel not found in FULL frame payload");

        src.Img = Canvas(w, h, Moved);
        RunFor(clock, ctrl, 1100);
        Assert.True(link.Kinds.Count >= 2, "no delta frame was sent after the source pixel changed");
        Assert.Equal(FrameDecisionKind.Delta, link.Kinds[1]);
        return (full, link.Kinds[1], link.Payloads[1], index);
    }

    // (a) wide-gate 88inch + ROM 1.90 -> raw 4-byte BGRA delta pixel.
    [Fact]
    public void Inch88_rom190_delta_sends_raw_4_byte_bgra_pixel()
    {
        var (_, _, delta, index) = RunOneChangedPixel("88inch", "1.90", 1920, 480);

        Assert.NotEmpty(delta);
        Assert.Equal(ExpectedSinglePixelDelta(index, Moved, raw: true), delta);
    }

    // (b) wide-gate 88inch + ROM 1.88 (below 1.89) -> compact 3-byte pixel.
    [Fact]
    public void Inch88_rom188_delta_sends_compact_3_byte_pixel()
    {
        var (_, _, delta, index) = RunOneChangedPixel("88inch", "1.88", 1920, 480);

        Assert.NotEmpty(delta);
        Assert.Equal(ExpectedSinglePixelDelta(index, Moved, raw: false), delta);
    }

    // (c) non-wide-gate 34inch (S01 model table: gate OFF) + ROM 1.90 -> compact 3-byte pixel.
    [Fact]
    public void Inch34_rom190_delta_sends_compact_3_byte_pixel_because_gate_is_off()
    {
        var (_, _, delta, index) = RunOneChangedPixel("34inch", "1.90", 480, 480);

        Assert.NotEmpty(delta);
        Assert.Equal(ExpectedSinglePixelDelta(index, Moved, raw: false), delta);
    }
}
