// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T1324 (R5-A4): editor geometry measures the same localised weather words the renderer draws.
public class RenderGeometryWeatherWordsTests
{
    private static RenderGeometryContext Context() => new(null, null, new DateTime(2027, 1, 1, 12, 0, 0))
    {
        MoonName = _ => "Mesic",
        FeelsWord = () => "Pocit",
    };

    [Fact]
    public void TextOf_MoonPhase_UsesTheLocalisedMoonName()
    {
        var element = new OpenWeatherElement { Field = "moonPhase" };

        Assert.Equal("Mesic", RenderGeometry.TextOf(element, Context()));
    }

    [Fact]
    public void TextOf_Template_UsesTheLocalisedFeelsWordAndMoonName()
    {
        var element = new OpenWeatherElement { Format = "{feelsLabel}|{moon}" };

        Assert.Equal("Pocit|Mesic", RenderGeometry.TextOf(element, Context()));
    }
}
