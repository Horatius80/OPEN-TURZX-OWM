// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 8 T28-T31 (ring): basic geometry, truncation, start + reverse, segments.
// Values come from a fake IRenderData; rate = clamp((value - min) / (max - min), 0, 1), min 0, max 100.
// Colours are explicit: fill #FF0000, track #00FF00, background #000000 (all opaque).
// Angles are clockwise from 12 o'clock. Samples are taken at the stroke mid-radius; Probe picks the
// pixel whose centre angle is closest to the requested angle and asserts its margin to every boundary.
public class RenderRingTests
{
    private const uint Bg = 0xFF000000u;
    private const uint Fill = 0xFFFF0000u;
    private const uint Track = 0xFF00FF00u;
    private const string Key = "test.rate";

    private sealed class SolidDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => new(1, 1, new uint[] { 0xFFFFFFFFu });
    }

    private sealed class FakeData : IRenderData
    {
        private readonly Dictionary<string, double> _values = new(StringComparer.Ordinal);

        public FakeData Set(string key, double value)
        {
            _values[key] = value;
            return this;
        }

        public double? GetValue(string key) => _values.TryGetValue(key, out double v) ? v : null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private static OpenRingElement Ring(
        int x,
        int y,
        int diameter,
        int thickness,
        double startAngle,
        double sweep,
        bool reverse,
        OpenRingSegments? segments = null) => new()
    {
        Kind = "ring",
        Id = "ring1",
        Title = string.Empty,
        X = x,
        Y = y,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Diameter = diameter,
        Thickness = thickness,
        StartAngle = startAngle,
        Sweep = sweep,
        Reverse = reverse,
        RoundCaps = false,
        TrackVisible = true,
        FillColor = "#FF0000",
        TrackColor = "#00FF00",
        FillAlpha = 255,
        TrackAlpha = 255,
        Gradient = null,
        Segments = segments,
        Border = false,
        Binding = new OpenBinding
        {
            Key = Key,
            Sub = string.Empty,
            Min = 0,
            Max = 100,
            Invert = false,
            Decimals = null,
            Unit = null,
            ShowUnit = false,
        },
    };

    private static OpenThemeDocument Doc(params OpenElement[] elements) => new()
    {
        SchemaVersion = "1.0",
        Name = "RenderRing",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 160, Height = 160 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = elements,
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private static Bgra32Image RenderRing(OpenRingElement ring, double value) =>
        new OpenThemeRenderer(new SolidDecoder())
            .Render(Doc(ring), new FakeData().Set(Key, value), new DateTime(2026, 11, 13, 12, 0, 0));

    // Clockwise angle from 12 o'clock of a pixel centre offset (dx, dy) with y pointing down.
    private static double CentreAngle(double dx, double dy)
    {
        double a = Math.Atan2(dx, -dy) * 180.0 / Math.PI;
        return ((a % 360.0) + 360.0) % 360.0;
    }

    private static double AngularDistance(double a, double b)
    {
        double d = Math.Abs((((a - b) % 360.0) + 360.0) % 360.0);
        return Math.Min(d, 360.0 - d);
    }

    // Returns the pixel at mid-radius whose centre angle is nearest to deg. Asserts that the probe
    // sits at least minMargin degrees from every listed boundary (edge-ambiguity guard).
    private static (int X, int Y) Probe(double c, double rMid, double deg, double minMargin, params double[] boundaries)
    {
        int lo = (int)Math.Floor(c - rMid - 3);
        int hi = (int)Math.Ceiling(c + rMid + 3);
        (int X, int Y) best = (-1, -1);
        double bestErr = double.MaxValue;

        for (int y = lo; y <= hi; y++)
        {
            for (int x = lo; x <= hi; x++)
            {
                double dx = x + 0.5 - c;
                double dy = y + 0.5 - c;
                double r = Math.Sqrt((dx * dx) + (dy * dy));
                if (Math.Abs(r - rMid) > 2.0)
                {
                    continue;
                }

                double err = AngularDistance(CentreAngle(dx, dy), deg);
                if (err < bestErr)
                {
                    bestErr = err;
                    best = (x, y);
                }
            }
        }

        Assert.True(bestErr < 1.0, $"no mid-radius pixel near {deg} deg (nearest error {bestErr:F2})");
        double angle = CentreAngle(best.X + 0.5 - c, best.Y + 0.5 - c);
        foreach (double b in boundaries)
        {
            double margin = AngularDistance(angle, b);
            Assert.True(margin >= minMargin, $"probe {deg} deg at pixel ({best.X},{best.Y}) is {margin:F2} deg from boundary {b} (min {minMargin})");
        }

        return best;
    }

    // ---- T28: basic geometry -------------------------------------------------------------------

    [Fact]
    public void T28_Ring_Sweep360_Rate05_FillFirst180Clockwise_SpecPixels()
    {
        // Box (20,20,100,100), thickness 10 (effective 11), startAngle 0, sweep 360, rate 0.5 -> fill sweep 180.
        Bgra32Image frame = RenderRing(Ring(20, 20, 100, 10, 0, 360, reverse: false), 50);

        Assert.Equal(Fill, frame.GetPixel(105, 105));  // 135 deg, in fill
        Assert.Equal(Track, frame.GetPixel(35, 105));  // 225 deg, in track beyond fill
        Assert.Equal(Fill, frame.GetPixel(120, 70));   // 90 deg, in fill
        Assert.Equal(Track, frame.GetPixel(20, 70));   // 270 deg, in track beyond fill
        Assert.Equal(Bg, frame.GetPixel(70, 70));      // ring centre, background
    }

    // ---- T29: truncation -----------------------------------------------------------------------

    [Fact]
    public void T29_Ring_Sweep270_Rate0333_FillSweep89()
    {
        // trunc(270 x 0.333) = trunc(89.91) = 89: fill 0..89 deg, track 89..270 deg, background beyond 270.
        Bgra32Image frame = RenderRing(Ring(20, 20, 100, 10, 0, 270, reverse: false), 33.3);

        Assert.Equal(Fill, frame.GetPixel(Probe(70, 50, 85, 2.0, 0, 89).X, Probe(70, 50, 85, 2.0, 0, 89).Y));
        (int X, int Y) track92 = Probe(70, 50, 92, 2.0, 89, 270);
        Assert.Equal(Track, frame.GetPixel(track92.X, track92.Y));
        (int X, int Y) track200 = Probe(70, 50, 200, 2.0, 0, 270);
        Assert.Equal(Track, frame.GetPixel(track200.X, track200.Y));
        (int X, int Y) bg275 = Probe(70, 50, 275, 2.0, 270);
        Assert.Equal(Bg, frame.GetPixel(bg275.X, bg275.Y));
    }

    [Fact]
    public void T29_Ring_Sweep270_Rate1_FillSweep270()
    {
        Bgra32Image frame = RenderRing(Ring(20, 20, 100, 10, 0, 270, reverse: false), 100);

        (int X, int Y) fill5 = Probe(70, 50, 5, 2.0, 0, 270);
        Assert.Equal(Fill, frame.GetPixel(fill5.X, fill5.Y));
        (int X, int Y) fill265 = Probe(70, 50, 265, 2.0, 270);
        Assert.Equal(Fill, frame.GetPixel(fill265.X, fill265.Y));
        (int X, int Y) bg275 = Probe(70, 50, 275, 2.0, 270);
        Assert.Equal(Bg, frame.GetPixel(bg275.X, bg275.Y));

        // Every mid-radius sample inside the 270 deg arc is fill: no track is visible.
        var inArc = Enumerable.Range(0, 26).Select(i => 15 + (i * 10)).ToList();
        Assert.Equal(26, inArc.Count);
        foreach (int deg in inArc)
        {
            (int X, int Y) p = Probe(70, 50, deg, 2.0, 0, 270);
            Assert.Equal(Fill, frame.GetPixel(p.X, p.Y));
        }
    }

    [Fact]
    public void T29_Ring_Sweep270_Rate0_NoFillPixels()
    {
        Bgra32Image frame = RenderRing(Ring(20, 20, 100, 10, 0, 270, reverse: false), 0);

        var samples = Enumerable.Range(0, 26).Select(i => 15 + (i * 10)).ToList();
        Assert.Equal(26, samples.Count);
        int fillCount = 0;
        int trackCount = 0;
        foreach (int deg in samples)
        {
            (int X, int Y) p = Probe(70, 50, deg, 2.0, 0, 270);
            uint px = frame.GetPixel(p.X, p.Y);
            if (px == Fill)
            {
                fillCount++;
            }

            if (px == Track)
            {
                trackCount++;
            }
        }

        Assert.Equal(0, fillCount);
        Assert.Equal(26, trackCount);
    }

    // ---- T30: start angle and reverse ----------------------------------------------------------

    [Fact]
    public void T30_Ring_StartAngle90_Sweep180_Rate05_Forward_FillFirst90FromThreeToSix()
    {
        // Fill 90..180 deg (3 o'clock to 6 o'clock); track 90..270; background outside the arc.
        Bgra32Image frame = RenderRing(Ring(20, 20, 100, 10, 90, 180, reverse: false), 50);

        (int X, int Y) f100 = Probe(70, 50, 100, 2.0, 90, 180);
        Assert.Equal(Fill, frame.GetPixel(f100.X, f100.Y));
        (int X, int Y) f135 = Probe(70, 50, 135, 2.0, 90, 180);
        Assert.Equal(Fill, frame.GetPixel(f135.X, f135.Y));
        (int X, int Y) f170 = Probe(70, 50, 170, 2.0, 90, 180);
        Assert.Equal(Fill, frame.GetPixel(f170.X, f170.Y));
        (int X, int Y) t200 = Probe(70, 50, 200, 2.0, 180, 270);
        Assert.Equal(Track, frame.GetPixel(t200.X, t200.Y));
        (int X, int Y) t250 = Probe(70, 50, 250, 2.0, 180, 270);
        Assert.Equal(Track, frame.GetPixel(t250.X, t250.Y));
        (int X, int Y) bg80 = Probe(70, 50, 80, 2.0, 90);
        Assert.Equal(Bg, frame.GetPixel(bg80.X, bg80.Y));
        (int X, int Y) bg280 = Probe(70, 50, 280, 2.0, 270);
        Assert.Equal(Bg, frame.GetPixel(bg280.X, bg280.Y));
    }

    [Fact]
    public void T30_Ring_StartAngle90_Sweep180_Rate05_Reverse_FillLast90SixToNine()
    {
        // Reverse: fill is the last 90 deg of the arc, 180..270 (6 o'clock to 9 o'clock); track 90..180.
        Bgra32Image frame = RenderRing(Ring(20, 20, 100, 10, 90, 180, reverse: true), 50);

        (int X, int Y) f200 = Probe(70, 50, 200, 2.0, 180, 270);
        Assert.Equal(Fill, frame.GetPixel(f200.X, f200.Y));
        (int X, int Y) f250 = Probe(70, 50, 250, 2.0, 180, 270);
        Assert.Equal(Fill, frame.GetPixel(f250.X, f250.Y));
        (int X, int Y) t100 = Probe(70, 50, 100, 2.0, 90, 180);
        Assert.Equal(Track, frame.GetPixel(t100.X, t100.Y));
        (int X, int Y) t135 = Probe(70, 50, 135, 2.0, 90, 180);
        Assert.Equal(Track, frame.GetPixel(t135.X, t135.Y));
        (int X, int Y) t170 = Probe(70, 50, 170, 2.0, 90, 180);
        Assert.Equal(Track, frame.GetPixel(t170.X, t170.Y));
        (int X, int Y) bg80 = Probe(70, 50, 80, 2.0, 90);
        Assert.Equal(Bg, frame.GetPixel(bg80.X, bg80.Y));
        (int X, int Y) bg280 = Probe(70, 50, 280, 2.0, 270);
        Assert.Equal(Bg, frame.GetPixel(bg280.X, bg280.Y));
    }

    // ---- T31: segments -------------------------------------------------------------------------

    [Fact]
    public void T31_Ring_Segments_Arc15Gap4_Rate1_BlocksEvery19Deg()
    {
        // Box (5,5,150,150) so the mid-radius is 75 px and angular quantisation stays small.
        // Blocks [19k, 19k+15) for k = 0..18; block 18 is 342..357 (full); gaps 15..19, 34..38, ...
        // Gap pixels show background: track blocks follow the same pattern (sec 3.5).
        var segments = new OpenRingSegments { Arc = 15, Gap = 4 };
        Bgra32Image frame = RenderRing(Ring(5, 5, 150, 10, 0, 360, reverse: false, segments: segments), 100);

        (int X, int Y) f5 = Probe(80, 75, 5, 2.0, 0, 15);
        Assert.Equal(Fill, frame.GetPixel(f5.X, f5.Y));
        (int X, int Y) f25 = Probe(80, 75, 25, 2.0, 19, 34);
        Assert.Equal(Fill, frame.GetPixel(f25.X, f25.Y));
        (int X, int Y) g17 = Probe(80, 75, 17, 1.5, 15, 19);
        Assert.Equal(Bg, frame.GetPixel(g17.X, g17.Y));
        (int X, int Y) g36 = Probe(80, 75, 36, 1.5, 34, 38);
        Assert.Equal(Bg, frame.GetPixel(g36.X, g36.Y));
        (int X, int Y) f345 = Probe(80, 75, 345, 2.0, 342, 357);
        Assert.Equal(Fill, frame.GetPixel(f345.X, f345.Y));
        (int X, int Y) f352 = Probe(80, 75, 352, 2.0, 342, 357);
        Assert.Equal(Fill, frame.GetPixel(f352.X, f352.Y));
    }
}
