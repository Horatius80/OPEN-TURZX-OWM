// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T1323 (R5-A5): the three-day forecast honours the element's Fahrenheit flag exactly once.
public class ForecastFahrenheitTests
{
    private sealed class RecordingRasterizer : ITextRasterizer
    {
        public List<string> Texts { get; } = new();

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            Texts.Add(text);
            var pixels = new uint[text.Length * 6 * 10];
            Array.Fill(pixels, argb);
            return new Bgra32Image(text.Length * 6, 10, pixels);
        }
    }

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new InvalidOperationException("no image assets");
    }

    private sealed class FakeWeather : IWeatherRenderData
    {
        public FakeWeather(WeatherReading reading) => Current = reading;
        public WeatherReading? Current { get; }
    }

    private sealed class WeatherData : IRenderData
    {
        public WeatherData(IWeatherRenderData weather) => Weather = weather;
        public IWeatherRenderData? Weather { get; }
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private static List<string> Draw(string mode, bool elementFlag, bool globalImperial, double min, double max)
    {
        var days = new[] { new WeatherForecastDay(new DateOnly(2027, 1, 2), min, max, "03d", "Fog", 0) };
        var reading = new WeatherReading(WeatherState.Ok, 21, 20, 19, 23, 55, 4.0, "NW", 2, 802, "Fog", "03d", "Prague", Forecast: days);
        var element = new OpenWeatherElement
        {
            DisplayMode = mode,
            Fahrenheit = elementFlag,
            Font = new OpenFont { Family = "Test", Size = 14, Color = "#FFFFFF", Align = "start" },
            Alpha = 255,
            Visible = true,
        };
        var doc = new OpenThemeDocument
        {
            SchemaVersion = "1.0",
            Name = "forecast",
            Author = "test",
            Canvas = new OpenCanvas { Width = 400, Height = 200 },
            Background = "#000000",
            RefreshMs = 1000,
            VideoFrameRate = 24,
            Elements = new OpenElement[] { element },
            Assets = new Dictionary<string, byte[]>(),
        };
        var raster = new RecordingRasterizer();
        var renderer = new OpenThemeRenderer(new NoImages(), raster) { FahrenheitSource = () => globalImperial };
        renderer.Render(doc, new WeatherData(new FakeWeather(reading)), new DateTime(2027, 1, 1, 12, 0, 0));
        return raster.Texts;
    }

    [Theory]
    [InlineData("forecast3Row")]
    [InlineData("forecast3Col")]
    public void ElementFlag_WithMetricData_ConvertsToFahrenheit(string mode) =>
        Assert.Contains("32\u00B0/50\u00B0", Draw(mode, elementFlag: true, globalImperial: false, 0, 10));

    [Theory]
    [InlineData("forecast3Row")]
    [InlineData("forecast3Col")]
    public void ElementFlag_WithImperialData_DoesNotConvertTwice(string mode) =>
        Assert.Contains("32\u00B0/50\u00B0", Draw(mode, elementFlag: true, globalImperial: true, 32, 50));

    [Theory]
    [InlineData("forecast3Row")]
    [InlineData("forecast3Col")]
    public void NoElementFlag_KeepsSourceValues(string mode) =>
        Assert.Contains("0\u00B0/10\u00B0", Draw(mode, elementFlag: false, globalImperial: false, 0, 10));
}
