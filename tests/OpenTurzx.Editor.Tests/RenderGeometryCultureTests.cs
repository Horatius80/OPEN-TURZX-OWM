// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T329: RenderGeometryContext.Culture and PreviewRenderer.CultureSource drive DateTime element day names.
using System.Globalization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Editor.Tests;

public sealed class RenderGeometryCultureTests
{
    private static readonly DateTime Saturday = new(2026, 11, 14, 12, 0, 0);

    private static OpenDateTimeElement Element() => new()
    {
        Kind = "datetime", Id = "dt", Title = string.Empty, X = 0, Y = 0, Visible = true, Rotation = 0, Alpha = 255, Binding = null,
        Pattern = "dddd", Width = 0,
        Font = new OpenFont
        {
            Family = "Segoe UI", Fallback = Array.Empty<string>(), FontAsset = null, Size = 24, Bold = false,
            LetterSpacing = 0, Align = "left", Color = "#FFFFFF", Gradient = null,
        },
    };

    private static void WithThreadCulture(Action body)
    {
        CultureInfo prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("cs-CZ");
            body();
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void TextOf_ContextCulture_OverridesThreadCulture() => WithThreadCulture(() =>
    {
        var ctx = new RenderGeometryContext(null, null, Saturday) { Culture = CultureInfo.GetCultureInfo("en-US") };
        Assert.Equal("Saturday", RenderGeometry.TextOf(Element(), ctx));
    });

    [Fact]
    public void TextOf_NullCulture_UsesCurrentCulture() => WithThreadCulture(() =>
    {
        var ctx = new RenderGeometryContext(null, null, Saturday);
        Assert.Equal("sobota", RenderGeometry.TextOf(Element(), ctx));
    });

    [Theory]
    [InlineData(true, "Saturday")]
    [InlineData(false, "sobota")]
    public void PreviewRenderer_CultureSource_HonoredElseCurrentCulture(bool withSource, string expected) => WithThreadCulture(() =>
    {
        var rec = new Recorder();
        var r = new PreviewRenderer(new NoImages(), rec);
        if (withSource) r.CultureSource = () => CultureInfo.GetCultureInfo("en-US");
        r.Render(Doc(), new Data(), Saturday);
        Assert.Equal(expected, Assert.Single(rec.Texts));
    });

    private static OpenThemeDocument Doc() => new()
    {
        SchemaVersion = "1.0",
        Name = "T329",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 64, Height = 64 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = new OpenElement[] { Element() },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private static OpenWeatherElement WeatherElement() => new()
    {
        Kind = "weather", Id = "wx", Title = string.Empty, X = 0, Y = 0, Visible = true, Rotation = 0, Alpha = 255,
        Field = "text", Unit = string.Empty, Fahrenheit = false, Width = 0,
        Font = Element().Font,
    };

    private sealed class WeatherData : IRenderData
    {
        public IWeatherRenderData? Weather { get; } = new FakeWeather();
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private sealed class FakeWeather : IWeatherRenderData
    {
        public OpenTurzx.Core.Weather.WeatherReading? Current { get; } =
            new(OpenTurzx.Core.Weather.WeatherState.Ok, 21, 20, 19, 23, 55, 4.0, "SW", 2, 802, "Partly cloudy", "03d", "Prague");
    }

    [Fact]
    public void TextOf_WindName_LocalisesWeatherDirection()
    {
        var ctx = new RenderGeometryContext(null, new WeatherData(), Saturday) { WindName = c => c == "SW" ? "JZ" : c };
        Assert.Contains("JZ2Level", RenderGeometry.TextOf(WeatherElement(), ctx));
    }

    [Fact]
    public void TextOf_NullWindName_KeepsCompassCode()
    {
        var ctx = new RenderGeometryContext(null, new WeatherData(), Saturday);
        Assert.Contains("SW2Level", RenderGeometry.TextOf(WeatherElement(), ctx));
    }

    [Fact]
    public void TextOf_Fahrenheit_ImperialShowsFahrenheit()
    {
        var ctx = new RenderGeometryContext(null, new WeatherData(), Saturday) { Fahrenheit = () => true };
        string? text = RenderGeometry.TextOf(WeatherElement(), ctx);
        Assert.NotNull(text);
        Assert.EndsWith("°F", text);
    }

    [Fact]
    public void TextOf_NullFahrenheit_ShowsCelsius()
    {
        var ctx = new RenderGeometryContext(null, new WeatherData(), Saturday);
        string? text = RenderGeometry.TextOf(WeatherElement(), ctx);
        Assert.NotNull(text);
        Assert.EndsWith("°C", text);
    }

    [Theory]
    [InlineData(true, "JZ2Level")]
    [InlineData(false, "SW2Level")]
    public void PreviewRenderer_WindNameSource_HonoredElseCode(bool withSource, string expected)
    {
        var rec = new Recorder();
        var doc = Doc();
        doc.Elements = new OpenElement[] { WeatherElement() };
        var r = new PreviewRenderer(new NoImages(), rec);
        if (withSource) r.WindNameSource = c => c == "SW" ? "JZ" : c;
        r.Render(doc, new WeatherData(), Saturday);
        Assert.Contains(expected, Assert.Single(rec.Texts));
    }

    private sealed class Recorder : ITextRasterizer
    {
        public List<string> Texts { get; } = new();
        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            Texts.Add(text);
            return null;
        }
    }

    private sealed class Data : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new NotSupportedException();
    }
}
