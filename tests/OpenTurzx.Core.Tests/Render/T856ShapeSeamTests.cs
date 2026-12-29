// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T856: IShapeRasterizer seam (cropped bar/ring/chart layers).
public class T856ShapeSeamTests
{
    private const int Size = 40;
    private const int ElementX = 10;
    private const int ElementY = 12;
    private const string Key = "test.value";

    private sealed class NoDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => new(1, 1, new uint[1]);
    }

    private sealed class Data : IRenderData
    {
        public double? GetValue(string key) => 60;

        public IReadOnlyList<double> GetHistory(string key) => new double[] { 1, 2, 3, 4, 5, 6, 7, 8 };
    }

    private sealed class Fake : ITextRasterizer, IShapeRasterizer
    {
        public Bgra32Image? Layer { get; init; }
        public int Calls { get; private set; }
        public IReadOnlyList<double>? Samples { get; private set; }
        public double Scale { get; private set; }

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => null;

        public Bgra32Image? DrawBar(OpenBarElement e, double rate) => Next();

        public Bgra32Image? DrawRing(OpenRingElement e, double rate) => Next();

        public Bgra32Image? DrawChart(OpenChartElement e, IReadOnlyList<double> samples, double scale)
        {
            Samples = samples.ToArray();
            Scale = scale;
            return Next();
        }

        private Bgra32Image? Next()
        {
            Calls++;
            return Layer;
        }
    }

    private static OpenBinding Binding(double max = 100, int history = 4) => new()
    {
        Key = Key,
        Sub = string.Empty,
        Min = 0,
        Max = max,
        History = history,
    };

    private static OpenElement Element(string kind, double rotation = 0, int alpha = 255)
    {
        OpenElement e = kind switch
        {
            "bar" => new OpenBarElement
            {
                Direction = "ltr", Length = 16, Thickness = 6, TrackVisible = true, TrackFilled = true,
                FillColor = "#FF0000", TrackColor = "#00FF00", FillAlpha = 255, TrackAlpha = 255,
            },
            "ring" => new OpenRingElement
            {
                Diameter = 16, Thickness = 4, Sweep = 360, TrackVisible = true,
                FillColor = "#FF0000", TrackColor = "#00FF00", FillAlpha = 255, TrackAlpha = 255,
            },
            _ => Chart(null, Binding()),
        };
        e.Kind = kind;
        e.Id = kind;
        e.Title = string.Empty;
        e.X = ElementX;
        e.Y = ElementY;
        e.Visible = true;
        e.Rotation = rotation;
        e.Alpha = alpha;
        e.Binding ??= Binding();
        return e;
    }

    private static OpenChartElement Chart(double? scale, OpenBinding binding) => new()
    {
        Kind = "chart", Id = "chart", Title = string.Empty, X = ElementX, Y = ElementY, Visible = true, Alpha = 255,
        Width = 16, Height = 20, ColumnWidth = 4, Scale = scale, NewestSide = "right",
        LineColor = "#FF0000", FillColor = "#00FF00", BorderColor = "#0000FF", LineWidth = 1, BorderWidth = 1,
        Binding = binding,
    };

    private static Bgra32Image Render(OpenElement e, ITextRasterizer? text) =>
        new OpenThemeRenderer(new NoDecoder(), text).Render(
            new OpenThemeDocument
            {
                SchemaVersion = "1.0",
                Name = "T856",
                Canvas = new OpenCanvas { Width = Size, Height = Size },
                Background = "#000000",
                Elements = new[] { e },
            },
            new Data(),
            new DateTime(2026, 1, 1));

    // 5x9 asymmetric pattern, every pixel distinct and opaque.
    private static uint[] Pattern() => Enumerable.Range(0, 45).Select(i => 0xFF000000u | (uint)(0x050301 * (i + 1))).ToArray();

    private static Bgra32Image Cropped() => new(5, 9, Pattern()) { OriginX = -3, OriginY = -2 };

    private static Bgra32Image CanvasSized()
    {
        var pixels = new uint[Size * Size];
        uint[] p = Pattern();
        for (int y = 0; y < 9; y++)
            for (int x = 0; x < 5; x++)
                pixels[(ElementY - 2 + y) * Size + ElementX - 3 + x] = p[y * 5 + x];
        return new(Size, Size, pixels) { OriginX = -ElementX, OriginY = -ElementY };
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("ring")]
    [InlineData("chart")]
    public void CroppedLayer_LandsAtElementPlusOrigin(string kind)
    {
        Bgra32Image frame = Render(Element(kind), new Fake { Layer = Cropped() });

        var expected = Enumerable.Repeat(0xFF000000u, Size * Size).ToArray();
        uint[] p = Pattern();
        for (int y = 0; y < 9; y++)
            for (int x = 0; x < 5; x++)
                expected[(ElementY - 2 + y) * Size + ElementX - 3 + x] = p[y * 5 + x];
        Assert.Equal(expected, frame.Pixels);
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("ring")]
    [InlineData("chart")]
    public void NullLayer_FallsBackToBuiltInPixels(string kind)
    {
        var fake = new Fake();
        Bgra32Image frame = Render(Element(kind), fake);

        Assert.Equal(1, fake.Calls);
        Assert.Equal(Render(Element(kind), null).Pixels, frame.Pixels);
        Assert.Contains(frame.Pixels, c => c != 0xFF000000u);
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("ring")]
    [InlineData("chart")]
    public void RotationAndAlpha_CroppedEqualsCanvasSized(string kind)
    {
        Bgra32Image cropped = Render(Element(kind, 90, 128), new Fake { Layer = Cropped() });
        Bgra32Image full = Render(Element(kind, 90, 128), new Fake { Layer = CanvasSized() });

        Assert.Equal(full.Pixels, cropped.Pixels);
        Assert.NotEqual(Render(Element(kind, 90, 128), null).Pixels, cropped.Pixels);
        Assert.Contains(cropped.Pixels, c => c != 0xFF000000u);
        Assert.NotEqual(Render(Element(kind), new Fake { Layer = Cropped() }).Pixels, cropped.Pixels);
    }

    [Theory]
    [InlineData(2.5, 100.0, 2.5)]
    [InlineData(null, 50.0, 0.4)]
    [InlineData(null, 0.0, 1.0)]
    public void Chart_GetsHistoryPlusOneSamplesAndScale(double? scale, double max, double expected)
    {
        var fake = new Fake { Layer = Cropped() };

        Render(Chart(scale, Binding(max, 4)), fake);

        Assert.Equal(new double[] { 4, 5, 6, 7, 8 }, fake.Samples);
        Assert.Equal(expected, fake.Scale, 10);
    }

    [Theory]
    [InlineData("#112233", -1, 0xFF112233u)]
    [InlineData("#80112233", -1, 0x80112233u)]
    [InlineData("#112233", 64, 0x40112233u)]
    [InlineData("#80112233", 0, 0x00112233u)]
    [InlineData("#80112233", 999, 0xFF112233u)]
    public void ShapeColour_Of(string colour, int alpha, uint expected) =>
        Assert.Equal(expected, ShapeColour.Of(colour, alpha));
}
