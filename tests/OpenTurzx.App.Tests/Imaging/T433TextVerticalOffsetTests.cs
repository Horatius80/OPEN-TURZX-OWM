// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using System.Windows;
using System.Windows.Media;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T433: text ink starts at the GDI+ line top (no WPF half-leading above the glyphs).
[Collection("Views")]
public class T433TextVerticalOffsetTests
{
    private static void AssertFontResolves(string family)
    {
        var tf = new Typeface(new FontFamily(family), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Assert.True(tf.TryGetGlyphTypeface(out var gt), $"font '{family}' must be installed for T433");
        Assert.True(gt.FamilyNames.Values.Concat(gt.Win32FamilyNames.Values).Any(n => family.StartsWith(n, System.StringComparison.OrdinalIgnoreCase)),
            $"font '{family}' resolved to a fallback family");
    }

    private static int InkTop(Bgra32Image img)
    {
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
                if ((img.Pixels[y * img.Width + x] >> 24) > 128) return y;
        return -1;
    }

    private static Bgra32Image Draw(string family, double size, bool bold, string text = "0123456789")
    {
        AssertFontResolves(family);
        using var r = new WpfTextRasterizer();
        var img = ((ITextRasterizer)r).Draw(text, family, size, 0xFFFFFFFF, bold);
        Assert.NotNull(img);
        return img!;
    }

    [Theory]
    [InlineData("Alien Encounters", 32.0, false, 1)]
    [InlineData("Alien Encounters", 32.0, true, 1)]
    [InlineData("Alien Encounters", 35.0, false, 1)]
    [InlineData("Alien Encounters", 53.0, false, 1)]
    [InlineData("Bahnschrift Condensed", 85.0, true, 6)]
    [InlineData("Arial", 29.0, false, 6)]
    public void InkTop_matches_GdiPlus_line_top(string family, double size, bool bold, int expected)
    {
        var img = Draw(family, size, bold);
        int top = InkTop(img);
        Assert.InRange(top, expected - 1, expected + 1);
    }

    [Fact]
    public void Control_font_height_unchanged()
    {
        var img = Draw("Segoe UI", 24, false);
        Assert.InRange(img.Height, 18, 40);
    }
}
