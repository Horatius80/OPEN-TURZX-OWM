// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Views;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// User rule: the whole app text is bundled Roboto Condensed Light (BodyFont; rail device names use BodyFontRegular); only icon glyphs, the rail title (Audiowide)
// and the Info page display fonts (Oxanium / Audiowide) are exempt. No OS fonts (Segoe UI, Selawik, Consolas).
[Collection("Views")]
public class FontRuleTests
{
    private const string SystemIcons = "Segoe Fluent Icons, Segoe MDL2 Assets";
    private static readonly string[] Allowed = { "RobotoCondensed SemiLight", "RobotoCondensed Book", "Roboto Condensed", "FluentSystemIcons", "Oxanium", "Audiowide" };

    private static List<string> Violations(UiSession ui, Window w) => ui.Invoke(() =>
    {
        w.UpdateLayout();
        var bad = new List<string>();
        foreach (var d in LayoutChecker.Descendants(w))
        {
            FontFamily? ff = d switch { TextBlock t => t.FontFamily, Control c => c.FontFamily, _ => null };
            if (ff is null) continue;
            // user decision 2026-11-17: rail rename/editor icons, Windows system font, referenced not shipped
            if (ff.Source == SystemIcons) continue;
            if (!Allowed.Any(a => ff.Source.Contains(a, StringComparison.OrdinalIgnoreCase)))
                bad.Add(d.GetType().Name + "#" + ((d as FrameworkElement)?.Name ?? "") + " = " + ff.Source);
        }
        return bad.Distinct().ToList();
    });

    [Fact]
    public void MainWindow_UsesOnlyBundledFonts()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) });
        var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = System.IO.Path.Combine(d!.FullName, "lang"), Setting = "en" });
        var w = ui.ShowOffscreen(() =>
        {
            var list = new DeviceListViewModel(devices, dialogs);
            list.Select(0);
            return new MainWindow(list, new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
                new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z")), loc);
        });
        Assert.Empty(Violations(ui, w));
        Assert.Contains("RobotoCondensed SemiLight", ui.Invoke(() => w.FontFamily.Source));
    }

    [Fact]
    public void RailDeviceNames_UseRegularFile_RestUsesLight()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) });
        var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = System.IO.Path.Combine(d!.FullName, "lang"), Setting = "en" });
        var w = ui.ShowOffscreen(() =>
        {
            var list = new DeviceListViewModel(devices, dialogs);
            list.Select(0);
            return new MainWindow(list, new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
                new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z")), loc);
        });
        var (name, font) = ui.Invoke(() =>
        {
            w.UpdateLayout();
            var tb = Descendants(w).OfType<TextBlock>().First(t => t.Text == "Panel A");
            Assert.True(new Typeface(tb.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var gt));
            return (gt!.FontUri.ToString(), w.FontFamily.Source);
        });
        Assert.Contains("robotocondensedbook-regular", name, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RobotoCondensed SemiLight", font);
    }

    // UD 2026-12-26 FONT FINAL: values/inputs/editor = SemiLight 350, labels/buttons = Book 450, Info unchanged (body text).
    private const string Light = "robotocondensedsemilight-regular";
    private const string Regular = "robotocondensedbook-regular";

    private static string FontFile(FontFamily family)
    {
        Assert.True(new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var gt));
        return System.IO.Path.GetFileName(gt!.FontUri.ToString()).ToLowerInvariant();
    }

    private static MainWindow ShowMain(UiSession ui)
    {
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = System.IO.Path.Combine(d!.FullName, "lang"), Setting = "en" });
        return (MainWindow)ui.ShowOffscreen(() => new MainWindow(new DeviceListViewModel(devices, dialogs),
            new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z")), loc) { Width = 1140, Height = 800 });
    }

    private static void Show(UiSession ui, Window w, ThemeMode mode, string? nav)
    {
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); return true; });
        if (nav is not null) UiNavigation.InvokeControl(ui, w, nav);
        ui.Invoke(() => { w.UpdateLayout(); w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); return true; });
    }

    private static T Page<T>(Window w) where T : FrameworkElement => Descendants(w).OfType<T>().First();

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void SettingsPage_LabelsAndButtonsRegular_ValuesAndInputsLight(ThemeMode mode)
    {
        using var ui = new UiSession();
        var w = ShowMain(ui);
        Show(ui, w, mode, "Nav.Settings");
        var (labels, buttons, inputs) = ui.Invoke(() =>
        {
            var all = Descendants(Page<SettingsView>(w)).OfType<FrameworkElement>().Distinct().ToList();
            var l = all.OfType<TextBlock>().Where(t => Equals(t.Tag, "LblCol")).Select(t => (t.Text, FontFile(t.FontFamily))).ToList();
            var b = all.OfType<Button>().Where(x => x.TemplatedParent is null && x.Content is string)
                .Select(x => ((string)x.Content, FontFile(x.FontFamily))).ToList();
            var i = all.Where(x => x is ComboBox or TextBox && x.TemplatedParent is null).Cast<Control>()
                .Select(c => (c.GetType().Name + " " + System.Windows.Automation.AutomationProperties.GetAutomationId(c), FontFile(c.FontFamily))).ToList();
            return (l, b, i);
        });
        Assert.NotEmpty(labels);
        Assert.NotEmpty(buttons);
        Assert.NotEmpty(inputs);
        Assert.All(labels, x => Assert.True(x.Item2.StartsWith(Regular), "label " + x.Item1 + " = " + x.Item2));
        Assert.All(buttons, x => Assert.True(x.Item2.StartsWith(Regular), "button " + x.Item1 + " = " + x.Item2));
        Assert.All(inputs, x => Assert.True(x.Item2.StartsWith(Light), "input " + x.Item1 + " = " + x.Item2));
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void InfoPage_RobotoTextStaysLight(ThemeMode mode)
    {
        using var ui = new UiSession();
        var w = ShowMain(ui);
        Show(ui, w, mode, null);
        var fonts = ui.Invoke(() => Descendants(Page<InfoView>(w)).OfType<TextBlock>().Distinct()
            .Where(t => t.FontFamily.Source.Contains("Roboto"))
            .Select(t => (t.Text, FontFile(t.FontFamily))).ToList());
        Assert.NotEmpty(fonts);
        Assert.All(fonts, x => Assert.True(x.Item2.StartsWith(Light), "info " + x.Item1 + " = " + x.Item2));
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void EditorWindow_TextAndInputsUseLight(ThemeMode mode)
    {
        using var ui = new UiSession();
        var doc = new OpenTurzx.Editor.EditorDocument(new OpenTurzx.Core.OpenTheme.OpenThemeDocument { Name = "Test", Canvas = new OpenTurzx.Core.OpenTheme.OpenCanvas { Width = 480, Height = 320 } }, new FixedClock());
        var w = ui.ShowOffscreen(() => new EditorWindow(doc, "font"));
        Show(ui, w, mode, null);
        var fonts = ui.Invoke(() => Descendants(w).Distinct()
            .Select(o => o switch { TextBlock t => (o, t.FontFamily), TextBox b => (o, b.FontFamily), ComboBox c => (o, c.FontFamily), _ => (o, (FontFamily?)null) })
            .Where(x => x.Item2 is not null && x.Item2.Source.Contains("Roboto"))
            .Select(x => (x.o.GetType().Name + "#" + ((FrameworkElement)x.o).Name, FontFile(x.Item2!))).ToList());
        Assert.NotEmpty(fonts);
        // Editor root font = Studio.UiFont chain; first family is SemiLight (T1042).
        Assert.Contains("RobotoCondensed SemiLight", ui.Invoke(() => w.FontFamily.Source));
        Assert.All(fonts, x => Assert.True(x.Item2.StartsWith("robotocondensedsemilight-regular"), "editor " + x.Item1 + " = " + x.Item2));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject o)
    {
        foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().Concat(
            o is Visual or System.Windows.Media.Media3D.Visual3D ? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Select(i => VisualTreeHelper.GetChild(o, i)) : Enumerable.Empty<DependencyObject>()))
        { yield return c; foreach (var x in Descendants(c)) yield return x; }
    }

    [Fact]
    public void TextPromptDialog_UsesStudioUiFontChain()
    {
        // T64: editor-scope dialogs use the Studio.UiFont chain on purpose; non-editor windows keep bundled fonts.
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new OpenTurzx.App.Editor.Dialogs.TextPromptDialog("t", "p", "v"));
        var (win, expected) = ui.Invoke(() => (w.FontFamily.Source,
            ((FontFamily)w.FindResource("Studio.UiFont")).Source));
        Assert.False(string.IsNullOrWhiteSpace(expected));
        Assert.Equal(expected, win);
        Assert.Contains("Segoe UI", win);
    }

    private sealed class FixedClock : OpenTurzx.Editor.IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero); }

    private sealed class SilentBalloonSink : IBalloonSink
    {
        public void Show(string kind, string text) { }
    }
}
