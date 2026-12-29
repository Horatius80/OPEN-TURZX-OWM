// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T65 RED: editor icons use the OS icon font (key Studio.IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets") with the old Theme Studio
// code points, not the bundled Fluent System Icons code points (which render empty boxes when App.xaml's IconFont is not in scope).
// T804: A-014b (T701, cc9cce4c) removed the element lock toggle from layer rows (old Studio has none), so the row test
// asserts the eye toggle only and that the lock control stays absent.
[Collection("Views")]
public class StudioIconGlyphTests
{
    private const string SystemIcons = "Segoe Fluent Icons, Segoe MDL2 Assets";

    // AutomationId -> old Segoe code point (T65 manifest table).
    private static readonly Dictionary<string, char> Toolbar = new()
    {
        ["Edt.Tb.File.New"] = '', ["Edt.Tb.File.Open"] = '', ["Edt.Tb.File.Save"] = '', ["Edt.Tb.File.SaveAs"] = '',
        ["Edt.Tb.File.Apply"] = '', ["Edt.Tb.File.Export"] = '\uEDE1', ["Edt.Tb.History.Undo"] = '', ["Edt.Tb.History.Redo"] = '',
        ["Edt.Tb.View.ZoomOut"] = '', ["Edt.Tb.View.ZoomIn"] = '', ["Edt.Tb.View.Fit"] = '',
        ["Edt.Tb.Data.SampleToggle"] = '', ["Edt.Tb.Data.Preview"] = '',
    };

    private static readonly Dictionary<string, char> Menus = new()
    {
        ["Edt.Tb.Add.Text"] = '', ["Edt.Tb.Add.Data"] = '', ["Edt.Tb.Add.StatusBar"] = '', ["Edt.Tb.Add.DynamicBar"] = '',
        ["Edt.Tb.Add.ArcBar"] = '', ["Edt.Tb.Add.Chart"] = '', ["Edt.Tb.Add.Clock"] = '', ["Edt.Tb.Add.Image"] = '',
        ["Edt.Tb.Add.Animation"] = '',
        ["Edt.Tb.Background.Transparent"] = '', ["Edt.Tb.Background.Image"] = '', ["Edt.Tb.Background.Video"] = '',
        ["Edt.Tb.Edit.Copy"] = '', ["Edt.Tb.Edit.Cut"] = '', ["Edt.Tb.Edit.Paste"] = '', ["Edt.Tb.Edit.Duplicate"] = '',
        ["Edt.Tb.Edit.Rename"] = '', ["Edt.Tb.Edit.Delete"] = '', ["Edt.Tb.Edit.BringToFront"] = '', ["Edt.Tb.Edit.Forward"] = '',
        ["Edt.Tb.Edit.Backward"] = '', ["Edt.Tb.Edit.SendToBack"] = '',
        ["Edt.Status.Theme.Dark"] = '', ["Edt.Status.Theme.Light"] = '',
    };

    private static readonly Dictionary<string, char> KindGlyphs = new()
    {
        ["image"] = '', ["video"] = '', ["ring"] = '', ["bar"] = '', ["chart"] = '',
        ["hand"] = '', ["datetime"] = '', ["weather"] = '', ["label"] = '',
    };

    private static bool IsPua(string? s) => !string.IsNullOrEmpty(s) && s.All(c => c >= '' && c <= '');

    private static IEnumerable<TextBlock> IconBlocks(DependencyObject root) =>
        LayoutChecker.Descendants(root).OfType<TextBlock>().Where(t => IsPua(t.Text));

    private static GlyphTypeface Resolve(FontFamily family)
    {
        Assert.True(new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var gt), "no glyph typeface for " + family.Source);
        return gt!;
    }

    private static void AssertIcon(TextBlock t, char expected, string what)
    {
        Assert.True(t.Text.Length == 1 && t.Text[0] == expected, $"{what}: glyph U+{(t.Text.Length > 0 ? ((int)t.Text[0]).ToString("X4") : "none")} want U+{(int)expected:X4}");
        Assert.Equal(SystemIcons, t.FontFamily.Source);
        Assert.True(Resolve(t.FontFamily).CharacterToGlyphMap.ContainsKey(expected), $"{what}: U+{(int)expected:X4} missing in {SystemIcons}");
    }

    private static (EditorWindow Window, EditorDocument Document) OpenWindow(UiSession ui)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { editor.OpenTheme("Alpha"); return true; });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        return (window, ui.Invoke(() => window.Document)!);
    }

    private static EditorDocument NewDocument() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero); }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(child, id) is { } hit) return hit;
        return null;
    }

    private static TextBlock FirstIcon(FrameworkElement host)
    {
        if (host is TextBlock self && IsPua(self.Text)) return self;
        host.ApplyTemplate();
        return IconBlocks(host).FirstOrDefault() ?? throw new Xunit.Sdk.XunitException("no icon TextBlock under " + AutomationProperties.GetAutomationId(host));
    }

    [Fact]
    public void StudioIconFontKey_ResolvesToSystemIconFonts_AndStudioStylesDoNotUseBundledIconFont()
    {
        using var ui = new UiSession();
        var (window, _) = OpenWindow(ui);
        ui.Invoke(() =>
        {
            var ff = Assert.IsType<FontFamily>(window.TryFindResource("Studio.IconFont"));
            Assert.Equal(SystemIcons, ff.Source);
            Assert.StartsWith("Segoe Fluent Icons", ff.Source);
            Assert.Contains("Segoe MDL2 Assets", ff.Source);
            Assert.True(Resolve(ff).CharacterToGlyphMap.Count > 1000);
            return true;
        });
        var styles = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "src", "OpenTurzx.App", "Themes", "StudioStyles.xaml"));
        // T1015: the only use of the bundled font is the opt-in MenuAttach.UseIconFont trigger of MenuBtn.
        Assert.Equal(2, styles.Split("DynamicResource IconFont").Length);
    }

    [Theory]
    [InlineData(true, "T1015 Bundled")]
    [InlineData(false, "T1015 Studio")]
    public void MenuBtn_GlyphFont_FollowsUseIconFont(bool useIconFont, string expected)
    {
        using var ui = new UiSession();
        var (window, _) = OpenWindow(ui);
        ui.Invoke(() =>
        {
            var button = new Button { Style = (Style)window.FindResource("MenuBtn") };
            button.Resources["IconFont"] = new FontFamily("T1015 Bundled");
            button.Resources["Studio.IconFont"] = new FontFamily("T1015 Studio");
            MenuAttach.SetGlyph(button, "\uE700");
            if (useIconFont) MenuAttach.SetUseIconFont(button, true);
            button.ApplyTemplate();
            button.Measure(new Size(300, 60));
            button.Arrange(new Rect(0, 0, 300, 60));
            button.UpdateLayout();
            var glyph = Assert.Single(IconBlocks(button));
            Assert.Equal(expected, glyph.FontFamily.Source);
            return true;
        });
    }

    [Fact]
    public void Toolbar_Glyphs_UseStudioIconFont_AndOldCodePoints()
    {
        using var ui = new UiSession();
        var (window, _) = OpenWindow(ui);
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            foreach (var (id, cp) in Toolbar)
                AssertIcon(FirstIcon(Find(window, id) ?? throw new Xunit.Sdk.XunitException("missing " + id)), cp, id);
            return true;
        });
    }

    [Fact]
    public void DropdownMenus_AndStatusMenus_UseStudioIconFont_AndOldCodePoints()
    {
        using var ui = new UiSession();
        var (window, _) = OpenWindow(ui);
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            foreach (var (id, cp) in Menus)
            {
                var btn = Find(window, id) ?? throw new Xunit.Sdk.XunitException("missing " + id);
                Assert.Equal(cp.ToString(), OpenTurzx.App.Editor.Infrastructure.MenuAttach.GetGlyph(btn));
                AssertIcon(FirstIcon(btn), cp, id);
            }
            // T1016: these two rail icons come from the bundled IconFont (MenuAttach.UseIconFont).
            const string bundled = "T1016 Bundled"; // App.xaml is not loaded here
            window.Resources["IconFont"] = new FontFamily(bundled);
            window.UpdateLayout();
            foreach (var (id, cp) in new[] { ("Edt.Tb.Background.Colour", '\uf2f6'), ("Edt.Tb.Background.Adjust", '\uf494') })
            {
                var icon = FirstIcon(Find(window, id) ?? throw new Xunit.Sdk.XunitException("missing " + id));
                Assert.Equal(cp.ToString(), icon.Text);
                Assert.Equal(bundled, icon.FontFamily.Source);
                Assert.NotEqual(SystemIcons, icon.FontFamily.Source);
            }
            return true;
        });
    }

    [Fact]
    public void EveryIconTextBlock_InWindowVisualTree_UsesStudioIconFont_AndOldCodePointSet()
    {
        using var ui = new UiSession();
        var (window, _) = OpenWindow(ui);
        var allowed = Toolbar.Values.Concat(Menus.Values).Concat(KindGlyphs.Values)
            .Concat(new[] { '', '', '', '', '', '', '', '', '', '', '', '', '', '',
                '', '', '', '' }).ToHashSet();
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            var icons = IconBlocks(window).ToList();
            Assert.True(icons.Count >= 15, "expected many icon blocks, got " + icons.Count);
            var bad = icons.Where(t => t.FontFamily.Source != SystemIcons || !allowed.Contains(t.Text[0])).Select(t => $"U+{(int)t.Text[0]:X4}@{t.FontFamily.Source}").Distinct().ToList();
            Assert.Empty(bad);
            return true;
        });
    }

    [Fact]
    public void StatusBar_Buttons_UseStudioIconFont_AndOldCodePoints()
    {
        using var ui = new UiSession();
        var (window, _) = OpenWindow(ui);
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            AssertIcon(FirstIcon(Find(window, "Edt.Status.Lang")!), '', "Edt.Status.Lang");
            AssertIcon(FirstIcon(Find(window, "Edt.Status.Settings")!), '', "Edt.Status.Settings");
            var theme = FirstIcon(Find(window, "Edt.Status.Theme")!);
            Assert.Contains(theme.Text[0], new[] { '', '', '' });
            Assert.Equal(SystemIcons, theme.FontFamily.Source);
            Assert.True(Resolve(theme.FontFamily).CharacterToGlyphMap.ContainsKey(theme.Text[0]));
            return true;
        });
    }

    [Fact]
    public void LayerRows_KindIcon_AndEyeToggle_UseStudioIconFont_AndOldCodePoints()
    {
        using var ui = new UiSession();
        var (window, document) = OpenWindow(ui);
        var kinds = new[] { "image", "video", "ring", "bar", "chart", "hand", "datetime", "weather" };
        ui.Invoke(() =>
        {
            foreach (var k in kinds) document.Execute(new AddElementCommand(ElementFactory.Create(document, k)!));
            // Layer list refreshes from UI events only; refresh the window like the T48 tests do.
            window.GetType().GetMethod("RefreshAll", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var rows = 0;
            for (var n = 0; Find(window, "Edt.Layers." + n) is ListBoxItem row; n++)
            {
                rows++;
                var shown = ((TextBlock)Find(window, "Edt.Layers." + n + ".Kind")!).Text;
                // T1085: the row shows the translated kind; map it back to exactly one kind id.
                var kind = Assert.Single(kinds, k => window.Loc!.Get("edt.kind." + k) == shown);
                Assert.True(KindGlyphs.TryGetValue(kind, out var cp), "unmapped kind " + kind);
                row.ApplyTemplate();
                AssertIcon(IconBlocks(row).First(), cp, "layer kind " + kind);
                AssertIcon(FirstIcon(Find(window, "Edt.Layers." + n + ".Visible")!), '', "eye on");
                // A-014b (T701): the product no longer exposes the lock toggle; keep asserting its absence, do not weaken.
                Assert.Null(Find(window, "Edt.Layers." + n + ".Lock"));
            }
            Assert.Equal(kinds.Length, rows);
            return true;
        });
        Toggle(ui, window, "Edt.Layers.0.Visible");
        ui.Invoke(() =>
        {
            AssertIcon(FirstIcon(Find(window, "Edt.Layers.0.Visible")!), '', "eye off");
            return true;
        });
        Toggle(ui, window, "Edt.Layers.0.Visible");
        ui.Invoke(() =>
        {
            AssertIcon(FirstIcon(Find(window, "Edt.Layers.0.Visible")!), '', "eye back on");
            return true;
        });
    }

    [Fact]
    public void FontPicker_Chevron_UsesStudioIconFont()
    {
        using var ui = new UiSession();
        var host = ui.ShowOffscreen(() => StudioTestHost.HostControl(new FontPickerControl { DataContext = new StudioTestHost.FakeFontEdit() }, "Edt.Pick.Font"));
        ui.Invoke(() =>
        {
            host.UpdateLayout();
            var icons = IconBlocks(host).ToList();
            Assert.NotEmpty(icons);
            Assert.All(icons, t => Assert.Equal(SystemIcons, t.FontFamily.Source));
            return true;
        });
    }

    private static void Toggle(UiSession ui, Window window, string id) => ui.Invoke(() =>
    {
        var el = Find(window, id) ?? throw new Xunit.Sdk.XunitException("missing " + id);
        ((IToggleProvider)new ToggleButtonAutomationPeer((ToggleButton)el).GetPattern(PatternInterface.Toggle)!).Toggle();
        window.UpdateLayout();
        return true;
    });

    private static string RepoRoot()
    {
        var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "tools", "build.ps1"))) d = d.Parent;
        return d!.FullName;
    }
}
