// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

// T335: weather text "<text> <wind><scale> <temp>" from OWM wind (S03 WR2, S07 sec 2).
public sealed class WeatherWindLineTests
{
    // wind: null = no wind object; otherwise raw JSON members of the wind object.
    private static string Report(string? wind, string temp = "21.4")
    {
        string windPart = wind is null ? "" : ",\"wind\":{" + wind + "}";
        return "{\"weather\":[{\"id\":801,\"description\":\"partly cloudy\",\"icon\":\"02d\"}],"
            + "\"main\":{\"temp\":" + temp + ",\"humidity\":55}" + windPart
            + ",\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";
    }

    private static string Wind(string? speed, string? deg)
    {
        var parts = new List<string>();
        if (speed is not null) parts.Add("\"speed\":" + speed);
        if (deg is not null) parts.Add("\"deg\":" + deg);
        return string.Join(",", parts);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.29, 0)]
    [InlineData(0.3, 1)]
    [InlineData(1.6, 2)]
    [InlineData(3.4, 3)]
    [InlineData(3.6, 3)]
    [InlineData(5.5, 4)]
    [InlineData(8.0, 5)]
    [InlineData(10.8, 6)]
    [InlineData(13.9, 7)]
    [InlineData(17.2, 8)]
    [InlineData(20.8, 9)]
    [InlineData(24.5, 10)]
    [InlineData(28.5, 11)]
    [InlineData(32.6, 11)]
    [InlineData(32.69, 11)]
    [InlineData(32.7, 12)]
    [InlineData(40, 12)]
    [InlineData(-1, 0)]
    public void Beaufort_Table(double speed, int scale)
    {
        Assert.Equal(scale, WeatherMapping.Beaufort(speed));
    }

    [Theory]
    [InlineData(0, "N")]
    [InlineData(22, "N")]
    [InlineData(22.5, "N")]
    [InlineData(23, "NE")]
    [InlineData(45, "NE")]
    [InlineData(67.5, "E")]
    [InlineData(90, "E")]
    [InlineData(112.5, "E")]
    [InlineData(135, "SE")]
    [InlineData(157.5, "S")]
    [InlineData(180, "S")]
    [InlineData(202.5, "S")]
    [InlineData(225, "SW")]
    [InlineData(247.5, "W")]
    [InlineData(270, "W")]
    [InlineData(292.5, "W")]
    [InlineData(315, "NW")]
    [InlineData(337, "NW")]
    [InlineData(337.5, "N")]
    [InlineData(360, "N")]
    [InlineData(720, "N")]
    [InlineData(-45, "NW")]
    [InlineData(-22.5, "N")]
    public void Compass_HalfEven(double deg, string dir)
    {
        Assert.Equal(dir, WeatherMapping.Compass(deg));
    }

    private static string Line(string json, string units = "metric", bool fahrenheit = false,
        System.Func<string>? levelWord = null) =>
        WeatherText.Compose(WeatherParser.Parse(json, units), null, levelWord, fahrenheit);

    [Fact]
    public void Compose_Metric_SW3()
    {
        Assert.Equal("Partly Cloudy SW3Level  21.4\u00B0C", Line(Report(Wind("3.6", "225"))));
    }

    [Fact]
    public void Compose_Imperial_SW3()
    {
        Assert.Equal("Partly Cloudy SW3Level  70.5\u00B0F", Line(Report(Wind("3.6", "225")), "imperial", true));
    }

    [Fact]
    public void Compose_E5()
    {
        Assert.Equal("Partly Cloudy E5Level  21.4\u00B0C", Line(Report(Wind("8.0", "90"))));
    }

    [Fact]
    public void Compose_Scale12_NotTruncated()
    {
        Assert.Equal("Partly Cloudy N12Level  21.4\u00B0C", Line(Report(Wind("33", "337.5"))));
    }

    [Theory]
    [InlineData(null, "Partly Cloudy N0Level  21.4\u00B0C")]
    [InlineData("", "Partly Cloudy N0Level  21.4\u00B0C")]
    [InlineData("\"speed\":8.0", "Partly Cloudy N5Level  21.4\u00B0C")]
    [InlineData("\"deg\":90", "Partly Cloudy E0Level  21.4\u00B0C")]
    [InlineData("\"deg\":\"abc\"", "Partly Cloudy N0Level  21.4\u00B0C")]
    public void Compose_WindAbsentDefaults(string? wind, string expected)
    {
        Assert.Equal(expected, Line(Report(wind)));
    }

    [Fact]
    public void Compose_ChineseLevelWord_PadsLeft6()
    {
        Assert.Equal("Partly Cloudy    N0\u7EA7  21.4\u00B0C", Line(Report(null), levelWord: () => "\u7EA7"));
    }
}
