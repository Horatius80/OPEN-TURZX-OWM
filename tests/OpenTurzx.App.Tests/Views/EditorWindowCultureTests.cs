// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T366: the editor preview/geometry follow the app UI language (user-decisions.md:51), not the OS culture.
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

[Collection("Views")]
public class EditorWindowCultureTests
{
    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    private static string LangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        throw new FileNotFoundException("lang/en.json");
    }

    private static LocalizationService Loc(string tag) => new(new LocalizationOptions { ShippedDir = LangDir(), Setting = tag });

    // Shows an editor with one dddd DateTime element on the UI thread running under threadCulture; returns the canvas pixels.
    private static byte[] CanvasPixels(string threadCulture, string? locTag)
    {
        using var ui = new UiSession();
        return ui.Invoke(() =>
        {
            var prev = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(threadCulture);
            try
            {
                var doc = new EditorDocument(new OpenThemeDocument { Name = "T366", Canvas = new OpenCanvas { Width = 320, Height = 120 } }, new FixedClock());
                var dt = (OpenDateTimeElement)ElementFactory.Create(doc, "datetime")!;
                dt.Pattern = "dddd";
                dt.X = 10; dt.Y = 10;
                doc.Model.Elements = new List<OpenElement> { dt };
                var w = new EditorWindow(doc, "t366") { Loc = locTag is null ? null : Loc(locTag) };
                UiSession.PlaceOffscreen(w);
                w.Show();
                ((Slider)w.FindName("ScrubSlider")).Value = 600; // OnScrubChanged -> RefreshCanvas on this thread
                var bmp = (WriteableBitmap)((Image)w.FindName("CanvasImage")).Source;
                var px = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
                bmp.CopyPixels(px, bmp.PixelWidth * 4, 0);
                w.Close();
                return px;
            }
            finally { CultureInfo.CurrentCulture = prev; }
        });
    }

    [Fact]
    public void Preview_LocEn_OnCzechThread_RendersEnglishDayName()
    {
        var csThreadEnLoc = CanvasPixels("cs-CZ", "en");
        var enThreadEnLoc = CanvasPixels("en-US", "en");
        Assert.Contains(csThreadEnLoc, b => b != 0);
        Assert.Equal(enThreadEnLoc, csThreadEnLoc);
    }

    [Fact]
    public void Preview_LocNull_FollowsThreadCulture()
    {
        var cs = CanvasPixels("cs-CZ", null);
        var en = CanvasPixels("en-US", null);
        Assert.NotEqual(en, cs);
    }

    [Fact]
    public void UiCulture_FollowsLoc_NullWhenNoLoc()
    {
        using var ui = new UiSession();
        var (en, none, zh) = ui.Invoke(() =>
        {
            var doc = new EditorDocument(new OpenThemeDocument { Name = "T366", Canvas = new OpenCanvas { Width = 64, Height = 64 } }, new FixedClock());
            var w = new EditorWindow(doc, "t366b") { Loc = Loc("en") };
            var a = w.UiCulture();
            w.Loc = null;
            var b = w.UiCulture();
            w.Loc = Loc("zh-Hans");
            var c = w.UiCulture();
            return (a, b, c);
        });
        Assert.Equal("en", en!.TwoLetterISOLanguageName);
        Assert.Null(none);
        Assert.Equal("zh-CN", zh!.Name);
    }
}
