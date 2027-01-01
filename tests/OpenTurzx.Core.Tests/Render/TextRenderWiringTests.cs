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

// T1268: theme fallback fonts wired into every drawn and measured text (S03 sec 3.4). Fakes only.
public class TextRenderWiringTests
{
    private const string Default = "Segoe UI";
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0);

    private class PlainRasterizer : ITextRasterizer
    {
        public List<(string Text, string Family)> Draws { get; } = new();

        public bool Anchored { get; init; }

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => Layer(text, family, argb);

        public Bgra32Image? DrawAnchored(string text, string family, double sizePx, uint argb, bool bold, string align) =>
            Anchored ? Layer(text, family, argb) : null;

        // Width depends on the family, so a measured box shows which family was used.
        private Bgra32Image Layer(string text, string family, uint argb)
        {
            Draws.Add((text, family));
            int w = family.Length;
            var pixels = new uint[w * 10];
            Array.Fill(pixels, argb);
            return new Bgra32Image(w, 10, pixels);
        }
    }

    private sealed class FontRasterizer : PlainRasterizer, IThemeFontSource
    {
        public HashSet<string> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<OpenThemeWarning> Warnings { get; } = new();
        public int Queries { get; private set; }
        public int FontsVersion { get; set; }

        public FontRasterizer(params string[] installed) => Installed.UnionWith(installed);

        public bool IsInstalled(string family)
        {
            Queries++;
            return Installed.Contains(family);
        }

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            family = string.Empty;
            return false;
        }

        public void Warn(OpenThemeWarning w) => Warnings.Add(w);
    }

    private static OpenFont Font(string family, string[]? fallback = null, string? fontAsset = null) => new()
    {
        Family = family,
        Fallback = fallback!,
        FontAsset = fontAsset,
        Size = 12,
        Align = "left",
        Color = "#FFFFFF",
    };

    private static string Drawn(PlainRasterizer r, OpenFont font)
    {
        r.Draws.Clear();
        TextLayout.Place(r, "x", font, 0xFFFFFFFFu, 0, 0, 0);
        return Assert.Single(r.Draws).Family;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingPrimary_UsesFirstAvailableFallback_OnBothDrawPaths(bool anchored)
    {
        var r = new FontRasterizer("C") { Anchored = anchored };
        Assert.Equal("C", Drawn(r, Font("A", new[] { "B", "C" })));
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void InstalledPrimary_ReachesRasterizerUnchanged_EvenWithFontAsset()
    {
        var r = new FontRasterizer("My Font", "B");
        Assert.Equal("My Font", Drawn(r, Font("My Font", new[] { "B" }, "f.ttf")));
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void InstalledLookAlike_WinsOverFallback()
    {
        var r = new FontRasterizer("Barlow SemiBold", "B");
        Assert.Equal("Barlow SemiBold", Drawn(r, Font("Bahnschrift", new[] { "B" })));
    }

    [Theory]
    [InlineData("A", null)]
    [InlineData("A", "")]
    [InlineData("A", "B")]
    [InlineData("", null)]
    public void NothingAvailable_UsesDefault_AndWarnsOnce(string family, string? fallback)
    {
        var r = new FontRasterizer();
        OpenFont font = Font(family, fallback is null ? null : fallback.Length == 0 ? Array.Empty<string>() : new[] { fallback });
        for (int i = 0; i < 3; i++) Assert.Equal(Default, Drawn(r, font));
        r.FontsVersion++;
        Assert.Equal(Default, Drawn(r, font));
        OpenThemeWarning w = Assert.Single(r.Warnings);
        Assert.Equal("W-FONT", w.Code);
        Assert.StartsWith("no requested font", w.Message);
    }

    [Fact]
    public void TwoMissingFonts_WarnTwice()
    {
        var r = new FontRasterizer();
        Drawn(r, Font("A"));
        Drawn(r, Font("B"));
        Assert.Equal(2, r.Warnings.Count);
    }

    [Fact]
    public void Resolution_IsCached_UntilFontsVersionChanges()
    {
        var r = new FontRasterizer("B");
        OpenFont font = Font("A", new[] { "B" });
        Assert.Equal("B", Drawn(r, font));
        int queries = r.Queries;
        r.Installed.Add("A");
        Assert.Equal("B", Drawn(r, font));
        Assert.Equal(queries, r.Queries);
        r.FontsVersion++;
        Assert.Equal("A", Drawn(r, font));
    }

    [Fact]
    public void TwoSources_DoNotShareTheCache()
    {
        OpenFont font = Font("A", new[] { "B" });
        Assert.Equal("B", Drawn(new FontRasterizer("B"), font));
        Assert.Equal("A", Drawn(new FontRasterizer("A"), font));
    }

    [Fact]
    public void PlainRasterizer_KeepsTheFamily()
    {
        Assert.Equal("A", Drawn(new PlainRasterizer(), Font("A", new[] { "B" })));
    }

    [Theory]
    [InlineData("forecast3Row")]
    [InlineData("forecast3Col")]
    public void Forecast_DerivedFontKeepsFallback(string mode)
    {
        var r = new FontRasterizer("C");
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
            Font = Font("A", new[] { "C" }),
        };
        var day = new WeatherForecastDay(new DateOnly(2026, 11, 16), 1, 5, "03d", "Cloudy", 40);
        var reading = new WeatherReading(WeatherState.Ok, 2, 1, 1, 5, 50, 1.0, "SW", 1, 802, "Cloudy", "03d", "Prague", Forecast: new[] { day });
        new OpenThemeRenderer(new NoImages(), r).Render(Doc(wx), new WeatherData(reading), Now);
        Assert.Contains(r.Draws, d => d.Text.Contains("40%"));
        Assert.All(r.Draws, d => Assert.Equal("C", d.Family));
    }

    [Fact]
    public void Box_MeasuresWithTheResolvedFamily()
    {
        var r = new FontRasterizer("Fallback Family");
        var box = RenderGeometry.Box(Label(Font("A", new[] { "Fallback Family" })), new RenderGeometryContext(r, null, Now));
        Assert.Equal("Fallback Family".Length, box.W);
    }

    [Fact]
    public void Labels_DifferingOnlyInFallback_DoNotShareTheCachedLayer()
    {
        var r = new FontRasterizer("B", "C");
        var renderer = new OpenThemeRenderer(new NoImages(), r);
        renderer.Render(Doc(Label(Font("A", new[] { "B" }))), new WeatherData(null), Now);
        renderer.Render(Doc(Label(Font("A", new[] { "C" }))), new WeatherData(null), Now);
        Assert.Equal(new[] { "B", "C" }, r.Draws.Select(d => d.Family));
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

    private static OpenThemeDocument Doc(OpenElement e) => new()
    {
        SchemaVersion = "1.0",
        Name = "Fonts",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 96, Height = 32 },
        Background = "#000000",
        RefreshMs = 1000,
        Elements = new OpenElement[] { e },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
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
