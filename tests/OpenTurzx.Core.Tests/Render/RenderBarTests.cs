// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 8 T22-T27 (bar): ltr fill, rounding, 4 directions, corner exception, segments, invert.
// Values come from a fake IRenderData; rate = clamp((value - min) / (max - min), 0, 1), min 0, max 100.
// Colours are explicit: fill #FF0000, track #00FF00, background #000000 (all opaque).
public class RenderBarTests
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

    private static OpenBarElement Bar(
        string direction,
        int x,
        int y,
        int length,
        int thickness,
        int cornerRadius = 0,
        bool invert = false,
        OpenBarSegments? segments = null) => new()
    {
        Kind = "bar",
        Id = "bar1",
        Title = string.Empty,
        X = x,
        Y = y,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Direction = direction,
        Length = length,
        Thickness = thickness,
        CornerRadius = cornerRadius,
        BorderWidth = 1,
        TrackVisible = true,
        TrackFilled = true,
        FillColor = "#FF0000",
        TrackColor = "#00FF00",
        FillAlpha = 255,
        TrackAlpha = 255,
        Gradient = null,
        Segments = segments,
        Binding = new OpenBinding
        {
            Key = Key,
            Sub = string.Empty,
            Min = 0,
            Max = 100,
            Invert = invert,
            Decimals = null,
            Unit = null,
            ShowUnit = false,
        },
    };

    private static OpenThemeDocument Doc(params OpenElement[] elements) => new()
    {
        SchemaVersion = "1.0",
        Name = "RenderBar",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 300, Height = 300 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = elements,
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private static Bgra32Image RenderBar(OpenBarElement bar, double value) =>
        new OpenThemeRenderer(new SolidDecoder())
            .Render(Doc(bar), new FakeData().Set(Key, value), new DateTime(2026, 11, 13, 12, 0, 0));

    [Fact]
    public void T22_Bar_Ltr_HalfRate_FillCoversX0To99_Y0To9_TrackBeyond()
    {
        // L=200, T=10 at (0,0), rate 0.5 (value 50 of 0..100).
        Bgra32Image frame = RenderBar(Bar("ltr", 0, 0, 200, 10), 50);

        Assert.Equal(Fill, frame.GetPixel(0, 0));
        Assert.Equal(Fill, frame.GetPixel(0, 9));
        Assert.Equal(Fill, frame.GetPixel(99, 5));
        Assert.Equal(Fill, frame.GetPixel(99, 0));
        Assert.Equal(Fill, frame.GetPixel(99, 9));
        Assert.Equal(Track, frame.GetPixel(100, 5));
    }

    [Fact]
    public void T23_Bar_Rounding_Rate0333_FillWidthTruncatesTo66()
    {
        // L=200, rate 0.333 -> trunc(66.6) = 66: fill x 0..65, track from x 66.
        Bgra32Image frame = RenderBar(Bar("ltr", 0, 0, 200, 10), 33.3);

        Assert.Equal(Fill, frame.GetPixel(65, 5));
        Assert.Equal(Track, frame.GetPixel(66, 5));
    }

    [Fact]
    public void T23_Bar_Rounding_Rate0_HasNoFillPixels()
    {
        Bgra32Image frame = RenderBar(Bar("ltr", 0, 0, 200, 10), 0);

        Assert.Equal(Track, frame.GetPixel(0, 5));
        Assert.Equal(Track, frame.GetPixel(99, 5));
        Assert.Equal(0, Enumerable.Range(0, 200).Count(x => frame.GetPixel(x, 5) == Fill));
    }

    [Fact]
    public void T23_Bar_Rounding_Rate1_FillWidthIs200()
    {
        Bgra32Image frame = RenderBar(Bar("ltr", 0, 0, 200, 10), 100);

        Assert.Equal(Fill, frame.GetPixel(199, 5));
        Assert.Equal(Track, frame.GetPixel(200, 5));
    }

    [Fact]
    public void T24_Bar_Rtl_Origin10_Rate025_FillX160To209()
    {
        // Box (10,10), L=200, T=10, rate 0.25 -> F=50; rtl fill x+L-F .. x+L-1.
        Bgra32Image frame = RenderBar(Bar("rtl", 10, 10, 200, 10), 25);

        Assert.Equal(Fill, frame.GetPixel(160, 15));
        Assert.Equal(Fill, frame.GetPixel(209, 15));
        Assert.Equal(Track, frame.GetPixel(159, 15));
    }

    [Fact]
    public void T24_Bar_Ltr_Origin10_Rate025_FillX10To59()
    {
        Bgra32Image frame = RenderBar(Bar("ltr", 10, 10, 200, 10), 25);

        Assert.Equal(Fill, frame.GetPixel(10, 15));
        Assert.Equal(Fill, frame.GetPixel(59, 15));
        Assert.Equal(Track, frame.GetPixel(60, 15));
    }

    [Fact]
    public void T24_Bar_Ttb_Origin10_Rate025_FillY10To59_X10To19()
    {
        // Vertical box is T x L = 10 x 200.
        Bgra32Image frame = RenderBar(Bar("ttb", 10, 10, 200, 10), 25);

        Assert.Equal(Fill, frame.GetPixel(15, 10));
        Assert.Equal(Fill, frame.GetPixel(15, 59));
        Assert.Equal(Track, frame.GetPixel(15, 60));
    }

    [Fact]
    public void T24_Bar_Btt_Origin10_Rate025_FillY160To209_X10To19()
    {
        Bgra32Image frame = RenderBar(Bar("btt", 10, 10, 200, 10), 25);

        Assert.Equal(Fill, frame.GetPixel(15, 160));
        Assert.Equal(Fill, frame.GetPixel(15, 209));
        Assert.Equal(Track, frame.GetPixel(15, 159));
    }

    [Fact]
    public void T25_Bar_CornerRadius4_Rate005_FillWidthIs16NotTen()
    {
        // rate 0.05 normally gives F=10; with cornerRadius > 0 and 0 < rate < 0.08, F = trunc(200 x 0.08) = 16.
        Bgra32Image frame = RenderBar(Bar("ltr", 0, 0, 200, 10, cornerRadius: 4), 5);

        Assert.Equal(Fill, frame.GetPixel(15, 5));
        Assert.Equal(Track, frame.GetPixel(16, 5));
    }

    [Fact]
    public void T25_Bar_CornerRadius0_Rate005_FillWidthIsTen()
    {
        Bgra32Image frame = RenderBar(Bar("ltr", 0, 0, 200, 10, cornerRadius: 0), 5);

        Assert.Equal(Fill, frame.GetPixel(9, 5));
        Assert.Equal(Track, frame.GetPixel(10, 5));
    }

    [Fact]
    public void T26_Bar_Segments_TrackOnly_NineBlocksStartingEvery12Px()
    {
        // L=100, segments {length 10, gap 2}, rate 0 (track only). Blocks start 0,12,...,96; last block 96..99 (width 4).
        var segments = new OpenBarSegments { Length = 10, Gap = 2 };
        Bgra32Image frame = RenderBar(Bar("ltr", 0, 0, 100, 10, segments: segments), 0);

        for (int k = 0; k < 9; k++)
        {
            Assert.Equal(Track, frame.GetPixel(k * 12, 5));
        }

        for (int k = 0; k < 8; k++)
        {
            Assert.Equal(Bg, frame.GetPixel(k * 12 + 10, 5));
            Assert.Equal(Bg, frame.GetPixel(k * 12 + 11, 5));
        }

        Assert.Equal(Bg, frame.GetPixel(10, 5));
        Assert.Equal(Bg, frame.GetPixel(11, 5));
        Assert.Equal(Track, frame.GetPixel(12, 5));
        Assert.Equal(Track, frame.GetPixel(99, 5));

        // 9 blocks: 8 x 10 px + last 4 px = 84 track pixels in x 0..99 on row 5.
        Assert.Equal(84, Enumerable.Range(0, 100).Count(x => frame.GetPixel(x, 5) == Track));
    }

    [Fact]
    public void T27_Bar_Invert_Value25_SameFrameAsValue75Without()
    {
        Bgra32Image inverted = RenderBar(Bar("ltr", 0, 0, 200, 10, invert: true), 25);
        Bgra32Image plain = RenderBar(Bar("ltr", 0, 0, 200, 10, invert: false), 75);

        // Non-vacuous: rate 0.75 -> F=150, so the boundary is fill at 149 and track at 150.
        Assert.Equal(Fill, inverted.GetPixel(149, 5));
        Assert.Equal(Track, inverted.GetPixel(150, 5));
        Assert.Equal(Fill, plain.GetPixel(149, 5));
        Assert.Equal(Track, plain.GetPixel(150, 5));
        Assert.True(inverted.Pixels.AsSpan().SequenceEqual(plain.Pixels.AsSpan()), "inverted frame differs from plain frame");
    }
}
