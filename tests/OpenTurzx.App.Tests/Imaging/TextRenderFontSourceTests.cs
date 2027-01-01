// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T1268: the WPF rasterizer is the font source for theme fallbacks (S03 sec 3.4).
public class TextRenderFontSourceTests
{
    [Fact]
    public void Rasterizer_IsThemeFontSource()
    {
        using var rasterizer = new WpfTextRasterizer();
        Assert.IsAssignableFrom<IThemeFontSource>((object)rasterizer);
    }

    [Fact]
    public void RegisteredAssetFamily_CountsAsInstalled_AndChangesTheVersion()
    {
        using var rasterizer = new WpfTextRasterizer();
        var source = Assert.IsAssignableFrom<IThemeFontSource>((object)rasterizer);
        string name = "T1268-" + Guid.NewGuid().ToString("N");
        Assert.False(source.IsInstalled(name));
        Assert.False(source.IsInstalled(" "));
        int version = source.FontsVersion;
        WpfFontCatalog.AssetFamilies[name] = new Uri(Path.GetTempPath());
        try
        {
            Assert.True(source.IsInstalled(" " + name + " "));
            Assert.NotEqual(version, source.FontsVersion);
        }
        finally
        {
            WpfFontCatalog.AssetFamilies.TryRemove(name, out _);
        }
    }
}
