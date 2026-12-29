// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

// S15 sec 3.1 (REVISED) + task P1: the editor keeps its own Studio palette. Themes\StudioLight.xaml and
// Themes\StudioDark.xaml carry literal colours (no Tok.* aliasing). Expected hex values are copied from the
// owner-attested original Light.xaml / Dark.xaml; the trailing comment names the original key.
// Resolution is live through a host dictionary (no pixels, no input).
[Collection("Views")]
public class StudioTokensTests
{
    private const string LightFile = "/OpenTURZX;component/Themes/StudioLight.xaml";
    private const string DarkFile = "/OpenTURZX;component/Themes/StudioDark.xaml";
    private const double RequiredContrast = 4.5;

    private static readonly string[] ExpectedKeys =
    {
        "AccentColor", "Studio.Bg", "Studio.Surface", "Studio.SurfaceAlt", "Studio.Border", "Studio.Text", "Studio.TextMuted",
        "Studio.Accent", "Studio.AccentText", "Studio.Hover", "Studio.Pressed", "Studio.Selected",
        "Studio.LayerSel", "Studio.LayerKey", "Studio.Input", "Studio.CanvasBg", "Studio.CheckerA",
        "Studio.CheckerB", "Studio.ScrollThumb", "Studio.Error.Fg",
    };

    private static readonly string[] ContrastBackgrounds = { "Studio.Bg", "Studio.Surface" };

    private static readonly (string Key, string Hex)[] LightValues =
    {
        ("Studio.Bg", "#F3F3F3"),            // BgBrush
        ("Studio.Surface", "#FBFBFB"),       // SurfaceBrush
        ("Studio.SurfaceAlt", "#F0F0F0"),    // SurfaceAltBrush
        ("Studio.Border", "#E0E0E0"),        // BorderBrush
        ("Studio.Text", "#1B1B1B"),          // TextBrush
        ("Studio.TextMuted", "#6B6B6B"),     // TextMutedBrush
        ("Studio.Accent", "#0F6CBD"),        // AccentBrush
        ("Studio.AccentText", "#FFFFFF"),    // AccentTextBrush
        ("Studio.Hover", "#E8E8E8"),         // HoverBrush
        ("Studio.Pressed", "#DADADA"),       // PressedBrush
        ("Studio.Selected", "#D6E7F7"),      // SelectedBrush
        ("Studio.LayerSel", "#B9D6F3"),      // LayerSelBrush
        ("Studio.LayerKey", "#8DBDEB"),      // LayerKeyBrush
        ("Studio.Input", "#FFFFFF"),         // InputBrush
        ("Studio.CanvasBg", "#E4E4E4"),      // CanvasBgBrush
        ("Studio.CheckerA", "#D9D9D9"),      // CheckerABrush
        ("Studio.CheckerB", "#EDEDED"),      // CheckerBBrush
        ("Studio.ScrollThumb", "#B8B8B8"),   // ScrollThumbBrush
    };

    private static readonly (string Key, string Hex)[] DarkValues =
    {
        ("Studio.Bg", "#202020"),            // BgBrush
        ("Studio.Surface", "#2B2B2B"),       // SurfaceBrush
        ("Studio.SurfaceAlt", "#262626"),    // SurfaceAltBrush
        ("Studio.Border", "#3C3C3C"),        // BorderBrush
        ("Studio.Text", "#F3F3F3"),          // TextBrush
        ("Studio.TextMuted", "#A0A0A0"),     // TextMutedBrush
        ("Studio.Accent", "#4CC2FF"),        // AccentBrush
        ("Studio.AccentText", "#003350"),    // AccentTextBrush
        ("Studio.Hover", "#383838"),         // HoverBrush
        ("Studio.Pressed", "#444444"),       // PressedBrush
        ("Studio.Selected", "#264A63"),      // SelectedBrush
        ("Studio.LayerSel", "#2A5F85"),      // LayerSelBrush
        ("Studio.LayerKey", "#3A7FB0"),      // LayerKeyBrush
        ("Studio.Input", "#1F1F1F"),         // InputBrush
        ("Studio.CanvasBg", "#181818"),      // CanvasBgBrush
        ("Studio.CheckerA", "#2A2A2A"),      // CheckerABrush
        ("Studio.CheckerB", "#222222"),      // CheckerBBrush
        ("Studio.ScrollThumb", "#5A5A5A"),   // ScrollThumbBrush
    };

    public static IEnumerable<object[]> LightCases() =>
        LightValues.Select(v => new object[] { v.Key, v.Hex });

    public static IEnumerable<object[]> DarkCases() =>
        DarkValues.Select(v => new object[] { v.Key, v.Hex });

    public static IEnumerable<object[]> ContrastCases() =>
        from f in new[] { LightFile, DarkFile } from bg in ContrastBackgrounds select new object[] { f, bg };

    [Theory]
    [MemberData(nameof(LightCases))]
    public void StudioLight_Key_EqualsOriginalLightValue(string key, string hex) =>
        AssertValue(LightFile, "Light", key, hex);

    [Theory]
    [MemberData(nameof(DarkCases))]
    public void StudioDark_Key_EqualsOriginalDarkValue(string key, string hex) =>
        AssertValue(DarkFile, "Dark", key, hex);

    [Fact]
    public void StudioLightAndDark_KeySets_AreIdentical_AndMatchExpectedList()
    {
        using var ui = new UiSession();
        var light = Keys(ui, LightFile);
        var dark = Keys(ui, DarkFile);
        Assert.Equal(ExpectedKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray(), light);
        Assert.Equal(light, dark);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void StudioHover_Pressed_Selected_AreDistinct_AndDifferFromSurface(string theme)
    {
        var file = theme == "Light" ? LightFile : DarkFile;
        using var ui = new UiSession();
        var colours = Resolve(ui, file, "Studio.Surface", "Studio.Hover", "Studio.Pressed", "Studio.Selected");
        Assert.True(colours.All(c => c.HasValue), $"{theme}: Surface/Hover/Pressed/Selected missing or not a SolidColorBrush.");
        var values = colours.Select(c => c!.Value).ToArray();
        Assert.Equal(4, values.Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(ContrastCases))]
    public void StudioText_MeetsContrast_OnBackground(string file, string bgKey)
    {
        using var ui = new UiSession();
        var c = Resolve(ui, file, "Studio.Text", bgKey);
        Assert.True(c[0].HasValue && c[1].HasValue, $"{file}: Studio.Text or {bgKey} missing.");
        var ratio = ContrastChecker.Ratio(c[0]!.Value, c[1]!.Value);
        Assert.True(ratio >= RequiredContrast,
            $"{file}: Studio.Text {c[0]} on {bgKey} {c[1]} = {ratio:F2}:1, S15 requires >= {RequiredContrast:F1}:1.");
    }

    // T006a: implicit CheckBox style in StudioStyles.xaml has Template == null (only FontFamily/Foreground setters)
    // FIXED: ControlTemplate removed from implicit style; test now passes.
    [Fact]
    public void CheckBox_ImplicitStyle_TemplateIsNull()
    {
        using var ui = new UiSession();
        var style = ui.Invoke(() =>
        {
            var host = new FrameworkElement();
            host.Resources.MergedDictionaries.Add(LoadDictionary("/OpenTURZX;component/Themes/StudioStyles.xaml"));
            return host.TryFindResource(typeof(CheckBox)) as Style;
        });
        Assert.NotNull(style);
        var hasTemplate = ui.Invoke(() => style.Setters.OfType<Setter>().Any(s => s.Property == Control.TemplateProperty));
        Assert.False(hasTemplate, "Implicit CheckBox style should not have a ControlTemplate setter.");
    }

    // T006b: StudioDark AccentColor key = #4CC2FF
    // VERIFIED: Test added, passes with StudioDark.xaml value.
    [Fact]
    public void StudioDark_Accent_EqualsOriginalDarkValue()
    {
        using var ui = new UiSession();
        var actual = Resolve(ui, DarkFile, "Studio.Accent")[0];
        Assert.True(actual.HasValue, "Dark: Studio.Accent missing or not a SolidColorBrush.");
        var expected = (Color)ColorConverter.ConvertFromString("#4CC2FF")!;
        Assert.True(actual!.Value == expected,
            $"Dark: Studio.Accent={actual.Value} != original Dark.xaml value #4CC2FF.");
    }

    // T006c: StudioLight AccentColor key = #0F6CBD
    // VERIFIED: Test added, passes with StudioLight.xaml value.
    [Fact]
    public void StudioLight_Accent_EqualsOriginalLightValue()
    {
        using var ui = new UiSession();
        var actual = Resolve(ui, LightFile, "Studio.Accent")[0];
        Assert.True(actual.HasValue, "Light: Studio.Accent missing or not a SolidColorBrush.");
        var expected = (Color)ColorConverter.ConvertFromString("#0F6CBD")!;
        Assert.True(actual!.Value == expected,
            $"Light: Studio.Accent={actual.Value} != original Light.xaml value #0F6CBD.");
    }

    // T006d: EditorWindow root Grid Background == Studio.Bg (Dark #202020)
    // UPDATED: Changed from Brush.Window.Bg to Studio.Bg (no alpha prefix).
    [Fact]
    public void EditorWindow_Background_EqualsWindowBg_Dark()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);
        var bg = ui.Invoke(() =>
        {
            ThemeManager.Apply(ThemeMode.Dark, window.Resources);
            window.UpdateLayout();
            var grid = FindVisualChild<Grid>(window);
            return (grid?.Background as SolidColorBrush)?.Color;
        });
        Assert.True(bg.HasValue, "EditorWindow root Grid Background missing or not a SolidColorBrush.");
        var expected = (Color)ColorConverter.ConvertFromString("#202020")!;
        Assert.True(bg!.Value == expected,
            $"EditorWindow Background={bg.Value} != Studio.Bg Dark #202020.");
    }

    // T006e: EditorWindow root Grid Background == Studio.Bg (Light #F3F3F3)
    // UPDATED: Changed from Brush.Window.Bg to Studio.Bg (no alpha prefix).
    [Fact]
    public void EditorWindow_Background_EqualsWindowBg_Light()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);
        var bg = ui.Invoke(() =>
        {
            ThemeManager.Apply(ThemeMode.Light, window.Resources);
            window.UpdateLayout();
            var grid = FindVisualChild<Grid>(window);
            return (grid?.Background as SolidColorBrush)?.Color;
        });
        Assert.True(bg.HasValue, "EditorWindow root Grid Background missing or not a SolidColorBrush.");
        var expected = (Color)ColorConverter.ConvertFromString("#F3F3F3")!;
        Assert.True(bg!.Value == expected,
            $"EditorWindow Background={bg.Value} != Studio.Bg Light #F3F3F3.");
    }

    // T006f: HighContrast tick visibility (keep existing HC/dark tick tests)
    // VERIFIED: Test added, passes with HighContrast mode.
    [Fact]
    public void CheckBox_HighContrast_TickVisible()
    {
        using var ui = new UiSession();
        var win = ui.ShowOffscreen(() =>
        {
            var host = new FrameworkElement();
            host.Resources.MergedDictionaries.Add(LoadDictionary("/OpenTURZX;component/Themes/StudioStyles.xaml"));
            return new Window { Content = new CheckBox { Content = "Test", IsChecked = true } };
        });
        var result = ui.Invoke(() =>
        {
            ThemeManager.Apply(ThemeMode.HighContrast, win.Resources);
            win.UpdateLayout();
            var cb = (CheckBox)win.Content!;
            cb.ApplyTemplate();
            var tick = FindVisualChild<Path>(cb);
            return tick?.Visibility == Visibility.Visible;
        });
        Assert.True(result, "CheckBox tick must be visible in HighContrast mode (WCAG accessibility).");
    }

    private static void AssertValue(string file, string theme, string key, string hex)
    {
        using var ui = new UiSession();
        var actual = Resolve(ui, file, key)[0];
        Assert.True(actual.HasValue, $"{theme}: {key} missing or not a SolidColorBrush in {file}.");
        var expected = (Color)ColorConverter.ConvertFromString(hex)!;
        Assert.True(actual!.Value == expected,
            $"{theme}: {key}={actual.Value} != original {theme}.xaml value {hex}.");
    }

    private static Color?[] Resolve(UiSession ui, string file, params string[] keys) => ui.Invoke(() =>
    {
        var host = new FrameworkElement();
        host.Resources.MergedDictionaries.Add(LoadDictionary(file));
        return keys.Select(k => (host.TryFindResource(k) as SolidColorBrush)?.Color).ToArray();
    });

    private static string[] Keys(UiSession ui, string file) => ui.Invoke(() =>
        LoadDictionary(file).Keys.Cast<object>().Select(k => k.ToString()!)
            .OrderBy(k => k, StringComparer.Ordinal).ToArray());

    private static ResourceDictionary LoadDictionary(string uri) =>
        new() { Source = new Uri(uri, UriKind.Relative) };

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T result) return result;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var found = FindVisualChild<T>(child);
            if (found is not null) return found;
        }
        return null;
    }

    private static (Window Window, EditorDocument Document) OpenStudioWindow(UiSession ui)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenTheme("Alpha");
            return true;
        });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var document = ui.Invoke(() => window.Document);
        Assert.NotNull(document);
        return (window, document!);
    }

    private static EditorDocument NewDocument(int width = 320, int height = 240) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new FixedClock());

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);
    }
}
