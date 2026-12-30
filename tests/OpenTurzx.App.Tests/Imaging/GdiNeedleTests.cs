// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

public sealed class GdiNeedleTests
{
    [Theory]
    [InlineData("classicAuto")]
    [InlineData("sportNeedle")]
    [InlineData("modernSlim")]
    [InlineData("technicalInstrument")]
    [InlineData("cyberBlade")]
    [InlineData("fantasyAstrolabe")]
    [InlineData("fantasySword")]
    [InlineData("fantasyCrescent")]
    [InlineData("floatingChevron")]
    [InlineData("floatingDot")]
    [InlineData("floatingTriangle")]
    [InlineData("floatingRect")]
    public void Draw_All12BuiltInStyles_ProduceVisiblePixels(string style)
    {
        var el = new OpenNeedleElement
        {
            Diameter = 180,
            NeedleStyle = style,
            DialVisible = true,
            DialBgStyle = "neumorphic",
            DialTickStyle = "lines",
            Thresholds = new OpenThresholds { WarnAt = 70, WarnColor = "#F5AF32", CritAt = 85, CritColor = "#E85656" },
        };

        Bgra32Image? img = GdiNeedle.Draw(el, 0.78);
        Assert.NotNull(img);
        Assert.True(img!.Width >= 160 && img.Height >= 160);
        int visible = img.Pixels.Count(p => (p >> 24) > 0);
        Assert.True(visible > 5000, $"Style '{style}' produced too few visible pixels: {visible}");
    }

    [Theory]
    [InlineData("flat", "lines")]
    [InlineData("radial", "dots")]
    [InlineData("neumorphic", "wedges")]
    [InlineData("rings", "blocks")]
    public void Draw_AllDialBackgroundsAndTickStyles_Succeed(string bgStyle, string tickStyle)
    {
        var el = new OpenNeedleElement
        {
            Diameter = 160,
            NeedleStyle = "classicAuto",
            DialVisible = true,
            DialBgStyle = bgStyle,
            DialTickStyle = tickStyle,
            DialAlpha = 210,
            DialUseThresholds = true,
            Thresholds = new OpenThresholds { WarnAt = 70, WarnColor = "#F5AF32", CritAt = 85, CritColor = "#E85656" },
        };

        Bgra32Image? img = GdiNeedle.Draw(el, 0.5);
        Assert.NotNull(img);
        Assert.True(img!.Pixels.Count(p => (p >> 24) > 0) > 4000);
    }

    [Fact]
    public void PropertyFieldSpec_ExposesBindingMax_OnAllNumericGauges()
    {
        foreach (string kind in new[] { "ring", "bar", "needle", "chart" })
        {
            var rows = PropertyFieldSpec.Rows(kind);
            Assert.NotNull(rows);
            Assert.Contains(rows!, r => r.Id == "binding.max");
        }
    }
}
