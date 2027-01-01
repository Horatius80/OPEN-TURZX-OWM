// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T1274: Box measures a text with the fontAsset family from the context assets (S03 sec 3.4).
public class RenderGeometryBoxFontAssetTests
{
    private class RecordingRasterizer : ITextRasterizer, IThemeFontSource
    {
        public List<string> Families { get; } = new();
        public HashSet<string> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<OpenThemeWarning> Warnings { get; } = new();
        public int FontsVersion { get; set; }

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            Families.Add(family);
            var pixels = new uint[100];
            Array.Fill(pixels, argb);
            return new Bgra32Image(10, 10, pixels);
        }

        public Bgra32Image? DrawAnchored(string text, string family, double sizePx, uint argb, bool bold, string align) => null;

        public bool IsInstalled(string family) => Installed.Contains(family);

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            family = "AssetFamily";
            return true;
        }

        public void Warn(OpenThemeWarning w) => Warnings.Add(w);
    }

    private static OpenLabelElement Label() => new()
    {
        Kind = "label",
        Id = "lbl",
        Title = string.Empty,
        Visible = true,
        Alpha = 255,
        Text = "hello",
        Font = new OpenFont
        {
            Family = "ThemeFont",
            Fallback = Array.Empty<string>(),
            FontAsset = "myfont.ttf",
            Size = 12,
            Align = "left",
            Color = "#FFFFFF",
        },
    };

    [Fact]
    public void Box_WithFontAsset_MeasuresWithAssetFamily()
    {
        var rasterizer = new RecordingRasterizer();
        var assets = new Dictionary<string, byte[]> { ["myfont.ttf"] = new byte[] { 1, 2, 3 } };
        var ctx = new RenderGeometryContext(rasterizer, null, DateTime.Now, null, assets);

        RenderGeometry.Box(Label(), ctx);

        Assert.Contains("AssetFamily", rasterizer.Families);
        Assert.DoesNotContain("ThemeFont", rasterizer.Families);
    }
}
