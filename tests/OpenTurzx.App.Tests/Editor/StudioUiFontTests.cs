// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T64/T205: editor scope body font = Studio.UiFont chain (bundled Roboto Condensed Light first, then Segoe/CJK fallbacks; defined in StudioStyles.xaml);
// the rest of the app uses the same bundled Roboto (BodyFont). Runtime lookup on the app's real styles.
[Collection("Views")]
public class StudioUiFontTests
{
    private const string UiFont = "pack://application:,,,/OpenTURZX;component/Assets/Fonts/#RobotoCondensed SemiLight, Segoe UI Variable Text, Segoe UI, pack://application:,,,/OpenTURZX;component/Assets/Fonts/#Noto Sans CJK SC, Microsoft YaHei UI, Microsoft JhengHei UI, Yu Gothic UI, Malgun Gothic, Segoe UI Symbol";
    private const string SystemIcons = "Segoe Fluent Icons, Segoe MDL2 Assets";

    private static EditorWindow OpenEditor(UiSession ui)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { editor.OpenTheme("Alpha"); return true; });
        var w = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        // App keys (App.xaml bundled fonts) are not loaded in tests; inject them the way UiSession.ShowOffscreen does.
        ui.Invoke(() =>
        {
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
            foreach (var key in new[] { "IconFont", "BodyFont", "BodyFontRegular", "TitleFont", "DashFont" })
                if (!w.Resources.Contains(key))
                    w.Resources[key] = new FontFamily(OpenTurzx.App.Tests.Fonts.BundledFontTests.AppXamlUri, OpenTurzx.App.Tests.Fonts.BundledFontTests.FontResource(key));
            return true;
        });
        return w;
    }

    private static EditorDocument NewDocument() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero); }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject o)
    {
        foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().Concat(
            o is Visual or System.Windows.Media.Media3D.Visual3D ? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Select(i => VisualTreeHelper.GetChild(o, i)) : Enumerable.Empty<DependencyObject>()))
        { yield return c; foreach (var x in Descendants(c)) yield return x; }
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "OpenTurzx.App"))) d = d.Parent;
        return d!.FullName;
    }

    private static bool IsPua(string s) => s.Any(ch => ch >= '' && ch <= '');

    // Distinct font families of non-icon text elements (TextBlocks with plain text, buttons, boxes) that are not the UiFont chain.
    private static List<string> NonUiFontText(DependencyObject root) =>
        Descendants(root)
            .Where(d => d is TextBlock { Text.Length: > 0 } t && !IsPua(t.Text) || d is Button or CheckBox or TextBox or ComboBox)
            // T988 (user decision 2026-12-25): the shared dialog frame's close button (icon font) and header title (BodyFontRegular) are frame chrome, not dialog body text.
            .Where(d => System.Windows.Automation.AutomationProperties.GetAutomationId(d) != "Win.Close")
            .Where(d => d is not TextBlock { FontSize: 21 } h || h.Text != Window.GetWindow(h)?.Title)
            .Select(d => d is TextBlock t ? t.FontFamily.Source : ((Control)d).FontFamily.Source)
            .Where(s => s != UiFont && s != SystemIcons).Distinct().ToList();

    [Fact]
    public void StudioUiFontKey_ResolvesToRobotoFirstChain_InEditorWindow()
    {
        using var ui = new UiSession();
        var w = OpenEditor(ui);
        ui.Invoke(() =>
        {
            var ff = Assert.IsType<FontFamily>(w.TryFindResource("Studio.UiFont"));
            Assert.Equal(UiFont, ff.Source);
            return true;
        });
    }

    [Fact]
    public void EditorWindow_FontFamily_IsUiFontChain_AndBodyFontKeyIsRoboto()
    {
        using var ui = new UiSession();
        var w = OpenEditor(ui);
        ui.Invoke(() =>
        {
            Assert.Equal(UiFont, w.FontFamily.Source);
            Assert.Equal(13, w.FontSize);
            Assert.Contains("RobotoCondensed SemiLight", ((FontFamily)w.FindResource("BodyFont")).Source);
            return true;
        });
    }

    [Fact]
    public void EditorWindow_ImplicitStyles_ResolveUiFont_ForTextBlockToolTipCheckBoxMenuItemLabelContextMenu()
    {
        using var ui = new UiSession();
        var w = OpenEditor(ui);
        var got = ui.Invoke(() =>
        {
            var host = Descendants(w).OfType<Panel>().First();
            var items = new FrameworkElement[] { new TextBlock { Text = "x" }, new CheckBox { Content = "x" }, new Label { Content = "x" }, new MenuItem { Header = "x" } };
            foreach (var e in items) host.Children.Add(e);
            var tip = new ToolTip { Content = "x", PlacementTarget = items[0] };
            items[0].ToolTip = tip;
            var menu = new ContextMenu { PlacementTarget = items[0] };
            items[0].ContextMenu = menu;
            w.UpdateLayout();
            // Open like the app does so the popups get parented to the editor window and resolve its implicit styles.
            tip.IsOpen = true;
            menu.IsOpen = true;
            var r = items.Select(e => e.GetType().Name + "=" + (e is TextBlock t ? t.FontFamily.Source : ((Control)e).FontFamily.Source)).ToList();
            r.Add("ToolTip=" + tip.FontFamily.Source);
            r.Add("ContextMenu=" + menu.FontFamily.Source);
            tip.IsOpen = false;
            menu.IsOpen = false;
            foreach (var e in items) host.Children.Remove(e);
            return r;
        });
        Assert.Equal(6, got.Count);
        Assert.All(got, s => Assert.EndsWith("=" + UiFont, s));
    }

    [Fact]
    public void EditorWindow_BodyText_UsesUiFont_RobotoFirstChain()
    {
        using var ui = new UiSession();
        var w = OpenEditor(ui);
        var bad = ui.Invoke(() => { w.UpdateLayout(); return NonUiFontText(w); });
        Assert.True(bad.Count == 0, "non-UiFont text families in editor: " + string.Join(" | ", bad));
    }

    [Fact]
    public void EditorWindow_IconGlyphs_KeepSystemIconFont()
    {
        using var ui = new UiSession();
        var w = OpenEditor(ui);
        var icons = ui.Invoke(() => { w.UpdateLayout(); return Descendants(w).OfType<TextBlock>().Where(t => t.Text.Length == 1 && IsPua(t.Text)).Select(t => t.FontFamily.Source).Distinct().ToList(); });
        Assert.NotEmpty(icons);
        Assert.Equal(new[] { SystemIcons }, icons);
    }

    [Fact]
    public void TextPromptDialog_UsesUiFont() => AssertDialog(() => new TextPromptDialog("t", "prompt", "v"));

    [Fact]
    public void SaveChoiceDialog_UsesUiFont() => AssertDialog(() => new SaveChoiceDialog("t", "prompt"));

    [Fact]
    public void BgColorDialog_UsesUiFont() => AssertDialog(() => new BgColorDialog());

    [Fact]
    public void NewThemeDialog_UsesUiFont() => AssertDialog(() => new NewThemeDialog());

    private static void AssertDialog(Func<Window> make)
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(make);
        var (root, size, bad) = ui.Invoke(() => { w.UpdateLayout(); return (w.FontFamily.Source, w.FontSize, NonUiFontText(w)); });
        Assert.Equal(UiFont, root);
        Assert.Equal(13, size);
        Assert.True(bad.Count == 0, w.GetType().Name + " non-UiFont text families: " + string.Join(" | ", bad));
    }

    [Fact]
    public void NonEditorWindow_DoesNotSeeStudioUiFont_AndKeepsRobotoBodyFont()
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new Window { Content = new TextBlock { Text = "plain" } });
        ui.Invoke(() =>
        {
            Assert.Null(w.TryFindResource("Studio.UiFont"));
            Assert.Contains("RobotoCondensed SemiLight", ((FontFamily)w.FindResource("BodyFont")).Source);
            return true;
        });
    }

    [Fact]
    public void StudioStyles_DefinesUiFontOnce_AndNoLongerUsesBodyFont()
    {
        var path = Path.Combine(RepoRoot(), "src", "OpenTurzx.App", "Themes", "StudioStyles.xaml");
        var lines = File.ReadAllLines(path);
        var def = Assert.Single(lines.Where(l => l.Contains("x:Key=\"Studio.UiFont\"")).ToList());
        Assert.Contains(">" + UiFont + "</FontFamily>", def);
        var body = lines.Select((l, i) => (l, n: i + 1)).Where(t => t.l.Contains("BodyFont")).Select(t => "StudioStyles.xaml:" + t.n).ToList();
        Assert.True(body.Count == 0, "BodyFont still referenced: " + string.Join(", ", body));
        Assert.DoesNotContain(lines, l => l.Contains("IconFont come from App.xaml"));
    }
}
