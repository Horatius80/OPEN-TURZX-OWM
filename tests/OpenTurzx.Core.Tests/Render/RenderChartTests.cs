// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 8 T32-T34 (chart): vertex lists (newest left/right), clamp to box, fill + border.
// Samples come from a fake IRenderData history (oldest first). Canvas background #000000.
public class RenderChartTests
{
    private const uint Bg = 0xFF000000u;
    private const uint Line = 0xFFFF0000u;
    private const uint Fill = 0xFF00FF00u;
    private const uint Border = 0xFF0000FFu;
    private const string Key = "test.history";

    private sealed class SolidDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => new(1, 1, new uint[] { 0xFFFFFFFFu });
    }

    private sealed class FakeData : IRenderData
    {
        private readonly Dictionary<string, IReadOnlyList<double>> _history = new(StringComparer.Ordinal);

        public FakeData SetHistory(string key, params double[] samples)
        {
            _history[key] = samples;
            return this;
        }

        public double? GetValue(string key) => null;

        public IReadOnlyList<double> GetHistory(string key) =>
            _history.TryGetValue(key, out IReadOnlyList<double>? h) ? h : Array.Empty<double>();
    }

    private static OpenChartElement Chart(
        int x,
        int y,
        int columnWidth,
        double? scale,
        string newestSide,
        int historyCount,
        int lineWidth,
        string fillColor,
        int borderWidth,
        string borderColor) => new()
    {
        Kind = "chart",
        Id = "chart1",
        Title = string.Empty,
        X = x,
        Y = y,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Width = 30,
        Height = 100,
        ColumnWidth = columnWidth,
        Scale = scale,
        NewestSide = newestSide,
        LineColor = "#FF0000",
        FillColor = fillColor,
        BorderColor = borderColor,
        LineWidth = lineWidth,
        BorderWidth = borderWidth,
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
            Fahrenheit = false,
            History = historyCount,
        },
    };

    private static OpenThemeDocument Doc(int w, int h, params OpenElement[] elements) => new()
    {
        SchemaVersion = "1.0",
        Name = "RenderChart",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = w, Height = h },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = elements,
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private static Bgra32Image RenderChart(int w, int h, OpenChartElement chart, params double[] samples) =>
        new OpenThemeRenderer(new SolidDecoder())
            .Render(Doc(w, h, chart), new FakeData().SetHistory(Key, samples), new DateTime(2026, 11, 13, 12, 0, 0));

    // T32: vertex lists for box (0,0,30,100), columnWidth 10, scale 1, samples oldest first 0,50,100.
    [Fact]
    public void T32_NewestLeft_VerticesExact()
    {
        var samples = new List<double> { 0, 50, 100 };
        (int X, int Y)[] v = ChartGeometry.Vertices((0, 0, 30, 100), 10, 1.0, samples, "left");

        Assert.Equal(3, v.Length);
        Assert.Equal((20, 100), v[0]);
        Assert.Equal((10, 50), v[1]);
        Assert.Equal((0, 0), v[2]);
    }

    [Fact]
    public void T32_NewestRight_VerticesExact()
    {
        var samples = new List<double> { 0, 50, 100 };
        (int X, int Y)[] v = ChartGeometry.Vertices((0, 0, 30, 100), 10, 1.0, samples, "right");

        Assert.Equal(3, v.Length);
        Assert.Equal((10, 100), v[0]);
        Assert.Equal((20, 50), v[1]);
        Assert.Equal((30, 0), v[2]);
    }

    // T33: samples above the top (150) clamp to Y = 0; negative samples clamp to the bottom Y = 100.
    // Line width 4 centred on the clamped baseline; pixel (5, 0) / (5, 99) must be line colour.
    [Fact]
    public void T33_ClampTop_SampleAboveMax_LineAtTopRow()
    {
        var chart = Chart(0, 0, 10, 1.0, "left", 2, 4, "#00000000", 0, "#00000000");
        Bgra32Image img = RenderChart(40, 120, chart, 150, 150);

        Assert.Equal(Line, img.GetPixel(5, 0));
        Assert.Equal(Bg, img.GetPixel(5, 50));
    }

    [Fact]
    public void T33_ClampBottom_NegativeSample_LineAtBottomRow()
    {
        var chart = Chart(0, 0, 10, 1.0, "left", 2, 4, "#00000000", 0, "#00000000");
        Bgra32Image img = RenderChart(40, 120, chart, -50, -50);

        Assert.Equal(Line, img.GetPixel(5, 99));
        Assert.Equal(Bg, img.GetPixel(5, 50));
    }

    // T34: constant samples 100,100,100 at scale 1 in box (0,20,30,100): line at Y = 20.
    // Fill (#00FF00) lies below the line inside the box; background lies above it.
    [Fact]
    public void T34_Fill_BelowLineIsFillColour_AboveLineIsBackground()
    {
        var chart = Chart(0, 20, 10, 1.0, "left", 3, 2, "#FF00FF00", 0, "#00000000");
        Bgra32Image img = RenderChart(60, 140, chart, 100, 100, 100);

        Assert.Equal(Fill, img.GetPixel(5, 22));
        Assert.Equal(Bg, img.GetPixel(5, 16));
    }

    // T34: border width 2 draws a 2 px frame on the inside edge of the box (right side columns 28, 29).
    [Fact]
    public void T34_Border_TwoPixelFrameOnBoxEdge()
    {
        var chart = Chart(0, 20, 10, 1.0, "left", 3, 2, "#00000000", 2, "#FF0000FF");
        Bgra32Image img = RenderChart(60, 140, chart, 100, 100, 100);

        Assert.Equal(Border, img.GetPixel(29, 60));
        Assert.Equal(Border, img.GetPixel(28, 60));
        Assert.Equal(Bg, img.GetPixel(27, 60));
    }
}
