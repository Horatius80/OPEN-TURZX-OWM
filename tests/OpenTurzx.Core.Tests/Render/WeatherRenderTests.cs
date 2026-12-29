// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 2.4 weather element, sec 3.8 value formatting, sec 3.4 text placement (parity with label),
// S07 weather fields via the render-data weather seam. Rasterizer and render data are fakes; no GDI, no network.
public class WeatherRenderTests
{
    private const uint White = 0xFFFFFFFFu;
    private const string Condition = "Partly cloudy";
    private const string Composed = "Partly cloudy SW2Level  21.0\u00B0C";
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0);

    private const string Sample =
        "{\"main\":{\"temp\":21.4,\"feels_like\":20.9,\"temp_min\":19.8,\"temp_max\":23.1,\"humidity\":55}," +
        "\"weather\":[{\"id\":801,\"description\":\"few clouds\",\"icon\":\"02d\"}]," +
        "\"wind\":{\"speed\":3.6,\"deg\":225},\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";

    // Records every text draw. Block = 6 px per character x 10 px, filled with the requested colour.
    private sealed class RecordingRasterizer : ITextRasterizer
    {
        public List<string> Texts { get; } = new();
        public List<uint> Colours { get; } = new();

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            Texts.Add(text);
            Colours.Add(argb);
            int w = text.Length * 6;
            var pixels = new uint[w * 10];
            Array.Fill(pixels, argb);
            return new Bgra32Image(w, 10, pixels);
        }
    }

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) =>
            throw new InvalidOperationException("no image assets in weather tests");
    }

    private sealed class FakeWeather : IWeatherRenderData
    {
        public FakeWeather(WeatherReading? reading) => Current = reading;
        public WeatherReading? Current { get; }
    }

    private sealed class WeatherData : IRenderData
    {
        public WeatherData(IWeatherRenderData? weather) => Weather = weather;
        public IWeatherRenderData? Weather { get; }
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    [Fact]
    public void T371_Renderer_LevelWordSource_ReplacesLevel()
    {
        var rasterizer = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer) { LevelWordSource = () => "Stupen" };
        renderer.Render(Doc(Weather("text")), new WeatherData(new FakeWeather(Reading())), Now);
        Assert.Equal("Partly cloudy SW2Stupen  21.0\u00B0C", Assert.Single(rasterizer.Texts));
    }

    [Fact]
    public void T371_Renderer_NullLevelWordSource_KeepsLevel()
    {
        var rasterizer = new RecordingRasterizer();
        new OpenThemeRenderer(new NoImages(), rasterizer).Render(Doc(Weather("text")), new WeatherData(new FakeWeather(Reading())), Now);
        Assert.Equal(Composed, Assert.Single(rasterizer.Texts));
    }

    [Fact]
    public void T371_Renderer_EmptyLevelWord_KeepsLevel()
    {
        var rasterizer = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer) { LevelWordSource = () => string.Empty };
        renderer.Render(Doc(Weather("text")), new WeatherData(new FakeWeather(Reading())), Now);
        Assert.Equal(Composed, Assert.Single(rasterizer.Texts));
    }

    [Fact]
    public void T371_For_LevelWordSource_PassedToCompose()
    {
        Assert.Equal("Partly cloudy SW2Stupen  21.0\u00B0C",
            WeatherText.For(Weather("text"), new WeatherData(new FakeWeather(Reading())), null, false, () => "Stupen"));
    }

    [Fact]
    public void T371_For_NullLevelWord_KeepsLevel()
    {
        Assert.Equal(Composed, WeatherText.For(Weather("text"), new WeatherData(new FakeWeather(Reading()))));
    }

    private static WeatherReading Reading(int? temp = 21, int? humidity = 55, double? wind = 4.0, string text = Condition, string city = "Prague") =>
        new(WeatherState.Ok, temp, 20, 19, 23, humidity, wind, "SW", 2, 802, text, "03d", city);

    private static OpenFont Font(string family = "Segoe UI") => new()
    {
        Family = family,
        Fallback = Array.Empty<string>(),
        FontAsset = null,
        Size = 24,
        Bold = false,
        LetterSpacing = 0,
        Align = "left",
        Color = "#FFFFFF",
        Gradient = null,
    };

    private static OpenWeatherElement Weather(string field, string unit = "", bool fahrenheit = false, int x = 4, int y = 4, int width = 70) => new()
    {
        Kind = "weather",
        Id = "wx",
        Title = string.Empty,
        X = x,
        Y = y,
        Visible = true,
        Rotation = 0,
        Alpha = 255,
        Field = field,
        Unit = unit,
        Fahrenheit = fahrenheit,
        Width = width,
        Font = Font(),
    };

    private static OpenLabelElement Label(string text, int x = 4, int y = 4, int width = 70) => new()
    {
        Kind = "label",
        Id = "lbl",
        Title = string.Empty,
        X = x,
        Y = y,
        Visible = true,
        Rotation = 0,
        Alpha = 255,
        Binding = null,
        Text = text,
        Width = width,
        Font = Font(),
    };

    private static OpenThemeDocument Doc(OpenElement e) => new()
    {
        SchemaVersion = "1.0",
        Name = "Weather",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 96, Height = 32 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = new OpenElement[] { e },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private static Bgra32Image Render(OpenElement e, IRenderData data, ITextRasterizer rasterizer) =>
        new OpenThemeRenderer(new NoImages(), rasterizer).Render(Doc(e), data, Now);

    // Drawn text for one weather element with the given reading; returns the text the rasterizer received.
    private static List<string> DrawnTexts(string field, WeatherReading? reading, bool fahrenheit = false)
    {
        var rasterizer = new RecordingRasterizer();
        Render(Weather(field, fahrenheit: fahrenheit), new WeatherData(new FakeWeather(reading)), rasterizer);
        return rasterizer.Texts;
    }

    [Fact]
    public void WeatherElement_DrawsConditionText_PixelIdenticalToLabelWithSameText()
    {
        var weatherRaster = new RecordingRasterizer();
        Bgra32Image weatherFrame = Render(Weather("text"), new WeatherData(new FakeWeather(Reading())), weatherRaster);
        var labelRaster = new RecordingRasterizer();
        Bgra32Image labelFrame = Render(Label(Composed), new WeatherData(null), labelRaster);

        Assert.Equal(new[] { Composed }, labelRaster.Texts);
        Assert.Equal(new[] { Composed }, weatherRaster.Texts);
        Assert.Equal(labelFrame.Pixels.Length, weatherFrame.Pixels.Length);
        Assert.True(weatherFrame.Pixels.SequenceEqual(labelFrame.Pixels), "weather element pixels must equal label pixels for the same text, font, colour and width");
    }

    [Fact]
    public void TextField_DrawsConditionText()
    {
        Assert.Equal(new[] { Composed }, DrawnTexts("text", Reading()));
    }

    private static string Compose(WeatherReading r, Func<string, string>? windName = null) =>
        WeatherText.For(Weather("text"), new WeatherData(new FakeWeather(r)), windName);

    [Fact]
    public void TextField_EmptyText_PadsToThreeThenSeparator()
    {
        Assert.Equal("    SW2Level  21.0\u00B0C", Compose(Reading(text: string.Empty)));
    }

    [Fact]
    public void Renderer_WindNameSource_LocalisesDrawnDirection()
    {
        var rasterizer = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer) { WindNameSource = c => c == "SW" ? "JZ" : c };
        renderer.Render(Doc(Weather("text")), new WeatherData(new FakeWeather(Reading())), Now);
        Assert.Contains("JZ2Level", Assert.Single(rasterizer.Texts));
    }

    [Fact]
    public void Renderer_NullWindNameSource_KeepsCompassCode()
    {
        Assert.Contains("SW2Level", Assert.Single(DrawnTexts("text", Reading())));
    }

    [Fact]
    public void Renderer_FahrenheitSource_ImperialShowsFahrenheit()
    {
        var rasterizer = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer) { FahrenheitSource = () => true };
        renderer.Render(Doc(Weather("text")), new WeatherData(new FakeWeather(Reading())), Now);
        string text = Assert.Single(rasterizer.Texts);
        Assert.EndsWith("°F", text);
    }

    [Fact]
    public void Renderer_NullFahrenheitSource_ShowsCelsius()
    {
        var rasterizer = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer);
        renderer.Render(Doc(Weather("text")), new WeatherData(new FakeWeather(Reading())), Now);
        string text = Assert.Single(rasterizer.Texts);
        Assert.EndsWith("°C", text);
    }

    [Fact]
    public void TextField_WindNameSeam_LocalisesDirection()
    {
        Assert.Equal("Partly cloudy JZ2Level  21.0\u00B0C", Compose(Reading(), c => c == "SW" ? "JZ" : c));
    }

    [Fact]
    public void Compose_LevelWordSeam_ReplacesLevel()
    {
        Assert.Equal("Partly cloudy SW2Stupen  21.0\u00B0C", WeatherText.Compose(Reading(), null, () => "Stupen"));
    }

    [Fact]
    public void Compose_NullOrEmptyLevelWord_KeepsLevel()
    {
        Assert.Equal(Composed, WeatherText.Compose(Reading(), null, null));
        Assert.Equal(Composed, WeatherText.Compose(Reading(), null, () => string.Empty));
    }

    [Fact]
    public void TextField_NullWindDirAndBeaufort_DefaultToNorthZero()
    {
        var r = new WeatherReading(WeatherState.Ok, 21, 20, 19, 23, 55, 4.0, null, null, 802, "Fog", "03d", "Prague");
        Assert.Equal("Fog N0Level  21.0\u00B0C", Compose(r));
    }

    [Fact]
    public void TextField_Beaufort12_IsNotTruncated()
    {
        var r = new WeatherReading(WeatherState.Ok, 21, 20, 19, 23, 55, 4.0, "NW", 12, 802, "Fog", "03d", "Prague");
        Assert.Equal("Fog NW12Level  21.0\u00B0C", Compose(r));
    }

    [Fact]
    public void Compose_MetricReading_EndsWithDegreeC()
    {
        Assert.Equal("Partly cloudy SW2Level  21.0\u00B0C", WeatherText.Compose(Reading(temp: 21)));
    }

    [Fact]
    public void Compose_FahrenheitFlag_AppendsFWithoutReconverting()
    {
        Assert.Equal("Partly cloudy SW2Level  70.0\u00B0F", WeatherText.Compose(Reading(temp: 70), fahrenheit: true));
    }

    [Fact]
    public void TextField_FahrenheitFlag_AppendsF()
    {
        string text = WeatherText.For(Weather("text"), new WeatherData(new FakeWeather(Reading(temp: 70))), null, fahrenheit: true);
        Assert.Equal("Partly cloudy SW2Level  70.0\u00B0F", text);
    }

    [Fact]
    public void Compose_FahrenheitFlag_NullTemp_StaysPlaceholder()
    {
        Assert.Equal("--", WeatherText.Compose(Reading(temp: null), fahrenheit: true));
    }

    [Fact]
    public void TextField_NullTemp_ReturnsPlaceholder()
    {
        Assert.Equal("--", Compose(Reading(temp: null)));
    }

    [Fact]
    public void TextFieldDrawsWithFontColour()
    {
        var rasterizer = new RecordingRasterizer();
        Render(Weather("text"), new WeatherData(new FakeWeather(Reading())), rasterizer);
        Assert.Equal(new[] { White }, rasterizer.Colours);
    }

    [Fact]
    public void TemperatureField_DrawsRoundedCelsiusNumber()
    {
        Assert.Equal(new[] { "21.0" }, DrawnTexts("temperature", Reading(temp: 21)));
    }

    [Fact]
    public void TemperatureField_FahrenheitFlag_ConvertsBeforeRounding()
    {
        // 21 C -> 21 x 1.8 + 32 = 69.8 F, one decimal (S06 fahrenheit rule, S03 sec 3.8)
        Assert.Equal(new[] { "69.8" }, DrawnTexts("temperature", Reading(temp: 21), fahrenheit: true));
    }

    [Fact]
    public void TemperatureField_ImperialReading_ElementFahrenheit_NoDoubleConversion()
    {
        // Imperial reading (Temp=70°F already converted by parser) + element Fahrenheit -> show 70.0, not 158
        var rasterizer = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer) { FahrenheitSource = () => true };
        renderer.Render(Doc(Weather("temperature", fahrenheit: true)), new WeatherData(new FakeWeather(Reading(temp: 70))), Now);
        Assert.Equal(new[] { "70.0" }, rasterizer.Texts);
    }

    [Fact]
    public void TemperatureField_MetricReading_ElementFahrenheit_ConvertsOnce()
    {
        // Metric reading (Temp=21°C) + element Fahrenheit + global metric (fahrenheit=false) -> convert once to 69.8
        var rasterizer = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer) { FahrenheitSource = () => false };
        renderer.Render(Doc(Weather("temperature", fahrenheit: true)), new WeatherData(new FakeWeather(Reading(temp: 21))), Now);
        Assert.Equal(new[] { "69.8" }, rasterizer.Texts);
    }

    [Fact]
    public void TemperatureField_MetricReading_NoFlag_ShowsCelsius()
    {
        // Metric reading (Temp=21°C) + no element flag + global metric -> show 21.0 (no conversion)
        var rasterizer = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer) { FahrenheitSource = () => false };
        renderer.Render(Doc(Weather("temperature", fahrenheit: false)), new WeatherData(new FakeWeather(Reading(temp: 21))), Now);
        Assert.Equal(new[] { "21.0" }, rasterizer.Texts);
    }

    [Fact]
    public void HumidityField_DrawsNumber()
    {
        Assert.Equal(new[] { "55" }, DrawnTexts("humidity", Reading(humidity: 55)));
    }

    [Fact]
    public void WindSpeedField_DrawsNumber()
    {
        Assert.Equal(new[] { "4" }, DrawnTexts("windSpeed", Reading(wind: 4.0)));
    }

    [Fact]
    public void CityField_DrawsCityName()
    {
        Assert.Equal(new[] { "Prague" }, DrawnTexts("city", Reading(city: "Prague")));
    }

    [Fact]
    public void MissingData_DrawsPlaceholder()
    {
        Assert.Equal(new[] { "--" }, DrawnTexts("text", null));
        Assert.Equal(new[] { "--" }, DrawnTexts("temperature", Reading(temp: null)));
    }

    [Fact]
    public void GeometryBox_ForWeather_MatchesDrawnTextBox()
    {
        var rasterizer = new RecordingRasterizer();
        var ctx = new RenderGeometryContext(rasterizer, new WeatherData(new FakeWeather(Reading())), Now);
        OpenWeatherElement e = Weather("text");

        (double bx, double by, double bw, double bh) = RenderGeometry.Box(e, ctx);
        Bgra32Image drawn = rasterizer.Draw(Composed, "Segoe UI", 24, White)!;

        Assert.Equal(drawn.Width, bw);
        Assert.Equal(drawn.Height, bh);
        Assert.Equal(e.X, bx);
        Assert.Equal(e.Y, by);
    }

    [Fact]
    public void EngineRenderData_ExposesWeatherServiceCurrentReading()
    {
        var clock = new Clock();
        using var engine = new TelemetryEngine(clock, new ImmediateScheduler(), Array.Empty<ITelemetryProvider>());
        var service = new WeatherService(
            new WeatherSettings("0123456789abcdef0123456789abcdef", "metric", 30, "auto", "short", 50.08, 14.42, "Prague CZ"),
            new FixedHandler(), clock, new NullLog());
        service.RefreshNow();

        var data = new EngineRenderData(engine, service);
        IWeatherRenderData? seam = data.Weather;

        Assert.NotNull(seam);
        WeatherReading? reading = seam!.Current;
        Assert.NotNull(reading);
        Assert.Equal(WeatherState.Ok, reading!.State);
        Assert.Equal("Prague CZ", reading.City);
        Assert.Equal(55, reading.Humidity);
    }

    // T696 / S07 1.5: a weather element alone (no binding) must start polling. ThemeDemand.cs:18 drops it,
    // so Adapters.cs:847 leaves Demand false, Tick() never fetches and WeatherText.cs:38 shows "--".
    [Fact]
    public void T696_WeatherElement_WithoutBinding_DemandsWeather()
    {
        var clock = new Clock();
        using var engine = new TelemetryEngine(clock, new ImmediateScheduler(), Array.Empty<ITelemetryProvider>());
        var service = new WeatherService(
            new WeatherSettings("0123456789abcdef0123456789abcdef", "metric", 30, "auto", "short", 50.08, 14.42, "Prague CZ"),
            new FixedHandler(), clock, new NullLog());
        OpenWeatherElement e = Weather("text");
        var doc = new OpenThemeDocument { Elements = new OpenElement[] { e } };

        // Same predicate as the production demand sink (Adapters.cs:847).
        service.Demand = ThemeDemand.Collect(doc).Any(b => b.Key.StartsWith("weather", StringComparison.OrdinalIgnoreCase));
        service.Tick();

        Assert.NotEqual(WeatherText.Missing, WeatherText.For(e, new EngineRenderData(engine, service)));
    }

    // T699: weather element with a non-weather binding still demands weather.text (WeatherText.cs:16).
    [Fact]
    public void T699_WeatherElement_WithNonWeatherBinding_DemandsBothWeatherAndBinding()
    {
        OpenWeatherElement e = Weather("text");
        e.Binding = new OpenBinding { Key = "cpu.load", Sub = string.Empty, History = 5 };
        var doc = new OpenThemeDocument { Elements = new OpenElement[] { e } };

        var demands = ThemeDemand.Collect(doc);

        Assert.Contains(demands, d => d.Key == "weather.text" && d.Sub == "" && d.History == 10);
        Assert.Contains(demands, d => d.Key == "cpu.load");
    }

    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    private sealed class NullLog : IWeatherLog
    {
        public void Write(string line) { }
    }

    private sealed class FixedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sample) });
    }

    private sealed class ImmediateScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub)
        {
            try { return new Done(provider.Read(key, sub), null); }
            catch (Exception e) { return new Done(null, e); }
        }

        private sealed class Done : IReadTicket
        {
            public Done(object? value, Exception? fault) { Value = value; Fault = fault; }
            public bool IsCompleted => true;
            public object? Value { get; }
            public Exception? Fault { get; }
        }
    }
}
