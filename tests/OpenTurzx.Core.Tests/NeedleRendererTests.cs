// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests;

public sealed class NeedleRendererTests
{
    private sealed class StubDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => new(1, 1, new uint[] { 0xFFFFFFFFu });
    }

    private sealed class DictRenderData(double? val) : IRenderData
    {
        public double? GetValue(string key) => val;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    [Fact]
    public void AngleFor_MatchesRingConvention_AndReverse()
    {
        var n = new OpenNeedleElement { StartAngle = 225, Sweep = 270, Reverse = false };
        Assert.Equal(225, NeedleRenderer.AngleFor(n, 0.0), 6);
        Assert.Equal(360, NeedleRenderer.AngleFor(n, 0.5), 6);
        Assert.Equal(495, NeedleRenderer.AngleFor(n, 1.0), 6);

        n.Reverse = true;
        Assert.Equal(495, NeedleRenderer.AngleFor(n, 0.0), 6);
        Assert.Equal(225, NeedleRenderer.AngleFor(n, 1.0), 6);
    }

    [Fact]
    public void SharedThresholds_ColorNeedleAndScaleTicks()
    {
        var n = new OpenNeedleElement
        {
            NeedleColor = "#00AAFF",
            DialTickColor = "#D8E2EF",
            DialUseThresholds = true,
            Thresholds = new OpenThresholds { WarnAt = 70, WarnColor = "#F5AF32", CritAt = 85, CritColor = "#E85656" },
        };

        Assert.Equal("#00AAFF", NeedleRenderer.EffectiveNeedleColor(n, 0.50));
        Assert.Equal("#F5AF32", NeedleRenderer.EffectiveNeedleColor(n, 0.75));
        Assert.Equal("#E85656", NeedleRenderer.EffectiveNeedleColor(n, 0.90));

        Assert.Equal("#D8E2EF", NeedleRenderer.TickColorFor(n, 0.60));
        Assert.Equal("#F5AF32", NeedleRenderer.TickColorFor(n, 0.70));
        Assert.Equal("#E85656", NeedleRenderer.TickColorFor(n, 0.90));

        n.DialUseThresholds = false;
        Assert.Equal("#D8E2EF", NeedleRenderer.TickColorFor(n, 0.95));
    }

    [Fact]
    public void RoundTrip_OpenThemeWriterAndLoader_PreservesAllNeedleAndDialProperties()
    {
        var needle = new OpenNeedleElement
        {
            Kind = "needle",
            Id = "needle-1",
            Title = "CPU Gauge",
            X = 40,
            Y = 50,
            Visible = true,
            Alpha = 255,
            Binding = new OpenBinding { Key = "cpu.power", Sub = "", Min = 0, Max = 195, ShowUnit = true, History = 10 },
            Diameter = 220,
            NeedleStyle = "floatingRect",
            StartAngle = 210,
            Sweep = 300,
            Reverse = true,
            NeedleColor = "#FF5722",
            AccentColor = "#FFFFFF",
            LengthPct = 88,
            Width = 14,
            RectAspect = 0.45,
            HubSize = 0,
            Shadow = true,
            Thresholds = new OpenThresholds { WarnAt = 75, WarnColor = "#FFA000", CritAt = 90, CritColor = "#FF2222" },
            DialVisible = true,
            DialBgStyle = "neumorphic",
            DialColor = "#1E242E",
            DialAlpha = 200,
            DialBorderWidth = 3,
            DialBorderColor = "#445566",
            DialTickStyle = "dots",
            DialTickColor = "#CCDDEE",
            DialTickSize = 14,
            DialUseThresholds = true,
        };

        var doc = new OpenThemeDocument
        {
            Name = "NeedleTest",
            Canvas = new OpenCanvas { Width = 480, Height = 320 },
            Background = "#000000",
            Elements = new OpenElement[] { needle },
        };

        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        ms.Position = 0;

        OpenThemeDocument loaded = OpenThemeLoader.Load(ms);
        Assert.Empty(loaded.Warnings);
        var got = Assert.IsType<OpenNeedleElement>(Assert.Single(loaded.Elements));
        Assert.Equal(220, got.Diameter);
        Assert.Equal("floatingRect", got.NeedleStyle);
        Assert.Equal(0.45, got.RectAspect, 4);
        Assert.Equal(195, got.Binding!.Max, 4);
        Assert.True(got.Reverse);
        Assert.Equal("neumorphic", got.DialBgStyle);
        Assert.Equal("dots", got.DialTickStyle);
        Assert.Equal(200, got.DialAlpha);
        Assert.True(got.DialUseThresholds);
        Assert.NotNull(got.Thresholds);
        Assert.Equal(75, got.Thresholds!.WarnAt);
    }

    [Fact]
    public void OpenThemeRenderer_RendersNeedle_WithAndWithoutDial_AndEmitsTurExportLoss()
    {
        var needle = new OpenNeedleElement
        {
            Kind = "needle",
            Id = "needle-render",
            Title = "CPU",
            X = 20,
            Y = 20,
            Visible = true,
            Alpha = 255,
            Diameter = 120,
            NeedleStyle = "classicAuto",
            Binding = new OpenBinding { Key = "cpu.load", Sub = "", Min = 0, Max = 100, ShowUnit = true, History = 10 },
            DialVisible = true,
            DialTickStyle = "lines",
        };
        var doc = new OpenThemeDocument
        {
            Name = "NeedleRender",
            Canvas = new OpenCanvas { Width = 200, Height = 200 },
            Background = "#000000",
            Elements = new OpenElement[] { needle },
        };

        var renderer = new OpenThemeRenderer(new StubDecoder());
        Bgra32Image imgWithDial = renderer.Render(doc, new DictRenderData(65), DateTime.UtcNow);
        int nonBlackWithDial = imgWithDial.Pixels.Count(p => (p & 0x00FFFFFFu) != 0);
        Assert.True(nonBlackWithDial > 500, $"Expected visible dial + needle pixels, got {nonBlackWithDial}");

        needle.DialVisible = false;
        Bgra32Image imgNoDial = renderer.Render(doc, new DictRenderData(65), DateTime.UtcNow);
        int nonBlackNoDial = imgNoDial.Pixels.Count(p => (p & 0x00FFFFFFu) != 0);
        Assert.True(nonBlackNoDial > 20 && nonBlackNoDial < nonBlackWithDial,
            $"Expected standalone needle pixels ({nonBlackNoDial}) < with dial ({nonBlackWithDial})");

        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        ConvertResult conv = ThemeConverter.Convert(ms.ToArray(), ConvertDirection.OtToTur);
        Assert.Contains(conv.Losses, l => l.Code == "W-LOSS-NEEDLE");
    }

    [Fact]
    public void GtCockpitTheme_LoadsCleanlyWithZeroWarnings_AndContainsSevenNeedles()
    {
        string? repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string themeDir = Path.Combine(repoRoot, "themes", "4801920", "GT_Cockpit");
        string othemePath = Path.Combine(repoRoot, "themes", "4801920", "GT_Cockpit_3D_Carbon.openturzx");
        Assert.True(Directory.Exists(themeDir), $"Missing {themeDir}");
        Assert.True(File.Exists(othemePath), $"Missing {othemePath}");

        OpenThemeDocument docFolder = OpenThemeLoader.LoadFolder(themeDir);
        Assert.Empty(docFolder.Warnings);
        Assert.Equal(7, docFolder.Elements.OfType<OpenNeedleElement>().Count());

        using FileStream fs = File.OpenRead(othemePath);
        OpenThemeDocument docZip = OpenThemeLoader.Load(fs);
        Assert.Empty(docZip.Warnings);
        Assert.Equal(docFolder.Elements.Count, docZip.Elements.Count);
    }
}
