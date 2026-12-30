using System.Linq;
// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

public class WeatherIconTests
{
    private sealed class FakeWxData(WeatherReading? reading) : IRenderData
    {
        public double? GetValue(string key) => null;
        public string? GetText(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
        public IWeatherRenderData? Weather { get; } = reading is null ? null : new Holder(reading);

        private sealed class Holder(WeatherReading r) : IWeatherRenderData
        {
            public WeatherReading? Current => r;
        }
    }

    [Theory]
    [InlineData("monoOutline")]
    [InlineData("monoFilled")]
    [InlineData("classicColor")]
    [InlineData("modern")]
    public void GdiWeatherIcon_DrawsAllStylesAndConditions(string style)
    {
        foreach (var code in new[] { "01d", "01n", "02d", "03d", "04d", "09d", "10d", "11d", "13d", "50d" })
        {
            var img = GdiWeatherIcon.Draw(code, 48, style, 0xFF00AAFFu);
            Assert.NotNull(img);
            Assert.Equal(48, img!.Width);
            Assert.Equal(48, img.Height);
            Assert.Contains(img.Pixels, p => (p >> 24) > 0);
        }
    }

    [Fact]
    public void OpenThemeRenderer_WeatherDisplayModes_IconAndBoth_RenderWithIndependentSizes()
    {
        var r = new WeatherReading(WeatherState.Ok, 22.0, 21.0, 18.0, 24.0, 60, 3.0, "NW", 2, 800, "Clear", "01d", "Prague");
        var data = new FakeWxData(r);
        using var rasterizer = new WpfTextRasterizer();
        var renderer = new OpenThemeRenderer(new WicImageDecoder(), rasterizer);

        var iconOnly = new OpenWeatherElement
        {
            Id = "wx1", Kind = "weather", X = 10, Y = 10, Visible = true,
            Field = "text", Unit = "", DisplayMode = "icon", IconSet = "modern", IconSize = 64,
            Font = new OpenFont { Family = "Roboto", Size = 14, Color = "#FFFFFF", Align = "left" },
        };
        var bothTop = new OpenWeatherElement
        {
            Id = "wx2", Kind = "weather", X = 10, Y = 10, Visible = true,
            Field = "temperature", Unit = "°C", DisplayMode = "both", IconSet = "monoOutline", IconSize = 48, IconPosition = "top", IconGap = 8,
            Font = new OpenFont { Family = "Roboto", Size = 18, Color = "#FFFFFF", Align = "left" },
        };

        var doc1 = new OpenThemeDocument { Canvas = new OpenCanvas { Width = 200, Height = 200 }, Elements = new OpenElement[] { iconOnly } };
        var frame1 = renderer.Render(doc1, data, DateTime.Now);
        Assert.Contains(frame1.Pixels, p => (p >> 24) > 0);

        var doc2 = new OpenThemeDocument { Canvas = new OpenCanvas { Width = 200, Height = 200 }, Elements = new OpenElement[] { bothTop } };
        var frame2 = renderer.Render(doc2, data, DateTime.Now);
        Assert.Contains(frame2.Pixels, p => (p >> 24) > 0);

        // No weather data -> icon-only element renders nothing
        var emptyFrame = renderer.Render(doc1, new FakeWxData(null), DateTime.Now);
        Assert.DoesNotContain(emptyFrame.Pixels, p => p != 0xFF000000u);
    }

    [Fact]
    public void WxCloudy_DiffersFromWxClear_AndModernDiffersFromClassic()
    {
        var sun = GdiWeatherIcon.Draw("wx-clear", 48, "modern", 0xFFFFFFFFu)!;
        var cloud = GdiWeatherIcon.Draw("wx-cloudy", 48, "modern", 0xFFFFFFFFu)!;
        var rain = GdiWeatherIcon.Draw("wx-rain", 48, "modern", 0xFFFFFFFFu)!;
        var classic = GdiWeatherIcon.Draw("wx-cloudy", 48, "classicColor", 0xFFFFFFFFu)!;
        Assert.False(sun.Pixels.SequenceEqual(cloud.Pixels), "wx-cloudy must not render as wx-clear (sun)");
        Assert.False(cloud.Pixels.SequenceEqual(rain.Pixels), "wx-rain must differ from wx-cloudy");
        Assert.False(cloud.Pixels.SequenceEqual(classic.Pixels), "modern (color outline) must differ from classicColor (filled)");
    }

    [Fact]
    public void Overcast_MonoDiffersFromColored_InBothOutlineAndFilled()
    {
        var mo = GdiWeatherIcon.Draw("wx-overcast", 48, "monoOutline", 0xFFFFFFFFu)!;
        var co = GdiWeatherIcon.Draw("wx-overcast", 48, "colorOutline", 0xFFFFFFFFu)!;
        var mf = GdiWeatherIcon.Draw("wx-overcast", 48, "monoFilled", 0xFFFFFFFFu)!;
        var cf = GdiWeatherIcon.Draw("wx-overcast", 48, "colorFilled", 0xFFFFFFFFu)!;
        Assert.False(mo.Pixels.SequenceEqual(co.Pixels), "monoOutline overcast must differ from colorOutline overcast");
        Assert.False(mf.Pixels.SequenceEqual(cf.Pixels), "monoFilled overcast must differ from colorFilled overcast");
    }

    [Theory]
    [InlineData("monoOutline")]
    [InlineData("monoFilled")]
    [InlineData("colorOutline")]
    [InlineData("colorFilled")]
    [InlineData("classicColor")]
    [InlineData("realistic")]
    public void MoonIcon_AllSixStyles_RenderNonEmptyPixels(string style)
    {
        var img = OpenTurzx.App.Imaging.GdiWeatherIcon.Draw("moon:15", 48, style, 0xFFFFFFFFu);
        Assert.NotNull(img);
        Assert.Equal(48, img!.Width);
        Assert.Equal(48, img.Height);
        int opaque = 0;
        foreach (uint px in img.Pixels)
            if ((px >> 24) > 20) opaque++;
        Assert.True(opaque > 200, $"Expected visible moon pixels for style {style}, got {opaque}");
    }
}
