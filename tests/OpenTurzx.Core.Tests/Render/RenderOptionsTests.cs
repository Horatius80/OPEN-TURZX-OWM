// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 3.8 (Fahrenheit: F = 32 + C * 1.8 before rounding, "°F"), S06 2.3 (Fahrenheit only for cpu.temp,
// gpu.temp, disk.temp; bar min/max in displayed units), S08 SCOPE11 (element flag forces F), S08 4.5 / SCOPE8
// (per-session FrameRenderOptions reach the renderer through OptionsRenderData).
// Text is captured by a recording rasterizer and bars are compared by rendered frame pixels. No screen capture.
public class RenderOptionsTests
{
    private const uint Bg = 0xFF000000u;
    private const uint Fill = 0xFFFF0000u;
    private const uint Track = 0xFF00FF00u;
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0);

    private sealed class RecordingRasterizer : ITextRasterizer
    {
        public List<string> Texts { get; } = new();

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            Texts.Add(text);
            int w = Math.Max(1, text.Length * 6);
            var pixels = new uint[w * 10];
            Array.Fill(pixels, argb);
            return new Bgra32Image(w, 10, pixels);
        }
    }

    private sealed class SolidDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes)
        {
            var pixels = new uint[20 * 20];
            Array.Fill(pixels, 0xFFFF0000u);
            return new Bgra32Image(20, 20, pixels);
        }
    }

    private sealed class FakeData : IRenderData
    {
        private readonly Dictionary<string, double> _values = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyList<double>> _history = new(StringComparer.Ordinal);

        public FakeData History(string key, params double[] values)
        {
            _history[key] = values;
            return this;
        }

        public FakeData Set(string key, double value)
        {
            _values[key] = value;
            return this;
        }

        public double? GetValue(string key) => _values.TryGetValue(key, out double v) ? v : null;
        public IReadOnlyList<double> GetHistory(string key) =>
            _history.TryGetValue(key, out IReadOnlyList<double>? h) ? h : Array.Empty<double>();
    }

    private static OpenFont Font() => new()
    {
        Family = "Segoe UI",
        Fallback = Array.Empty<string>(),
        FontAsset = null,
        Size = 24,
        Bold = false,
        LetterSpacing = 0,
        Align = "left",
        Color = "#FFFFFF",
    };

    private static OpenBinding Bind(string key, double min = 0, double max = 100, bool showUnit = true, string? unit = null, bool fahrenheit = false, int? decimals = null, int history = 0) => new()
    {
        Key = key,
        Sub = string.Empty,
        Min = min,
        Max = max,
        Invert = false,
        Decimals = decimals,
        Unit = unit,
        ShowUnit = showUnit,
        Fahrenheit = fahrenheit,
        History = history,
    };

    private static OpenLabelElement Label(string id, OpenBinding? binding, string text = "") => new()
    {
        Kind = "label",
        Id = id,
        Title = string.Empty,
        Text = text,
        Font = Font(),
        X = 0,
        Y = 0,
        Width = 120,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Binding = binding,
    };

    private static OpenBarElement Bar(OpenBinding binding) => new()
    {
        Kind = "bar",
        Id = "bar1",
        Title = string.Empty,
        X = 0,
        Y = 0,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Direction = "ltr",
        Length = 100,
        Thickness = 10,
        CornerRadius = 0,
        BorderWidth = 0,
        TrackVisible = true,
        TrackFilled = true,
        FillColor = "#FF0000",
        TrackColor = "#00FF00",
        FillAlpha = 255,
        TrackAlpha = 255,
        Gradient = null,
        Binding = binding,
    };

    private static OpenThemeDocument Doc(params OpenElement[] elements)
    {
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["red.png"] = Encoding.ASCII.GetBytes("red.png") };
        return new OpenThemeDocument
        {
            SchemaVersion = "1.0",
            Name = "Render",
            Author = "Tester",
            Canvas = new OpenCanvas { Width = 200, Height = 20 },
            Background = "#000000",
            RefreshMs = 1000,
            VideoFrameRate = 0,
            Preview = null,
            Elements = elements,
            Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
            Assets = assets,
        };
    }

    private static IRenderData Session(IRenderData inner, bool hideData = false, bool fahrenheit = false) =>
        new OptionsRenderData(inner, new FrameRenderOptions(HideData: hideData, Fahrenheit: fahrenheit));

    private static Bgra32Image Render(OpenThemeDocument doc, IRenderData data, ITextRasterizer? text = null) =>
        new OpenThemeRenderer(new SolidDecoder(), text).Render(doc, data, Now);

    private static int CountPixels(Bgra32Image img, uint colour) => img.Pixels.Count(p => p == colour);

    // 1. cpu.temp 60 C: Fahrenheit session -> "140°F"; metric session -> "60°C".
    [Fact]
    public void GlobalFahrenheit_CpuTempLabel_ShowsDegreesFahrenheit()
    {
        var doc = Doc(Label("t1", Bind("cpu.temp", showUnit: true, unit: "°C")));
        var data = new FakeData().Set("cpu.temp", 60);

        var fRaster = new RecordingRasterizer();
        Render(doc, Session(data, fahrenheit: true), fRaster);
        Assert.Equal(new[] { "140°F" }, fRaster.Texts);

        var cRaster = new RecordingRasterizer();
        Render(doc, Session(data, fahrenheit: false), cRaster);
        Assert.Equal(new[] { "60°C" }, cRaster.Texts);
    }

    // 2. cpu.load is not a temperature key: Fahrenheit must not change its text ("56%").
    [Fact]
    public void GlobalFahrenheit_CpuLoadLabel_IsUnaffected()
    {
        var doc = Doc(Label("l1", Bind("cpu.load", showUnit: true, unit: "%", decimals: 0)));
        var data = new FakeData().Set("cpu.load", 55.5);
        var raster = new RecordingRasterizer();

        Render(doc, Session(data, fahrenheit: true), raster);

        Assert.Equal(new[] { "56%" }, raster.Texts);
    }

    // 3. Element fahrenheit=true shows F even when the session is metric.
    [Fact]
    public void ElementFahrenheitFlag_ShowsFahrenheit_EvenWithGlobalMetric()
    {
        var doc = Doc(Label("t3", Bind("cpu.temp", showUnit: true, unit: "°C", fahrenheit: true)));
        var data = new FakeData().Set("cpu.temp", 60);
        var raster = new RecordingRasterizer();

        Render(doc, Session(data, fahrenheit: false), raster);

        Assert.Equal(new[] { "140°F" }, raster.Texts);
    }

    // 4. Bar on gpu.temp: under global Fahrenheit, value and min/max are in displayed units. 60 C -> 140 F,
    //    bar 32..212 F gives rate 0.6, identical to a metric bar 0..100 at 60 (rate 0.6).
    [Fact]
    public void GlobalFahrenheit_GpuTempBar_UsesDisplayedUnitsForRate()
    {
        var fahrenheitDoc = Doc(Bar(Bind("gpu.temp", min: 32, max: 212, showUnit: false)));
        var metricEquivalentDoc = Doc(Bar(Bind("gpu.temp", min: 0, max: 100, showUnit: false)));
        var data = new FakeData().Set("gpu.temp", 60);

        Bgra32Image fahrenheitFrame = Render(fahrenheitDoc, Session(data, fahrenheit: true));
        Bgra32Image metricFrame = Render(metricEquivalentDoc, Session(data, fahrenheit: false));

        Assert.Equal(600, CountPixels(metricFrame, Fill)); // rate 0.6 x length 100 x thickness 10
        Assert.Equal(CountPixels(metricFrame, Fill), CountPixels(fahrenheitFrame, Fill));
        Assert.Equal(CountPixels(metricFrame, Track), CountPixels(fahrenheitFrame, Track));
    }

    private static OpenImageElement Image(string id, int x, int y) => new()
    {
        Kind = "image",
        Id = id,
        Title = string.Empty,
        Source = "red.png",
        X = x,
        Y = y,
        Width = 20,
        Height = 20,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Binding = null,
    };

    private static OpenImageElement HiddenImage(string id, int x, int y) => new()
    {
        Kind = "image",
        Id = id,
        Title = string.Empty,
        Source = "red.png",
        X = x,
        Y = y,
        Width = 20,
        Height = 20,
        Visible = false,
        Alpha = 255,
        Rotation = 0,
        Binding = null,
    };

    private static OpenVideoElement Video(string id) => new()
    {
        Kind = "video",
        Id = id,
        Title = string.Empty,
        Source = "bg.mp4",
        Still = null,
        ExternalPath = null,
        Fit = "fill",
        X = 0,
        Y = 0,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Binding = null,
    };

    // RO1 (S08 4.3.1, A48): hideData=true draws only the FIRST item (the background); every other item is
    // skipped whole, and nothing replaces it. Not the static label, not the bar track.
    [Fact]
    public void HideData_OnlyFirstItemDrawn_OthersSkipped()
    {
        var doc = Doc(Image("bg", 0, 0), Label("s1", null, "STATIC"), Bar(Bind("cpu.load")));
        var firstOnly = Doc(Image("bg", 0, 0));
        var data = new FakeData().Set("cpu.load", 60);

        var hiddenRaster = new RecordingRasterizer();
        Bgra32Image hidden = Render(doc, Session(data, hideData: true), hiddenRaster);
        Bgra32Image expected = Render(firstOnly, Session(data, hideData: false));

        Assert.Empty(hiddenRaster.Texts);
        Assert.Equal(0, CountPixels(hidden, Track));
        Assert.Equal(expected.Pixels, hidden.Pixels);

        var shownRaster = new RecordingRasterizer();
        Bgra32Image shown = Render(doc, Session(data, hideData: false), shownRaster);
        Assert.Equal(new[] { "STATIC" }, shownRaster.Texts); // non-vacuous: the items exist when not hidden
        Assert.True(CountPixels(shown, Track) > 0);
    }

    // RO1 (S08 4.3.1): "Item hide flags are irrelevant in this mode". The first item is drawn even when its
    // hide flag (Visible=false) is set; every other visible item is still skipped.
    [Fact]
    public void HideData_FirstItemHiddenFlag_StillDrawn_OthersSkipped()
    {
        var doc = Doc(HiddenImage("bg", 0, 0), Label("s1", null, "STATIC"), Bar(Bind("cpu.load")));
        var firstOnly = Doc(Image("bg", 0, 0));
        var data = new FakeData().Set("cpu.load", 60);

        var hiddenRaster = new RecordingRasterizer();
        Bgra32Image hidden = Render(doc, Session(data, hideData: true), hiddenRaster);
        Bgra32Image expected = Render(firstOnly, Session(data, hideData: false));

        Assert.Contains(expected.Pixels, p => p != Bg); // non-vacuous: the first item really draws pixels
        Assert.Equal(expected.Pixels, hidden.Pixels);
        Assert.Empty(hiddenRaster.Texts);
        Assert.Equal(0, CountPixels(hidden, Track));
    }

    // RO2 (A49): hideData=true and a video background (first item): no item is drawn at all.
    [Fact]
    public void HideData_VideoBackground_NothingDrawn()
    {
        var doc = Doc(Video("bg"), Label("s1", null, "STATIC"), Image("img", 0, 0));
        var data = new FakeData().Set("cpu.temp", 60);

        var hiddenRaster = new RecordingRasterizer();
        Bgra32Image hidden = Render(doc, Session(data, hideData: true), hiddenRaster);
        Assert.Empty(hiddenRaster.Texts);
        Assert.All(hidden.Pixels, p => Assert.Equal(Bg, p));

        var shownRaster = new RecordingRasterizer();
        Render(doc, Session(data, hideData: false), shownRaster);
        Assert.Equal(new[] { "STATIC" }, shownRaster.Texts); // non-vacuous: the label is drawn when not hidden
    }

    // RO3 (A48, hideData=false): every visible item is drawn as before; the RO1/RO2 rules never apply.
    [Fact]
    public void HideData_False_DrawsAllItemsUnchanged()
    {
        var doc = Doc(Image("bg", 0, 0), Label("s1", null, "STATIC"), Bar(Bind("cpu.load")));
        var data = new FakeData().Set("cpu.load", 60);

        var baselineRaster = new RecordingRasterizer();
        Bgra32Image baseline = new OpenThemeRenderer(new SolidDecoder(), baselineRaster).Render(doc, data, Now);
        var offRaster = new RecordingRasterizer();
        Bgra32Image off = Render(doc, Session(data, hideData: false), offRaster);

        Assert.Equal(new[] { "STATIC" }, offRaster.Texts);
        Assert.Equal(baselineRaster.Texts, offRaster.Texts);
        Assert.Equal(baseline.Pixels, off.Pixels);
        Assert.True(CountPixels(off, Track) > 0);
    }

    // A50 (RO1, per session): two sessions on the same theme and data each render their own HideData.
    [Fact]
    public void TwoSessions_DifferentHideData_EachRendersOwn()
    {
        var doc = Doc(Image("bg", 0, 0), Label("s1", null, "STATIC"), Bar(Bind("cpu.load")));
        var data = new FakeData().Set("cpu.load", 60);

        var hiddenRaster = new RecordingRasterizer();
        Bgra32Image hidden = Render(doc, Session(data, hideData: true), hiddenRaster);
        var shownRaster = new RecordingRasterizer();
        Bgra32Image shown = Render(doc, Session(data, hideData: false), shownRaster);

        Assert.Empty(hiddenRaster.Texts);
        Assert.Equal(new[] { "STATIC" }, shownRaster.Texts);
        Assert.NotEqual(hidden.Pixels, shown.Pixels);

        var hiddenAgainRaster = new RecordingRasterizer();
        Bgra32Image hiddenAgain = Render(doc, Session(data, hideData: true), hiddenAgainRaster);
        Assert.Empty(hiddenAgainRaster.Texts); // the shown session leaves no state behind
        Assert.Equal(hidden.Pixels, hiddenAgain.Pixels);
    }

    // 6. Two sessions on the same document and data render their own options (Fahrenheit axis only;
    //    the HideData axis is blocked on the spec ambiguity, see report).
    [Fact]
    public void TwoSessions_RenderTheirOwnOptions()
    {
        var doc = Doc(Label("t6", Bind("cpu.temp", showUnit: true, unit: "°C")));
        var data = new FakeData().Set("cpu.temp", 60);

        var sessionA = new RecordingRasterizer();
        Render(doc, Session(data, fahrenheit: true), sessionA);
        var sessionB = new RecordingRasterizer();
        Render(doc, Session(data, fahrenheit: false), sessionB);

        Assert.Equal(new[] { "140°F" }, sessionA.Texts);
        Assert.Equal(new[] { "60°C" }, sessionB.Texts);
    }

    private static OpenChartElement Chart(string key, double min, double max) => new()
    {
        Kind = "chart",
        Id = "chart1",
        Title = string.Empty,
        X = 0,
        Y = 0,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Width = 30,
        Height = 20,
        ColumnWidth = 4,
        Scale = null,
        NewestSide = "right",
        LineColor = "#FF0000",
        FillColor = "#00FF00",
        BorderColor = "#0000FF",
        LineWidth = 1,
        BorderWidth = 0,
        Binding = Bind(key, min, max, history: 2),
    };

    // 7. (S06 gap a) Chart on cpu.temp under global Fahrenheit: history [50, 60] C is plotted as [122, 140] F
    //    against binding min/max in F. Parity: same frame as a metric session fed the displayed-unit history.
    [Fact]
    public void GlobalFahrenheit_CpuTempChart_PlotsHistoryInDisplayedUnits()
    {
        var doc = Doc(Chart("cpu.temp", 32, 212));
        var celsius = new FakeData().History("cpu.temp", 50, 60);
        var displayed = new FakeData().History("cpu.temp", 122, 140);

        Bgra32Image converted = Render(doc, Session(celsius, fahrenheit: true));
        Bgra32Image expected = Render(doc, Session(displayed, fahrenheit: false));

        Assert.Equal(expected.Pixels, converted.Pixels);
        Assert.True(expected.Pixels.Distinct().Count() > 1, "chart drew nothing; parity would be vacuous");
    }

    // 8. (S06 gap b) Measured text for a cpu.temp label under global Fahrenheit equals the rendered text "140°F".
    [Fact]
    public void GlobalFahrenheit_CpuTempLabel_GeometryTextMatchesRenderedText()
    {
        var label = Label("t8", Bind("cpu.temp", showUnit: true, unit: "°C"));
        var ctx = new RenderGeometryContext(null, Session(new FakeData().Set("cpu.temp", 60), fahrenheit: true), Now);

        Assert.Equal("140°F", RenderGeometry.TextOf(label, ctx));
    }
}
