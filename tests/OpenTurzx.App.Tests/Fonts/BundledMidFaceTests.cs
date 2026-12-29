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

// Bundled static RobotoCondensed SemiLight (usWeightClass 350) and RobotoCondensed Book (usWeightClass 450):
// these families must resolve from their respective TTF files, and Bold/SemiBold/ExtraBold must use StyleSimulations=None
// (same geometry as Normal) to avoid WPF simulated bold. Stroke width must increase: Light < SemiLight < Regular < Book.
[Collection("Views")]
public class BundledMidFaceTests
{
    [Fact]
    public void SemiLight_font_file_has_weight_350_and_correct_family()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "OpenTurzx.App"))) root = root.Parent;
        var gt = new GlyphTypeface(new Uri(Path.Combine(root!.FullName, "src", "OpenTurzx.App", "Assets", "Fonts", "RobotoCondensedSemiLight-Regular.ttf")));
        Assert.Equal(350, gt.Weight.ToOpenTypeWeight());
        Assert.Contains(gt.Win32FamilyNames.Values, n => n.StartsWith("RobotoCondensed SemiLight", StringComparison.Ordinal));
        Assert.True(gt.CharacterToGlyphMap.ContainsKey('l'));
    }

    [Fact]
    public void Book_font_file_has_weight_450_and_correct_family()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "OpenTurzx.App"))) root = root.Parent;
        var gt = new GlyphTypeface(new Uri(Path.Combine(root!.FullName, "src", "OpenTurzx.App", "Assets", "Fonts", "RobotoCondensedBook-Regular.ttf")));
        Assert.Equal(450, gt.Weight.ToOpenTypeWeight());
        Assert.Contains(gt.Win32FamilyNames.Values, n => n.StartsWith("RobotoCondensed Book", StringComparison.Ordinal));
        Assert.True(gt.CharacterToGlyphMap.ContainsKey('l'));
    }

    private static string FontsDir()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "OpenTurzx.App"))) root = root.Parent;
        return Path.Combine(root!.FullName, "src", "OpenTurzx.App", "Assets", "Fonts") + Path.DirectorySeparatorChar;
    }

    [Fact]
    public void SemiLight_resolves_to_SemiLight_file_and_Normal_draws_with_350_weight()
    {
        using var ui = new UiSession();
        var (uri, weight) = ui.Invoke(() =>
        {
            var ff = new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed SemiLight");
            Assert.True(new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var gt));
            return (gt!.FontUri.ToString(), gt.Weight.ToOpenTypeWeight());
        });
        Assert.Contains("RobotoCondensedSemiLight", uri, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(350, weight);
    }

    [Fact]
    public void Book_resolves_to_Book_file_and_Normal_draws_with_450_weight()
    {
        using var ui = new UiSession();
        var (uri, weight) = ui.Invoke(() =>
        {
            var ff = new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed Book");
            Assert.True(new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var gt));
            return (gt!.FontUri.ToString(), gt.Weight.ToOpenTypeWeight());
        });
        Assert.Contains("robotocondensedbook-regular", uri, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(450, weight);
    }

    [Fact]
    public void SemiLight_and_Book_bold_samesize_use_normal_geometry_with_style_simulations_none()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var semilight = new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed SemiLight");
            var book = new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed Book");

            // Both families with SemiBold, Bold, ExtraBold must draw same as Normal (StyleSimulations=None).
            foreach (var (family, name) in new[] { (semilight, "SemiLight"), (book, "Book") })
            {
                var normalGeom = Stroke(family, FontWeights.Normal);
                var semiboldGeom = Stroke(family, FontWeights.SemiBold);
                var boldGeom = Stroke(family, FontWeights.Bold);
                var extraboldGeom = Stroke(family, FontWeights.ExtraBold);

                Assert.True(normalGeom > 0 && semiboldGeom > 0 && boldGeom > 0 && extraboldGeom > 0, $"{name}: all strokes must be > 0");

                // Bold/SemiBold/ExtraBold must have same geometry area as Normal (within 0.5% tolerance).
                Assert.True(Math.Abs(semiboldGeom - normalGeom) < normalGeom * 0.005,
                    $"{name} SemiBold geometry {semiboldGeom:F2} must match Normal {normalGeom:F2}");
                Assert.True(Math.Abs(boldGeom - normalGeom) < normalGeom * 0.005,
                    $"{name} Bold geometry {boldGeom:F2} must match Normal {normalGeom:F2}");
                Assert.True(Math.Abs(extraboldGeom - normalGeom) < normalGeom * 0.005,
                    $"{name} ExtraBold geometry {extraboldGeom:F2} must match Normal {normalGeom:F2}");
            }
        });
    }

    [Fact]
    public void Stroke_width_increases_Light_SemiLight_Regular_Book()
    {
        using var ui = new UiSession();
        var (light, semilight, regular, book) = ui.Invoke(() =>
        {
            var lig = Stroke(new FontFamily(new Uri(FontsDir()), "./#Roboto Condensed Light"), FontWeights.Normal);
            var semi = Stroke(new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed SemiLight"), FontWeights.Normal);
            var reg = Stroke(new FontFamily(new Uri(FontsDir()), "./#Roboto Condensed"), FontWeights.Normal);
            var bk = Stroke(new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed Book"), FontWeights.Normal);
            return (lig, semi, reg, bk);
        });

        Assert.True(light > 0 && semilight > 0 && regular > 0 && book > 0);
        Assert.True(light < semilight, $"Light stroke {light:F2} must be < SemiLight {semilight:F2}");
        Assert.True(semilight < regular, $"SemiLight stroke {semilight:F2} must be < Regular {regular:F2}");
        Assert.True(regular < book, $"Regular stroke {regular:F2} must be < Book {book:F2}");
    }

    [Fact]
    public void Roboto_Condensed_and_Roboto_Condensed_Light_still_resolve_to_old_files()
    {
        using var ui = new UiSession();
        var (regularUri, lightUri) = ui.Invoke(() =>
        {
            var regFamily = new FontFamily(new Uri(FontsDir()), "./#Roboto Condensed");
            Assert.True(new Typeface(regFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var regGt));

            var lightFamily = new FontFamily(new Uri(FontsDir()), "./#Roboto Condensed Light");
            Assert.True(new Typeface(lightFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var lightGt));

            return (regGt!.FontUri.ToString(), lightGt!.FontUri.ToString());
        });

        Assert.Contains("robotocondensed-regular", regularUri, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("robotocondensed-light", lightUri, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("RobotoCondensed M500", "RobotoCondensedM500", 500)]
    [InlineData("RobotoCondensed SemiBold", "RobotoCondensedSemiBold", 600)]
    public void Slider_face_resolves_to_its_own_files_without_simulation(string family, string file, int fileWeight)
    {
        var regular = new GlyphTypeface(new Uri(FontsDir() + file + "-Regular.ttf"));
        Assert.Equal(fileWeight, regular.Weight.ToOpenTypeWeight());

        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var ff = new FontFamily(new Uri(FontsDir()), "./#" + family);
            var normalStroke = Stroke(ff, FontWeights.Normal);
            Assert.True(normalStroke > 0);
            foreach (var w in new[] { FontWeights.Normal, FontWeights.SemiBold, FontWeights.Bold })
            {
                Assert.True(new Typeface(ff, FontStyles.Normal, w, FontStretches.Normal).TryGetGlyphTypeface(out var gt));
                Assert.Contains("/" + file + "-", gt!.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
                Assert.Equal(StyleSimulations.None, gt.StyleSimulations);
                Assert.True(Math.Abs(Stroke(ff, w) - normalStroke) < normalStroke * 0.005, $"{family} {w} geometry must match Normal");
            }
        });
    }

    [Fact]
    public void Stroke_width_increases_Book_M500_SemiBold()
    {
        using var ui = new UiSession();
        var (book, m500, semibold) = ui.Invoke(() => (
            Stroke(new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed Book"), FontWeights.Normal),
            Stroke(new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed M500"), FontWeights.Normal),
            Stroke(new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed SemiBold"), FontWeights.Normal)));

        Assert.True(book > 0);
        Assert.True(book < m500, $"Book stroke {book:F2} must be < M500 {m500:F2}");
        Assert.True(m500 < semibold, $"M500 stroke {m500:F2} must be < SemiBold {semibold:F2}");
    }

    // WPF pins "./#Roboto Condensed" and "./#Roboto Condensed Light" to one upright face, so their italics
    // resolve through "./#Roboto" with a condensed stretch (3; 5 = normal). Light has no bold italic.
    [Theory]
    [InlineData("RobotoCondensed SemiLight", 5, 400, "RobotoCondensedSemiLight-Italic")]
    [InlineData("RobotoCondensed SemiLight", 5, 700, "RobotoCondensedSemiLight-BoldItalic")]
    [InlineData("RobotoCondensed Book", 5, 400, "RobotoCondensedBook-Italic")]
    [InlineData("RobotoCondensed Book", 5, 700, "RobotoCondensedBook-BoldItalic")]
    [InlineData("Roboto", 3, 400, "RobotoCondensed-Italic")]
    [InlineData("Roboto", 3, 700, "RobotoCondensed-BoldItalic")]
    [InlineData("Roboto", 3, 300, "RobotoCondensed-LightItalic")]
    public void Italic_and_bold_italic_resolve_to_their_own_files(string family, int stretch, int weight, string file)
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var ff = new FontFamily(new Uri(FontsDir()), "./#" + family);
            var typeface = new Typeface(ff, FontStyles.Italic, FontWeight.FromOpenTypeWeight(weight), FontStretch.FromOpenTypeStretch(stretch));
            Assert.True(typeface.TryGetGlyphTypeface(out var gt));
            Assert.EndsWith("/" + file + ".ttf", gt!.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(StyleSimulations.None, gt.StyleSimulations);
            foreach (var ch in "ěščřžýáíéúůďťňóĚŠČŘŽÝÁÍÉÚŮĎŤŇÓĺľôäĹĽÔÄÖÜöüßàâæçèêëîïœùûÿÀÂÆÇÈÊËÎÏŒÙÛŸőűŐŰ()[]")
                Assert.True(gt.CharacterToGlyphMap.ContainsKey(ch), $"{file} lacks '{ch}'");
        });
    }

    [Theory]
    [InlineData("Roboto Condensed Light", "RobotoCondensed-Light", "RobotoCondensed-Light")]
    [InlineData("RobotoCondensed SemiLight", "RobotoCondensedSemiLight-Regular", "RobotoCondensedSemiLight-Bold")]
    [InlineData("Roboto Condensed", "RobotoCondensed-Regular", "RobotoCondensed-Regular")]
    [InlineData("RobotoCondensed Book", "RobotoCondensedBook-Regular", "RobotoCondensedBook-Bold")]
    public void Upright_faces_resolve_to_the_same_files_as_before(string family, string normal, string bold)
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var ff = new FontFamily(new Uri(FontsDir()), "./#" + family);
            foreach (var (w, file) in new[] { (FontWeights.Normal, normal), (FontWeights.Bold, bold) })
            {
                Assert.True(new Typeface(ff, FontStyles.Normal, w, FontStretches.Normal).TryGetGlyphTypeface(out var gt));
                Assert.EndsWith("/" + file + ".ttf", gt!.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
                Assert.Equal(StyleSimulations.None, gt.StyleSimulations);
            }
        });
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