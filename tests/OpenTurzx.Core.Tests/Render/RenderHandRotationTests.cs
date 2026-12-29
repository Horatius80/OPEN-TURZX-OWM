// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 8 T35-T37: hand angle (3.10), hand pivot/anchor pixels (3.10), bar rotation about box centre (3.3).
// T35 asserts HandGeometry.AngleDegrees exactly. T36/T37 assert pixels through OpenThemeRenderer.Render
// with a fake decoder returning a solid 1x20 hand image and a fake data source.
public class RenderHandRotationTests
{
    private const uint Bg = 0xFF000000u;
    private const uint Fill = 0xFFFF0000u;
    private const uint Track = 0xFF00FF00u;
    private const uint HandColour = 0xFFFFFF00u;
    private const string Key = "test.rate";
    private static readonly DateTime LocalNow = new(2026, 11, 13, 0, 0, 15);

    private sealed class HandDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes)
        {
            var px = new uint[20];
            Array.Fill(px, HandColour);
            return new Bgra32Image(1, 20, px);
        }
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

    private static OpenHandElement Hand(string part, double startAngle, double sweep, bool smooth,
        int pivotX, int pivotY, int? anchorX, int? anchorY) => new()
    {
        Kind = "hand",
        Id = "hand1",
        Title = string.Empty,
        X = 0,
        Y = 0,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Binding = null,
        Source = "hand.png",
        Part = part,
        PivotX = pivotX,
        PivotY = pivotY,
        AnchorX = anchorX,
        AnchorY = anchorY,
        StartAngle = startAngle,
        Sweep = sweep,
        Smooth = smooth,
    };

    private static OpenBarElement Bar(int x, int y, int length, int thickness, double rotation, int borderWidth = 1) => new()
    {
        Kind = "bar",
        Id = "bar1",
        Title = string.Empty,
        X = x,
        Y = y,
        Visible = true,
        Alpha = 255,
        Rotation = rotation,
        Direction = "ltr",
        Length = length,
        Thickness = thickness,
        CornerRadius = 0,
        BorderWidth = borderWidth,
        TrackVisible = true,
        TrackFilled = true,
        FillColor = "#FF0000",
        TrackColor = "#00FF00",
        FillAlpha = 255,
        TrackAlpha = 255,
        Gradient = null,
        Segments = null,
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
        Name = "RenderHandRotation",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 300, Height = 300 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = elements,
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["hand.png"] = new byte[] { 0x89 } },
    };

    private static Bgra32Image Render(OpenThemeDocument doc, FakeData data) =>
        new OpenThemeRenderer(new HandDecoder()).Render(doc, data, LocalNow);

    private static (int Count, int MinX, int MaxX, int MinY, int MaxY) Extents(Bgra32Image f, uint background)
    {
        int count = 0, minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        for (int y = 0; y < f.Height; y++)
        {
            for (int x = 0; x < f.Width; x++)
            {
                if (f.GetPixel(x, y) == background) continue;
                count++;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }
        return (count, minX, maxX, minY, maxY);
    }

    // T35: angle clockwise from 12 o'clock = startAngle + rate x sweep (3.10). Exact values.
    [Fact]
    public void T35_Hand_Second_At15s_Is90Degrees()
    {
        double angle = HandGeometry.AngleDegrees("second", new DateTime(2026, 11, 13, 0, 0, 15), 0, 360, false);
        Assert.Equal(90.0, angle, 6);
    }

    [Fact]
    public void T35_Hand_Minute_At30m_Is180Degrees()
    {
        double angle = HandGeometry.AngleDegrees("minute", new DateTime(2026, 11, 13, 0, 30, 0), 0, 360, false);
        Assert.Equal(180.0, angle, 6);
    }

    [Fact]
    public void T35_Hand_Hour_At3h_Is90Degrees()
    {
        double angle = HandGeometry.AngleDegrees("hour", new DateTime(2026, 11, 13, 3, 0, 0), 0, 360, false);
        Assert.Equal(90.0, angle, 6);
    }

    [Fact]
    public void T35_Hand_Hour_At15h_Is90Degrees_TwelveHourWrap()
    {
        double angle = HandGeometry.AngleDegrees("hour", new DateTime(2026, 11, 13, 15, 0, 0), 0, 360, false);
        Assert.Equal(90.0, angle, 6);
    }

    [Fact]
    public void T35_Hand_Hour_Smooth_At0330_Is105Degrees()
    {
        // hour = 3 + 30/60 = 3.5; 3.5 / 12 x 360 = 105.
        double angle = HandGeometry.AngleDegrees("hour", new DateTime(2026, 11, 13, 3, 30, 0), 0, 360, true);
        Assert.Equal(105.0, angle, 6);
    }

    [Fact]
    public void T35_Hand_Hour_NotSmooth_At0330_Is90Degrees_IntegerFieldsOnly()
    {
        // smooth false: integer hour field only (3), so the 30 minutes are ignored.
        double angle = HandGeometry.AngleDegrees("hour", new DateTime(2026, 11, 13, 3, 30, 0), 0, 360, false);
        Assert.Equal(90.0, angle, 6);
    }

    // T35 smooth second: 15.5 s of 60 s x 360 = 93 degrees.
    [Fact]
    public void T35_Hand_Second_Smooth_At15s500ms_Is93Degrees()
    {
        double angle = HandGeometry.AngleDegrees("second", new DateTime(2026, 11, 13, 0, 0, 15, 500), 0, 360, true);
        Assert.Equal(93.0, angle, 6);
    }

    // T36: 1x20 hand, anchor pixel (0,19) (bottom pixel, pixel centre on pivot), pivot (50,50), angle 90
    // (second 15 of 60, sweep 360). Image pixels cover x 50..69 on row 50.
    [Fact]
    public void T36_Hand_Pivot50x50_Anchor0x19_Angle90_ImagePixelsCoverX50To69OnRow50()
    {
        OpenHandElement hand = Hand("second", 0, 360, false, pivotX: 50, pivotY: 50, anchorX: 0, anchorY: 19);

        Bgra32Image frame = Render(Doc(hand), new FakeData());

        (int count, int minX, int maxX, int minY, int maxY) = Extents(frame, Bg);
        Assert.Equal(20, count);
        Assert.Equal(50, minX);
        Assert.Equal(69, maxX);
        Assert.Equal(50, minY);
        Assert.Equal(50, maxY);
        Assert.Equal(HandColour, frame.GetPixel(60, 50));
        Assert.Equal(Bg, frame.GetPixel(49, 50));
        Assert.Equal(Bg, frame.GetPixel(70, 50));
    }

    // T37: bar L=40 T=10 at (30,30), rotation 90 about box centre (50,35) (3.3).
    // Rotated box is 10 wide x 40 tall: x 45..54, y 15..54 = 400 px. Full rate so the box is all fill.
    [Fact]
    public void T37_Bar_Rotation90_AboutBoxCentre50x35_ExtentsX45To54Y15To54()
    {
        OpenBarElement bar = Bar(30, 30, 40, 10, rotation: 90, borderWidth: 0);

        Bgra32Image frame = Render(Doc(bar), new FakeData().Set(Key, 100));

        (int count, int minX, int maxX, int minY, int maxY) = Extents(frame, Bg);
        Assert.Equal(400, count);
        Assert.Equal(45, minX);
        Assert.Equal(54, maxX);
        Assert.Equal(15, minY);
        Assert.Equal(54, maxY);
        Assert.Equal(Fill, frame.GetPixel(50, 35));
        Assert.Equal(Fill, frame.GetPixel(50, 20));
        Assert.Equal(Fill, frame.GetPixel(50, 50));
        Assert.Equal(Bg, frame.GetPixel(35, 35)); // unrotated box area is now empty
        Assert.Equal(Bg, frame.GetPixel(60, 35));
        Assert.Equal(Bg, frame.GetPixel(50, 10));
    }
}
