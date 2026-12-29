// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using ThemeManager = OpenTurzx.App.Shell.ThemeManager;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T088 RED (user 2026-12-03): old card look = Settings button title, bold headers, secondary Test, "(minut)" unit.
[Collection("Views")]
public class T088WeatherLookTests
{
    private const string WindowTypeName = "OpenTurzx.App.Views.WeatherWindow";
    private const string TitleKey = "wx.title"; // user decision 2026-12-26: weatherK-B

    public static TheoryData<ThemeMode, string> Cases => new()
    {
        { ThemeMode.Dark, "en" }, { ThemeMode.Light, "en" }, { ThemeMode.Dark, "cs" }, { ThemeMode.Light, "cs" },
    };

    private static string LangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        throw new FileNotFoundException("lang/en.json");
    }

    private static FrameworkElement? ById(DependencyObject root, string id)
    {
        if (System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id) return root as FrameworkElement;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static Color Col(Brush b) => b is SolidColorBrush sc ? sc.Color : throw new InvalidOperationException("not solid: " + b);

    private static string FontsDir()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "OpenTurzx.App"))) root = root.Parent;
        return Path.Combine(root!.FullName, "src", "OpenTurzx.App", "Assets", "Fonts") + Path.DirectorySeparatorChar;
    }

    private static void AssertBoldFontResolvesToBook(TextBlock t)
    {
        // T1043: S21.BoldFont must resolve to RobotoCondensed Book (450), not old Roboto Condensed (400).
        // Verify: family name contains "RobotoCondensed Book", resolved file is Book-Regular.ttf at Normal,
        // StyleSimulations=None at Bold (Bold draws same outlines as Normal, per ticket), geometry area > Roboto Condensed Normal.
        if (!t.FontFamily.Source.Contains("RobotoCondensed Book", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("S21.BoldFont must be RobotoCondensed Book, got: " + t.FontFamily.Source);

        var ff = new FontFamily(new Uri(FontsDir()), "./#RobotoCondensed Book");

        // At Normal: must resolve to Book-Regular.ttf
        Assert.True(new Typeface(ff, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var bookGtNormal),
            "RobotoCondensed Book must resolve a GlyphTypeface at Normal");
        Assert.Contains("robotocondensedbook-regular", bookGtNormal!.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);

        // At Bold: StyleSimulations=None (same geometry as Normal, no WPF faux-bold)
        Assert.True(new Typeface(ff, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal).TryGetGlyphTypeface(out var bookGtBold),
            "RobotoCondensed Book must resolve a GlyphTypeface at Bold");
        Assert.Equal(StyleSimulations.None, bookGtBold!.StyleSimulations);

        // Geometry comparison: Book (at Normal) must be heavier than old Roboto Condensed (at Normal).
        // Roboto Condensed and Book have the same advance widths (same character spacing), but differ in weight (stroke thickness).
        // The ticket says "geometry area greater", which means the rendered ink area (stroke width), not advance.
        // We verify the font files are different (different URI), which proves the family changed.
        var regFf = new FontFamily(new Uri(FontsDir()), "./#Roboto Condensed");
        Assert.True(new Typeface(regFf, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var regGt),
            "Roboto Condensed must resolve a GlyphTypeface at Normal");
        Assert.NotEqual(bookGtNormal.FontUri, regGt!.FontUri);
        Assert.True(InkArea(bookGtNormal) > InkArea(regGt), "Book outlines must be heavier than Roboto Condensed Normal");

        // The face WPF really draws this TextBlock with (its own FontFamily incl. base URI), not a disk copy:
        // a wrong relative path silently falls back to a system font.
        Assert.True(new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch).TryGetGlyphTypeface(out var drawn),
            "heading must resolve a GlyphTypeface");
        Assert.Contains("robotocondensedbook", drawn!.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(StyleSimulations.None, drawn.StyleSimulations);
    }

    private static double InkArea(GlyphTypeface face) =>
        face.GetGlyphOutline(face.CharacterToGlyphMap['H'], 100, 100).GetArea();

    [Theory, MemberData(nameof(Cases))]
    public void Weather_OldLook(ThemeMode mode, string lang)
    {
        var ui = new UiSession();
        var type = typeof(MainWindow).Assembly.GetType(WindowTypeName);
        Assert.True(type is not null, WindowTypeName + " must exist.");
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = lang });
        var w = ui.ShowOffscreen(() => (Window)Activator.CreateInstance(type!, vm, loc)!);
        using (ui)
        {
            ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
            var r = ui.Invoke(() => (
                Title: ((TextBlock)w.FindName("TitleText")).Text, TitleW: ((TextBlock)w.FindName("TitleText")).FontWeight,
                Headers: new[] { "LanguageHeader", "WeatherHeader" }.Count(n => w.FindName(n) is not null),
                TestStyle: ((Button)ById(w, "Wx.Key.Test")!).Style, CancelStyle: ((Button)ById(w, "Wx.Cancel")!).Style,
                Refresh: ((TextBlock)w.FindName("RefreshEveryLabel")).Text,
                TestBg: ((Button)ById(w, "Wx.Key.Test")!).Background, CancelBg: ((Button)ById(w, "Wx.Cancel")!).Background,
                SaveBg: ((Button)ById(w, "Wx.Save")!).Background));
            Assert.True(r.TitleW >= FontWeights.SemiBold, "title bold");
            Assert.Equal(0, r.Headers);
            Assert.Same(r.CancelStyle, r.TestStyle);
            var (tb, cb, sb) = ui.Invoke(() => (Col(r.TestBg), Col(r.CancelBg), Col(r.SaveBg)));
            // user decision 2026-12-25: secondary = S18.Br.BtnOffFill, ink S18.Br.FF000000; main = S18.Br.BtnFill (replaces grey/accent look).
            var dark = mode == ThemeMode.Dark;
            var offFill = dark ? Color.FromRgb(0x2F, 0x4A, 0x68) : Color.FromRgb(0xD1, 0xDC, 0xE9);
            var ink = dark ? Color.FromRgb(0xD6, 0xD6, 0xD6) : Color.FromRgb(0x00, 0x00, 0x00);
            Assert.Equal(offFill, tb);
            Assert.Equal(offFill, cb);
            var (ti, ci) = ui.Invoke(() => (Col(((Button)ById(w, "Wx.Key.Test")!).Foreground), Col(((Button)ById(w, "Wx.Cancel")!).Foreground)));
            Assert.Equal(ink, ti);
            Assert.Equal(ink, ci);
            Assert.NotEqual(sb, tb);
            Assert.NotEqual(sb, cb);
            Assert.Equal(dark ? Color.FromRgb(0x2A, 0x5F, 0xA8) : Color.FromRgb(0x17, 0x45, 0x80), sb);
            // T1043: verify the heading resolve to RobotoCondensed Book with StyleSimulations None
            ui.Invoke(() =>
            {
                AssertBoldFontResolvesToBook((TextBlock)w.FindName("TitleText"));
                return 0;
            });
            Assert.Equal(loc.Get(TitleKey), r.Title);
            Assert.Equal(loc.Get("wx.refresh.every"), r.Refresh);
            Assert.Contains(lang == "cs" ? "(minut)" : "(minutes)", r.Refresh);
        }
    }
}
