// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Fonts;

// Bundled static Roboto Condensed Light (usWeightClass 300): the font file reports weight 300, and the app's BodyFont family
// (pack resources) really renders FontWeights.Light with a thinner stem than Regular (so the face resolves from the pack URI, no fallback).
[Collection("Views")]
public class BundledLightFaceTests
{
    [Fact]
    public void Light_font_file_has_weight_300_and_Roboto_Condensed_family()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "OpenTurzx.App"))) root = root.Parent;
        var gt = new GlyphTypeface(new Uri(Path.Combine(root!.FullName, "src", "OpenTurzx.App", "Assets", "Fonts", "RobotoCondensed-Light.ttf")));
        Assert.Equal(300, gt.Weight.ToOpenTypeWeight());
        Assert.Contains(gt.Win32FamilyNames.Values, n => n.StartsWith("Roboto Condensed", StringComparison.Ordinal));
        Assert.True(gt.CharacterToGlyphMap.ContainsKey('l'));
    }

    // Same family names and "./#" form as the pack URI (BodyFont / Type.Family), but resolved from the source folder: a pack://application
    // URI would need the process-wide Application, which breaks thread affinity of unrelated tests. The pack form is proven in OwmFontWeightCompareShotTests.
    private static string FontsDir()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "OpenTurzx.App"))) root = root.Parent;
        return Path.Combine(root!.FullName, "src", "OpenTurzx.App", "Assets", "Fonts") + Path.DirectorySeparatorChar;
    }

    [Fact]
    public void Light_family_resolves_to_Light_file_weight_300_and_is_thinner_than_Regular()
    {
        using var ui = new UiSession();
        var (reg, lig, uri, weight) = ui.Invoke(() =>
        {
            var ff = new FontFamily(new Uri(FontsDir()), "./#Roboto Condensed Light");
            Assert.True(new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var gt));
            return (Stroke(new FontFamily(new Uri(FontsDir()), "./#Roboto Condensed"), FontWeights.Normal), Stroke(ff, FontWeights.Normal),
                gt!.FontUri.ToString(), gt.Weight.ToOpenTypeWeight());
        });
        Assert.Contains("robotocondensed-light", uri, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(300, weight);
        Assert.True(reg > 0 && lig > 0);
        Assert.True(lig < reg * 0.8, $"Light stroke {lig:F2}px must be clearly thinner than Regular {reg:F2}px");
    }

    private static double Stroke(FontFamily ff, FontWeight w)
    {
        var tb = new TextBlock { Text = "lll", FontSize = 200, FontFamily = ff, FontWeight = w, Foreground = Brushes.Black, Background = Brushes.White };
        tb.Measure(new Size(2000, 400));
        tb.Arrange(new Rect(tb.DesiredSize));
        tb.UpdateLayout();
        int bw = (int)Math.Ceiling(tb.DesiredSize.Width), bh = (int)Math.Ceiling(tb.DesiredSize.Height);
        var rtb = new RenderTargetBitmap(bw, bh, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(tb);
        var px = new byte[bw * bh * 4];
        rtb.CopyPixels(px, bw * 4, 0);
        double sum = 0;
        int rows = 0;
        for (int y = bh * 40 / 100; y < bh * 60 / 100; y += 3)
        {
            double cov = 0;
            for (int x = 0; x < bw; x++) cov += (255 - px[(((y * bw) + x) * 4) + 1]) / 255.0;
            sum += cov / 3.0;
            rows++;
        }
        return sum / rows;
    }
}
