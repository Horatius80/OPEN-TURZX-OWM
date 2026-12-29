// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Media;
using OpenTurzx.App.Editor.Dialogs;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T205: Studio.UiFont (editor) = bundled Roboto Condensed Light first; CJK still renders via the fallback chain.
[Collection("Views")]
public class T205FontTests
{
    private const string Bundled = "pack://application:,,,/OpenTURZX;component/Assets/Fonts/#RobotoCondensed SemiLight";

    [Fact]
    public void StudioUiFont_FirstFamilyBundledRobotoCondensedLight_CjkStillRenders()
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new TextPromptDialog("t", "p", "v"));
        ui.Invoke(() =>
        {
            var ff = (FontFamily)w.FindResource("Studio.UiFont");
            Assert.StartsWith(Bundled + ",", ff.Source);
            Assert.Contains("Segoe UI", ff.Source);
            Assert.StartsWith(Bundled + ",", w.FontFamily.Source);
            var tf = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            Assert.True(tf.TryGetGlyphTypeface(out var gt));
            Assert.Contains("robotocondensedsemilight-regular", gt!.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
            var ft = new FormattedText("\u4E2D\u6587", System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                tf, 14, Brushes.Black, 1.0);
            Assert.True(ft.Width > 20, "CJK width " + ft.Width);
        });
    }

    // T651: the glyphs actually drawn through Studio.UiFont must come from the bundled Noto CJK, not an OS font.
    [Theory]
    [InlineData("\u4E2D\u6587", "zh-CN")]
    [InlineData("\u65E5\u672C\u8A9E", "ja-JP")]
    [InlineData("\uD55C\uAE00", "ko-KR")]
    public void StudioUiFont_CjkGlyphs_ResolveFromBundledNotoCjk(string text, string culture)
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new TextPromptDialog("t", "p", "v"));
        ui.Invoke(() =>
        {
            var tf = new Typeface((FontFamily)w.FindResource("Studio.UiFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText(text, System.Globalization.CultureInfo.GetCultureInfo(culture), FlowDirection.LeftToRight,
                tf, 14, Brushes.Black, 1.0);
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
                dc.DrawText(ft, new Point(0, 0));
            var fonts = GlyphFonts(drawing).ToList();
            Assert.NotEmpty(fonts);
            Assert.All(fonts, uri =>
            {
                Assert.StartsWith("pack:", uri, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("notosans", uri, StringComparison.OrdinalIgnoreCase);
            });
        });
    }

    // T794: BodyFont and BodyFontRegular must resolve CJK glyphs from the bundled Noto Sans CJK SC.
    [Theory]
    [InlineData("\u4E2D\u6587", "zh-CN", "BodyFont")]
    [InlineData("\u65E5\u672C\u8A9E", "ja-JP", "BodyFont")]
    [InlineData("\uD55C\uAE00", "ko-KR", "BodyFont")]
    [InlineData("\u4E2D\u6587", "zh-CN", "BodyFontRegular")]
    [InlineData("\u65E5\u672C\u8A9E", "ja-JP", "BodyFontRegular")]
    [InlineData("\uD55C\uAE00", "ko-KR", "BodyFontRegular")]
    public void BodyFont_CjkGlyphs_ResolveFromBundledNotoCjk(string text, string culture, string resourceKey)
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new TextPromptDialog("t", "p", "v"));
        ui.Invoke(() =>
        {
            var ff = (FontFamily)w.FindResource(resourceKey);
            var tf = new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText(text, System.Globalization.CultureInfo.GetCultureInfo(culture), FlowDirection.LeftToRight,
                tf, 14, Brushes.Black, 1.0);
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
                dc.DrawText(ft, new Point(0, 0));
            var fonts = GlyphFonts(drawing).ToList();
            Assert.NotEmpty(fonts);
            Assert.All(fonts, uri =>
            {
                Assert.StartsWith("pack:", uri, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("noto", uri, StringComparison.OrdinalIgnoreCase);
            });
        });
    }

    private static IEnumerable<string> GlyphFonts(Drawing drawing) => drawing switch
    {
        GlyphRunDrawing g => new[] { g.GlyphRun.GlyphTypeface.FontUri.ToString() },
        DrawingGroup group => group.Children.SelectMany(GlyphFonts),
        _ => Array.Empty<string>(),
    };
}
