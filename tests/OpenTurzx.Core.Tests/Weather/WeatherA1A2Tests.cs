// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

public sealed class WeatherA1A2Tests
{
    private sealed class FakeWeather(WeatherReading? r) : IWeatherRenderData
    {
        public WeatherReading? Current => r;
    }

    private sealed class FakeRenderData(WeatherReading? r) : IRenderData
    {
        public double? GetValue(string key) => null;
        public string? GetText(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
        public IWeatherRenderData? Weather => new FakeWeather(r);
    }

    private sealed class NoText : ITextRasterizer
    {
        public Bgra32Image? Draw(string text, string fontFamily, double sizePx, uint argb) => null;
    }

    [Fact]
    public void Parse_ExtractsPackageA1ExtendedFields()
    {
        const string json = """
        {
          "weather": [{ "id": 500, "main": "Rain", "description": "light rain", "icon": "10d" }],
          "main": { "temp": 18.5, "feels_like": 17.9, "temp_min": 14.0, "temp_max": 21.0, "pressure": 1016, "humidity": 78 },
          "visibility": 8500,
          "wind": { "speed": 4.2, "deg": 225, "gust": 7.8 },
          "clouds": { "all": 65 },
          "rain": { "1h": 1.4 },
          "sys": { "sunrise": 1735623720, "sunset": 1735669080 },
          "name": "Prague"
        }
        """;
        var r = WeatherParser.Parse(json, "metric", "short");
        Assert.NotNull(r);
        Assert.Equal(1016, r.PressureHpa);
        Assert.Equal(65, r.CloudsPct);
        Assert.Equal(8.5, r.VisibilityKm);
        Assert.Equal(7.8, r.WindGust);
        Assert.Equal(1735623720L, r.SunriseUtc);
        Assert.Equal(1735669080L, r.SunsetUtc);
        Assert.Equal(1.4, r.Rain1hMm);
    }

    [Fact]
    public void ParseForecast_AggregatesThreeUpcomingDays()
    {
        var todayUtc = DateTimeOffset.UtcNow.Date;
        long Unix(int addDays, int hour) => new DateTimeOffset(todayUtc.AddDays(addDays).AddHours(hour), TimeSpan.Zero).ToUnixTimeSeconds();
        var d1 = DateOnly.FromDateTime(todayUtc.AddDays(1));
        var d3 = DateOnly.FromDateTime(todayUtc.AddDays(3));
        string json = $$"""
        {
          "city": { "timezone": 0 },
          "list": [
            { "dt": {{Unix(1, 6)}}, "main": { "temp": 12.0, "temp_min": 10.0, "temp_max": 14.0 }, "weather": [{ "id": 803, "main": "Clouds", "icon": "03d" }], "pop": 0.2 },
            { "dt": {{Unix(1, 12)}}, "main": { "temp": 20.0, "temp_min": 15.0, "temp_max": 22.0 }, "weather": [{ "id": 800, "main": "Clear", "icon": "01d" }], "pop": 0.1 },
            { "dt": {{Unix(2, 12)}}, "main": { "temp": 16.0, "temp_min": 11.0, "temp_max": 19.0 }, "weather": [{ "id": 500, "main": "Rain", "icon": "10d" }], "pop": 0.75 },
            { "dt": {{Unix(3, 12)}}, "main": { "temp": 13.0, "temp_min": 8.0, "temp_max": 16.0 }, "weather": [{ "id": 801, "main": "Clouds", "icon": "02d" }], "pop": 0.35 }
          ]
        }
        """;
        var days = WeatherParser.ParseForecast(json, "metric", "short");
        Assert.Equal(3, days.Count);
        Assert.Equal(d1, days[0].Date);
        Assert.Equal(10.0, days[0].Min);
        Assert.Equal(22.0, days[0].Max);
        Assert.Equal("wx-clear", days[0].Icon);
        Assert.Equal(20, days[0].PopPct);
        Assert.Equal(75, days[1].PopPct);
        Assert.Equal(d3, days[2].Date);
    }

    [Fact]
    public void ParseAirQuality_ExtractsAqiAndPm25()
    {
        const string json = """
        { "list": [{ "main": { "aqi": 2 }, "components": { "pm2_5": 11.4 } }] }
        """;
        var aq = WeatherParser.ParseAirQuality(json);
        Assert.NotNull(aq);
        Assert.Equal(2, aq!.Aqi);
        Assert.Equal(11.4, aq.Pm25);
    }

    [Fact]
    public void WeatherText_FormatsA1A2FieldsAndCustomTemplate()
    {
        var r = new WeatherReading(
            WeatherState.Ok, 20.5, 19.0, 12.0, 24.0, 62, 4.0, "SW", 3, 800, "Clear", "01d", "Prague",
            PressureHpa: 1015, CloudsPct: 25, VisibilityKm: 10.0, WindGust: 7.2,
            SunriseUtc: 1735623720, SunsetUtc: 1735669080, Rain1hMm: 0.5,
            AirQuality: new WeatherAirQuality(1, 6.2));
        var data = new FakeRenderData(r);
        OpenWeatherElement Mk(string field, string fmt = "") => new() { Id = "w1", Field = field, Format = fmt, Font = new OpenFont() };

        Assert.Equal("1015 hPa", WeatherText.For(Mk("pressure"), data));
        Assert.Equal("25%", WeatherText.For(Mk("clouds"), data));
        Assert.Equal("10.0 km", WeatherText.For(Mk("visibility"), data));
        Assert.Equal("7.2 m/s", WeatherText.For(Mk("gust"), data));
        Assert.Equal("0.5 mm", WeatherText.For(Mk("rain1h"), data));
        Assert.Equal("1", WeatherText.For(Mk("aqi"), data));
        Assert.Equal("6.2 µg/m³", WeatherText.For(Mk("pm25"), data));
        Assert.Equal("20.5°C · 62% · AQI 1", WeatherText.For(Mk("text", "{temp} · {humidity} · AQI {aqi}"), data));
    }

    [Fact]
    public void ThemeDemand_EmitsForecastAndAqiOnlyWhenUsed()
    {
        var doc = new OpenThemeDocument
        {
            Canvas = new OpenCanvas { Width = 480, Height = 1920 },
            Elements = new List<OpenElement>
            {
                new OpenWeatherElement { Id = "w1", DisplayMode = "forecast3Row", Font = new OpenFont() },
                new OpenWeatherElement { Id = "w2", DisplayMode = "text", Field = "aqi", Font = new OpenFont() },
            }
        };
        var keys = ThemeDemand.Collect(doc).Select(b => b.Key).ToHashSet();
        Assert.Contains("weather.forecast", keys);
        Assert.Contains("weather.aqi", keys);
    }

    [Fact]
    public void OpenThemeRoundTrip_PreservesFormatShowPopHeightAndForecastMode()
    {
        var el = (OpenWeatherElement)OpenThemeLoader.CreateDefault("weather", "wx_fc")!;
        el.DisplayMode = "forecast3Col";
        el.Width = 260;
        el.Height = 175;
        el.IconSet = "colorFilled";
        el.IconSize = 30;
        el.IconGap = 8;
        el.ShowPop = false;
        el.Format = "{temp} / {humidity}";

        var doc = new OpenThemeDocument
        {
            Name = "WeatherA2",
            Canvas = new OpenCanvas { Width = 1920, Height = 480 },
            Elements = new List<OpenElement> { el }
        };
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        ms.Position = 0;
        var loaded = OpenThemeLoader.Load(ms);
        var wx = Assert.IsType<OpenWeatherElement>(loaded.Elements[0]);
        Assert.Equal("forecast3Col", wx.DisplayMode);
        Assert.Equal(260, wx.Width);
        Assert.Equal(175, wx.Height);
        Assert.False(wx.ShowPop);
        Assert.Equal("{temp} / {humidity}", wx.Format);

        var ctx = new RenderGeometryContext(new NoText(), new FakeRenderData(null), DateTime.UtcNow);
        var (bx, by, bw, bh) = RenderGeometry.Box(wx, ctx);
        Assert.Equal(260, bw);
        Assert.Equal(175, bh);
    }

    [Fact]
    public void MoonPhaseCalculator_ComputesNewAndFullMoonAccurately()
    {
        var newMoon = MoonPhaseCalculator.FromAgeDays(0.0);
        Assert.Equal("new", newMoon.PhaseKey);
        Assert.Equal(0, newMoon.IlluminationPct);
        Assert.Equal(0, newMoon.SpriteIndex);

        var firstQ = MoonPhaseCalculator.FromAgeDays(MoonPhaseCalculator.SynodicMonth * 0.25);
        Assert.Equal("first_quarter", firstQ.PhaseKey);
        Assert.InRange(firstQ.IlluminationPct, 48, 52);

        var fullMoon = MoonPhaseCalculator.FromAgeDays(MoonPhaseCalculator.SynodicMonth * 0.5);
        Assert.Equal("full", fullMoon.PhaseKey);
        Assert.Equal(100, fullMoon.IlluminationPct);
        Assert.Equal(15, fullMoon.SpriteIndex);

        // Known Full Moon: 2025-01-13 22:27 UTC
        var knownFull = MoonPhaseCalculator.FromUtc(new DateTimeOffset(2025, 1, 13, 22, 27, 0, TimeSpan.Zero));
        Assert.Equal("full", knownFull.PhaseKey);
        Assert.InRange(knownFull.IlluminationPct, 97, 100);
    }

    [Fact]
    public void WeatherText_FormatsMoonFieldsAndCustomTokensOffline()
    {
        var data = new FakeMoonRenderData(14.765);
        OpenWeatherElement Mk(string field, string fmt = "", string mode = "moonText") =>
            new() { Id = "m1", Field = field, Format = fmt, DisplayMode = mode, Font = new OpenFont() };

        Assert.Equal("Úplněk", WeatherText.For(Mk("moonPhase"), data, moonName: k => k == "full" ? "Úplněk" : k));
        Assert.Equal("100%", WeatherText.For(Mk("moonIllum"), data));
        Assert.Equal("14.8 d", WeatherText.For(Mk("moonAge"), data));
        Assert.Equal("Úplněk · 100% (14.8 d)", WeatherText.For(Mk("moonPhase", "{moon} · {moonIllum} ({moonAge})"), data, moonName: k => k == "full" ? "Úplněk" : k));
    }

    private sealed class FakeMoonRenderData(double ageDays) : IRenderData
    {
        public double? GetValue(string key) => key == "weather.moon.age" ? ageDays : null;
        public string? GetText(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
        public IWeatherRenderData? Weather => null;
    }
}
