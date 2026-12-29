// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

// S07 sec 5 T01-T07, T09. Pure parsing and mapping; no HTTP.
public sealed class WeatherParsingTests
{
    private const string FakeKey = "fake-key-0123456789";

    private static string Report(int id = 801, string icon = "02d", string? temp = "21.4", string? feels = "20.9",
        string? min = "19.8", string? max = "23.1", string? humidity = "55", string? speed = "3.6", string? deg = "225")
    {
        var main = new List<string>();
        if (temp is not null) main.Add("\"temp\":" + temp);
        if (feels is not null) main.Add("\"feels_like\":" + feels);
        if (min is not null) main.Add("\"temp_min\":" + min);
        if (max is not null) main.Add("\"temp_max\":" + max);
        if (humidity is not null) main.Add("\"humidity\":" + humidity);
        var wind = new List<string>();
        if (speed is not null) wind.Add("\"speed\":" + speed);
        if (deg is not null) wind.Add("\"deg\":" + deg);
        return "{\"weather\":[{\"id\":" + id.ToString(CultureInfo.InvariantCulture)
            + ",\"description\":\"partly cloudy\",\"icon\":\"" + icon + "\"}],"
            + "\"main\":{" + string.Join(",", main) + "},"
            + "\"wind\":{" + string.Join(",", wind) + "},"
            + "\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";
    }

    private static WeatherSettings Settings(string units = "metric", string language = "auto", int refresh = 30) =>
        new(FakeKey, units, refresh, language, "short", 50.08, 14.42, "Prague CZ");

    // T01 sec 5.1
    [Fact]
    public void T01_ParsesSampleJsonToMetricValues()
    {
        WeatherReading r = WeatherParser.Parse(Report(), "metric");

        Assert.Equal(WeatherState.Ok, r.State);
        Assert.Equal(21.4, r.Temp);
        Assert.Equal(20.9, r.Feels);
        Assert.Equal(19.8, r.Min);
        Assert.Equal(23.1, r.Max);
        Assert.Equal(55, r.Humidity);
        Assert.Equal("Partly Cloudy", r.Text);
        Assert.Equal("SW", r.WindDir);
        Assert.Equal(3, r.Beaufort);
        Assert.Equal("wx-partly", r.Icon);
        Assert.Equal("Prague CZ", r.City);
        Assert.Equal(3.6, r.Wind!.Value, 1);
    }

    // T02 sec 5.2
    [Fact]
    public void T02_Id800NightIconMapsToClearNight()
    {
        WeatherReading r = WeatherParser.Parse(Report(id: 800, icon: "01n"), "metric");

        Assert.Equal("Clear", r.Text);
        Assert.Equal("wx-clear-night", r.Icon);
    }

    [Fact]
    public void T02_Id800DayIconMapsToSunny()
    {
        WeatherReading r = WeatherParser.Parse(Report(id: 800, icon: "01d"), "metric");

        Assert.Equal("Sunny", r.Text);
        Assert.Equal("wx-clear", r.Icon);
    }

    // T03 sec 5.3
    [Fact]
    public void T03_ImperialConvertsTemperatureAndWind()
    {
        WeatherReading r = WeatherParser.Parse(Report(), "imperial");

        Assert.Equal(WeatherState.Ok, r.State);
        Assert.Equal(70.5, r.Temp);
        Assert.Equal(8.1, r.Wind!.Value, 1);
    }

    [Theory]
    [InlineData("-0.04", 0.0)]
    [InlineData("0.05", 0.1)]
    [InlineData("-0.05", -0.1)]
    public void T03_MetricRoundingIsHalfAwayFromZeroAndNeverNegativeZero(string temp, double expected)
    {
        WeatherReading r = WeatherParser.Parse(Report(temp: temp, feels: temp, min: temp, max: temp), "metric");

        Assert.Equal(WeatherState.Ok, r.State);
        Assert.Equal(expected, r.Temp);
        Assert.Equal(expected, r.Min);
        Assert.False(expected == 0.0 && double.IsNegative(r.Temp!.Value));
    }

    // T373: temperature keeps one decimal from parser to text.
    [Theory]
    [InlineData("14.5", "14.5")]
    [InlineData("14.46", "14.5")]
    [InlineData("14", "14.0")]
    [InlineData("-0.04", "0.0")]
    public void T373_TemperatureTextHasOneDecimal(string temp, string expected)
    {
        WeatherReading r = WeatherParser.Parse(Report(temp: temp), "metric");

        Assert.EndsWith("  " + expected + "\u00B0C", OpenTurzx.Core.Render.WeatherText.Compose(r));
    }

    // T04 sec 5.4
    [Fact]
    public void T04_MissingMainTempIsBadResponseWithoutException()
    {
        WeatherReading r = WeatherParser.Parse(Report(temp: null), "metric");

        Assert.Equal(WeatherState.BadResponse, r.State);
        Assert.Null(r.Temp);
        Assert.Null(r.Feels);
        Assert.Null(r.Min);
        Assert.Null(r.Max);
        Assert.Null(r.Humidity);
        Assert.Null(r.Wind);
        Assert.Equal("", r.Text);
        Assert.Equal("wx-unknown", r.Icon);
    }

    [Fact]
    public void T04_NullMainTempIsBadResponseWithoutException()
    {
        WeatherReading r = WeatherParser.Parse(Report(temp: "null"), "metric");

        Assert.Equal(WeatherState.BadResponse, r.State);
        Assert.Null(r.Temp);
        Assert.Null(r.Feels);
        Assert.Null(r.Wind);
        Assert.Equal("wx-unknown", r.Icon);
    }

    [Fact]
    public void T04_MissingFeelsLikeAndWindUseDefaults()
    {
        WeatherReading r = WeatherParser.Parse(Report(feels: null, speed: null, deg: null), "metric");

        Assert.Equal(WeatherState.Ok, r.State);
        Assert.Equal(21.4, r.Temp);
        Assert.Equal(21.4, r.Feels);
        Assert.Equal(0.0, r.Wind!.Value, 1);
    }

    // T05 sec 5.5
    [Fact]
    public void T05_RequestHasCoordinatesMetricUnitsAndLanguage()
    {
        string uri = WeatherRequest.BuildUri(Settings(), "cs");

        Assert.StartsWith("https://api.openweathermap.org/data/2.5/weather?", uri, StringComparison.Ordinal);
        IDictionary<string, string> q = Query(uri);
        Assert.Equal(50.08, double.Parse(q["lat"], CultureInfo.InvariantCulture), 4);
        Assert.Equal(14.42, double.Parse(q["lon"], CultureInfo.InvariantCulture), 4);
        Assert.Equal("metric", q["units"]);
        Assert.Equal("cz", q["lang"]);
        Assert.Equal(FakeKey, q["appid"]);
    }

    [Fact]
    public void T05_RequestAlwaysMetricEvenWhenImperialSelected()
    {
        string uri = WeatherRequest.BuildUri(Settings(units: "imperial"), "en");

        Assert.Equal("metric", Query(uri)["units"]);
    }

    [Fact]
    public void T05_StoredLanguageNeverPinsWeatherLang()
    {
        string uri = WeatherRequest.BuildUri(Settings(language: "de"), "cs");

        Assert.Equal("cz", Query(uri)["lang"]);
    }

    [Theory]
    [InlineData("cs", "cz")]
    [InlineData("sk", "sk")]
    [InlineData("hu", "hu")]
    [InlineData("zh-CN", "zh_cn")]
    [InlineData("zh-TW", "zh_tw")]
    [InlineData("ja", "ja")]
    [InlineData("ko", "kr")]
    [InlineData("fr", "fr")]
    [InlineData("de", "de")]
    [InlineData("pl", "pl")]
    [InlineData("it", "it")]
    [InlineData("ua", "ua")]
    [InlineData("uk", "ua")]
    [InlineData("es", "en")]
    [InlineData("cs-CZ", "cz")]
    [InlineData("de-DE", "de")]
    [InlineData("cs_CZ", "cz")]
    [InlineData("fr-FR", "fr")]
    [InlineData("ko-KR", "kr")]
    [InlineData("zh-Hant-TW", "zh_tw")]
    [InlineData("zh-Hans-CN", "zh_cn")]
    [InlineData("pl-PL", "pl")]
    public void T05_LanguageMapRows(string uiLang, string expectedLang)
    {
        string uri = WeatherRequest.BuildUri(Settings(), uiLang);

        Assert.Equal(expectedLang, Query(uri)["lang"]);
    }

    private static IDictionary<string, string> Query(string uri)
    {
        int at = uri.IndexOf('?', StringComparison.Ordinal);
        Assert.True(at >= 0, "URI has no query string");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in uri[(at + 1)..].Split('&'))
        {
            int eq = part.IndexOf('=', StringComparison.Ordinal);
            Assert.True(eq > 0, "query part without '='");
            map[part[..eq]] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return map;
    }

    // T06 sec 5.6: every id band of sec 2.1 and 2.2, plus unknown ids.
    [Theory]
    [InlineData(200, "11d", "Thundershower", "wx-thunder")]
    [InlineData(232, "11n", "Thundershower", "wx-thunder")]
    [InlineData(300, "09d", "Drizzle", "wx-drizzle")]
    [InlineData(321, "09d", "Drizzle", "wx-drizzle")]
    [InlineData(500, "10d", "Light Rain", "wx-rain-light")]
    [InlineData(501, "10d", "Moderate Rain", "wx-rain")]
    [InlineData(502, "10d", "Heavy Rain", "wx-rain-heavy")]
    [InlineData(504, "10d", "Heavy Rain", "wx-rain-heavy")]
    [InlineData(511, "13d", "Freezing Rain", "wx-freezing-rain")]
    [InlineData(520, "09d", "Shower Rain", "wx-shower")]
    [InlineData(531, "09d", "Shower Rain", "wx-shower")]
    [InlineData(599, "10d", "Shower Rain", "wx-shower")]
    [InlineData(600, "13d", "Light Snow", "wx-snow-light")]
    [InlineData(601, "13d", "Snow", "wx-snow")]
    [InlineData(602, "13d", "Heavy Snow", "wx-snow-heavy")]
    [InlineData(611, "13d", "Sleet", "wx-sleet")]
    [InlineData(616, "13d", "Sleet", "wx-sleet")]
    [InlineData(620, "13d", "Snow Flurry", "wx-snow")]
    [InlineData(699, "13d", "Snow Flurry", "wx-snow")]
    [InlineData(701, "50d", "Mist", "wx-mist")]
    [InlineData(711, "50d", "Haze", "wx-haze")]
    [InlineData(721, "50d", "Haze", "wx-haze")]
    [InlineData(731, "50d", "Dust", "wx-dust")]
    [InlineData(741, "50d", "Fog", "wx-fog")]
    [InlineData(751, "50d", "Dust", "wx-dust")]
    [InlineData(761, "50d", "Dust", "wx-dust")]
    [InlineData(762, "50d", "Haze", "wx-haze")]
    [InlineData(771, "50d", "Windy", "wx-wind")]
    [InlineData(781, "50d", "Tornado", "wx-tornado")]
    [InlineData(800, "01d", "Sunny", "wx-clear")]
    [InlineData(800, "01n", "Clear", "wx-clear-night")]
    [InlineData(801, "02d", "Partly Cloudy", "wx-partly")]
    [InlineData(801, "02n", "Partly Cloudy", "wx-partly-night")]
    [InlineData(802, "03d", "Partly Cloudy", "wx-partly")]
    [InlineData(802, "03n", "Partly Cloudy", "wx-partly-night")]
    [InlineData(803, "04d", "Cloudy", "wx-cloudy")]
    [InlineData(803, "04n", "Cloudy", "wx-cloudy")]
    [InlineData(804, "04d", "Overcast", "wx-overcast")]
    [InlineData(199, "04d", "Cloudy", "wx-cloudy")]
    [InlineData(799, "04d", "Cloudy", "wx-cloudy")]
    public void T06_IdBandsMapToTextAndIcon(int id, string icon, string text, string iconId)
    {
        ConditionDisplay d = WeatherMapping.TextAndIcon(id, icon);

        Assert.Equal(text, d.Text);
        Assert.Equal(iconId, d.Icon);
    }

    // T07 sec 5.7
    [Theory]
    [InlineData(0.29, 0)]
    [InlineData(0.3, 1)]
    [InlineData(32.6, 11)]
    [InlineData(32.7, 12)]
    public void T07_BeaufortThresholds(double metersPerSecond, int expected)
    {
        Assert.Equal(expected, WeatherMapping.Beaufort(metersPerSecond));
    }

    [Theory]
    [InlineData(0, "N")]
    [InlineData(22, "N")]
    [InlineData(23, "NE")]
    [InlineData(337, "NW")]
    [InlineData(360, "N")]
    [InlineData(-45, "NW")]
    public void T07_CompassPoints(double degrees, string expected)
    {
        Assert.Equal(expected, WeatherMapping.Compass(degrees));
    }

    // T09 sec 5.9
    [Theory]
    [InlineData(1, 10)]
    [InlineData(5000, 720)]
    [InlineData(30, 30)]
    public void T09_RefreshMinutesClamp(int refreshMinutes, int expected)
    {
        WeatherSettings n = WeatherSettings.Clamp(Settings(refresh: refreshMinutes));

        Assert.Equal(expected, n.RefreshMinutes);
    }

    [Fact]
    public void T09_UnknownUnitsBecomeMetric()
    {
        WeatherSettings n = WeatherSettings.Clamp(Settings(units: "foo"));

        Assert.Equal("metric", n.Units);
    }

    [Fact]
    public void T09_ImperialStaysImperial()
    {
        WeatherSettings n = WeatherSettings.Clamp(Settings(units: "imperial"));

        Assert.Equal("imperial", n.Units);
    }

    [Fact]
    public void T09_UnknownLanguageBecomesAuto()
    {
        WeatherSettings n = WeatherSettings.Clamp(Settings(language: "klingon"));

        Assert.Equal("auto", n.Language);
    }

    [Fact]
    public void T09_KnownLanguageIsKept()
    {
        WeatherSettings n = WeatherSettings.Clamp(Settings(language: "cs"));

        Assert.Equal("cs", n.Language);
    }
}
