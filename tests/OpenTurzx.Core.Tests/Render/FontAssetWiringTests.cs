// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T1269: a theme fontAsset is used for drawing (S03 sec 3.4). Fakes only.
public class FontAssetWiringTests
{
    private const string Default = "Segoe UI";
    private const string Asset = "f.ttf";
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0);

    private class PlainRasterizer : ITextRasterizer
    {
        public List<(string Text, string Family)> Draws { get; } = new();

        public bool Anchored { get; init; }

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => Layer(text, family, argb);

        public Bgra32Image? DrawAnchored(string text, string family, double sizePx, uint argb, bool bold, string align) =>
            Anchored ? Layer(text, family, argb) : null;

        private Bgra32Image Layer(string text, string family, uint argb)
        {
            Draws.Add((text, family));
            var pixels = new uint[100];
            Array.Fill(pixels, argb);
            return new Bgra32Image(10, 10, pixels);
        }
    }

    // The first byte of an asset names the family it declares; 0 = broken file.
    private sealed class FontRasterizer : PlainRasterizer, IThemeFontSource
    {
        public HashSet<string> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<OpenThemeWarning> Warnings { get; } = new();
        public List<(string Name, byte[] Bytes)> Loads { get; } = new();
        public int FontsVersion { get; set; }

        public FontRasterizer(params string[] installed) => Installed.UnionWith(installed);

        public bool IsInstalled(string family) => Installed.Contains(family);

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            Loads.Add((assetName, bytes));
            family = bytes[0] == 0 ? string.Empty : "Loaded" + bytes[0];
            return bytes[0] != 0;
        }

        public void Warn(OpenThemeWarning w) => Warnings.Add(w);
    }

    private static OpenFont Font(string family, string? fontAsset = Asset, string[]? fallback = null) => new()
    {
        Family = family,
        Fallback = fallback!,
        FontAsset = fontAsset,
        Size = 12,
        Align = "left",
        Color = "#FFFFFF",
    };

    private static Dictionary<string, byte[]> Assets(byte[] bytes) => new(StringComparer.Ordinal) { [Asset] = bytes };

    private static string Drawn(PlainRasterizer r, OpenFont font, IReadOnlyDictionary<string, byte[]>? assets)
    {
        r.Draws.Clear();
        TextLayout.Place(r, "x", font, 0xFFFFFFFFu, 0, 0, 0, assets);
        return Assert.Single(r.Draws).Family;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ValidAsset_IsDrawn_LoadedOnce(bool anchored)
    {
        var r = new FontRasterizer("A") { Anchored = anchored };
        var assets = Assets(new byte[] { 1 });
        for (int i = 0; i < 3; i++) Assert.Equal("Loaded1", Drawn(r, Font("A"), assets));
        r.FontsVersion++;
        Assert.Equal("Loaded1", Drawn(r, Font("A"), assets));
        Assert.Single(r.Loads);
        Assert.Empty(r.Warnings);
    }

    [Theory]
    [InlineData(true, "A", null)]
    [InlineData(true, "B", "B")]
    [InlineData(false, "A", null)]
    [InlineData(false, "B", "B")]
    public void BrokenOrMissingAsset_UsesFamilyOrFallback_WarnsOnce(bool broken, string installed, string? fallback)
    {
        var r = new FontRasterizer(installed);
        var assets = broken ? Assets(new byte[] { 0 }) : new Dictionary<string, byte[]>();
        OpenFont font = Font("A", fallback: fallback is null ? null : new[] { fallback });
        for (int i = 0; i < 3; i++) Assert.Equal(installed, Drawn(r, font, assets));
        r.FontsVersion++;
        Assert.Equal(installed, Drawn(r, font, assets));
        OpenThemeWarning w = Assert.Single(r.Warnings);
        Assert.Equal("W-FONT", w.Code);
        Assert.StartsWith("fontAsset could not be loaded: ", w.Message);
        Assert.Equal(broken ? 1 : 0, r.Loads.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrokenOrMissingAsset_NothingInstalled_UsesDefault_WarnsOnce(bool broken)
    {
        var r = new FontRasterizer();
        var assets = broken ? Assets(new byte[] { 0 }) : new Dictionary<string, byte[]>();
        for (int i = 0; i < 3; i++) Assert.Equal(Default, Drawn(r, Font("A"), assets));
        r.FontsVersion++;
        Assert.Equal(Default, Drawn(r, Font("A"), assets));
        Assert.StartsWith("no requested font", Assert.Single(r.Warnings).Message);
    }

    [Fact]
    public void SameName_OtherBytes_LoadsAgain_AndSwitchesBack()
    {
        var r = new FontRasterizer("A");
        var first = Assets(new byte[] { 1 });
        var second = Assets(new byte[] { 2 });
        Assert.Equal("Loaded1", Drawn(r, Font("A"), first));
        Assert.Equal("Loaded2", Drawn(r, Font("A"), second));
        Assert.Equal(2, r.Loads.Count);
        Assert.Equal("Loaded1", Drawn(r, Font("A"), first));
        Assert.Equal(2, r.Loads.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoFontAsset_LoadsNothing(string? fontAsset)
    {
        var r = new FontRasterizer("A");
        Assert.Equal("A", Drawn(r, Font("A", fontAsset), Assets(new byte[] { 1 })));
        Assert.Empty(r.Loads);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void WithoutAssets_NoWarning_LaterMissingNameStillWarnsOnce()
    {
        var r = new FontRasterizer("A");
        Assert.Equal("A", Drawn(r, Font("A"), null));
        Assert.Empty(r.Loads);
        Assert.Empty(r.Warnings);
        var empty = new Dictionary<string, byte[]>();
        Assert.Equal("A", Drawn(r, Font("A"), empty));
        Assert.Equal("A", Drawn(r, Font("A"), empty));
        Assert.Single(r.Warnings);
    }

    [Fact]
    public void PlainRasterizer_KeepsTheFamily()
    {
        Assert.Equal("A", Drawn(new PlainRasterizer(), Font("A"), Assets(new byte[] { 1 })));
    }

    [Fact]
    public void OneRenderer_ThemeSwitch_LeavesNoWrongFont()
    {
        var r = new FontRasterizer("A");
        var renderer = new OpenThemeRenderer(new NoImages(), r);
        renderer.Render(Doc(Label(Font("A")), Assets(new byte[] { 1 })), new WeatherData(null), Now);
        renderer.Render(Doc(Label(Font("A")), Assets(new byte[] { 2 })), new WeatherData(null), Now);
        renderer.Render(Doc(Label(Font("A", null)), new Dictionary<string, byte[]>()), new WeatherData(null), Now);
        Assert.Equal(new[] { "Loaded1", "Loaded2", "A" }, r.Draws.Select(d => d.Family));
    }

    [Theory]
    [InlineData("forecast3Row")]
    [InlineData("forecast3Col")]
    public void Forecast_DerivedFontKeepsFontAsset(string mode)
    {
        var r = new FontRasterizer("A");
        var wx = new OpenWeatherElement
        {
            Kind = "weather",
            Id = "wx",
            Title = string.Empty,
            Visible = true,
            Alpha = 255,
            Field = "text",
            Unit = string.Empty,
            DisplayMode = mode,
            Font = Font("A"),
        };
        var day = new WeatherForecastDay(new DateOnly(2026, 11, 16), 1, 5, "03d", "Cloudy", 40);
        var reading = new WeatherReading(WeatherState.Ok, 2, 1, 1, 5, 50, 1.0, "SW", 1, 802, "Cloudy", "03d", "Prague", Forecast: new[] { day });
        new OpenThemeRenderer(new NoImages(), r).Render(Doc(wx, Assets(new byte[] { 1 })), new WeatherData(reading), Now);
        Assert.Contains(r.Draws, d => d.Text.Contains("40%"));
        Assert.All(r.Draws, d => Assert.Equal("Loaded1", d.Family));
        Assert.Single(r.Loads);
    }

    private static OpenLabelElement Label(OpenFont font) => new()
    {
        Kind = "label",
        Id = "lbl",
        Title = string.Empty,
        Visible = true,
        Alpha = 255,
        Text = "x",
        Font = font,
    };

    private static OpenThemeDocument Doc(OpenElement e, Dictionary<string, byte[]> assets) => new()
    {
        SchemaVersion = "1.0",
        Name = "Fonts",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 96, Height = 32 },
        Background = "#000000",
        RefreshMs = 1000,
        Elements = new OpenElement[] { e },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = assets,
    };

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new InvalidOperationException("no image assets");
    }

    private sealed class WeatherData : IRenderData, IWeatherRenderData
    {
        public WeatherData(WeatherReading? reading) => Current = reading;
        public WeatherReading? Current { get; }
        public IWeatherRenderData? Weather => this;
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }
}
