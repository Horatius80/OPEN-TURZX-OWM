// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Automation;
using System.Windows.Media;
using OpenTurzx.App.Views;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;
namespace OpenTurzx.App.Tests.Views;

// T1063: opened language list = native name + "(translated name)" italic; popup grows to the left, equal side spaces.
[Collection("Views")]
public sealed class SettingsLanguageListTests
{
    private static readonly string[] Langs = { "cs", "de", "en", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" };
    private const double WinW = 1140;
    private const double WinH = 800;
    private static bool Cjk(string l) => l is "ja" or "ko" || l.StartsWith("zh", StringComparison.Ordinal);

    [Fact]
    public void RowText_And_Italic_Rules()
    {
        Assert.Equal("Deutsch (němčina)", SettingsView.LanguageRowText("cs", "de", "Deutsch", "němčina"));
        Assert.Equal("Čeština", SettingsView.LanguageRowText("cs", "cs", "Čeština", "čeština"));
        Assert.Equal("English", SettingsView.LanguageRowText("de", "en", "English", "English"));
        Assert.Equal("Deutsch", SettingsView.LanguageRowText(null, "de", "Deutsch", "němčina"));
        foreach (var l in Langs) Assert.Equal(!Cjk(l), SettingsView.LanguageBracketItalic(l));
    }

    [Theory]
    [InlineData("cs")] [InlineData("de")] [InlineData("en")] [InlineData("fr")] [InlineData("hu")]
    [InlineData("ja")] [InlineData("ko")] [InlineData("sk")] [InlineData("zh-Hans")] [InlineData("zh-Hant")]
    public void OpenList_Rows_Width_Placement_AllFontSteps(string lang)
    {
        WithPage(p =>
        {
            var combo = Box(p, "Set.General.Language");
            var shell = (ShellModel)p.Window.DataContext;
            for (var step = 1; step <= 4; step++)
            {
                var effective = FontWeightManager.EffectiveStep(step, lang);
                FontWeightManager.Apply(effective, (DependencyObject)p.Window);
                Open(p, combo);
                var border = Part<Border>(combo, "DropDownBorder");
                var items = combo.Items.Cast<ComboBoxItem>().ToArray();
                Assert.Equal(14, items.Length);
                var rows = new List<(TextBlock Text, ComboBoxItem Item)>();
                foreach (var item in items)
                {
                    var tag = (string)item.Tag;
                    var text = Visuals(item).OfType<TextBlock>().Single();
                    var native = (string)item.Content;
                    var expected = tag == "auto" ? native : SettingsView.LanguageRowText(lang, tag, native, shell["lang.name." + tag]);
                    var shown = text.Inlines.Count == 0 ? text.Text : string.Concat(text.Inlines.OfType<Run>().Select(r => r.Text));
                    Assert.Equal(expected, shown);
                    Assert.Equal(expected, AutomationProperties.GetName(item));
                    Assert.Equal(17, text.FontSize);
                    if (expected != native)
                    {
                        Assert.Contains("(", expected);
                        var runs = text.Inlines.OfType<Run>().ToArray();
                        Assert.Equal(2, runs.Length);
                        Assert.Equal(FontStyles.Normal, runs[0].FontStyle);
                        Assert.Equal(Cjk(lang) ? FontStyles.Normal : FontStyles.Italic, runs[1].FontStyle);
                        if (!Cjk(lang))
                        {
                            var face = new Typeface(runs[1].FontFamily, runs[1].FontStyle, runs[1].FontWeight, runs[1].FontStretch);
                            Assert.True(face.TryGetGlyphTypeface(out var glyphs));
                            Assert.Equal(StyleSimulations.None, glyphs!.StyleSimulations);
                            Assert.EndsWith("italic.ttf", glyphs.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
                            Assert.Contains(new[] { "-LightItalic", "SemiLight-Italic", "-Italic", "Book-Italic" }[effective - 1], glyphs.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
                        }
                    }

                    rows.Add((text, item));
                }

                Assert.Equal(tagsWithoutBracket(lang), items.Where(i => AutomationProperties.GetName(i) == (string)i.Content).Select(i => (string)i.Tag));

                // widest row in bold: equal space on both sides, nothing cut; wider rows never exist
                foreach (var r in rows) r.Text.FontWeight = FontWeights.Bold;
                p.Window.UpdateLayout(); border.UpdateLayout();
                var widest = rows.OrderByDescending(r => r.Text.DesiredSize.Width).First().Text;
                var box = widest.TransformToAncestor(border).TransformBounds(new Rect(0, 0, widest.DesiredSize.Width, widest.ActualHeight));
                if (border.ActualWidth > combo.ActualWidth + 0.5)
                {
                    AssertNear(box.Left, border.ActualWidth - box.Right, 1, $"{lang}/{step} side spaces");
                }

                Assert.True(box.Right <= border.ActualWidth - 2 - 7, $"{lang}/{step}: text cut {box} in {border.ActualWidth}");
                foreach (var r in rows) r.Text.ClearValue(TextBlock.FontWeightProperty);

                Assert.True(border.ActualWidth >= combo.ActualWidth - 0.5, "narrower than combo");
                Assert.True(border.ActualHeight >= 14 * 23, $"height {border.ActualHeight}");
                var popup = (Popup)LogicalTreeHelper.GetParent(border);
                Assert.Equal(PlacementMode.Custom, popup.Placement); // independent of MenuDropAlignment
                var size = new Size(border.ActualWidth, border.ActualHeight);
                var at = popup.CustomPopupPlacementCallback(size, new Size(combo.ActualWidth, combo.ActualHeight), new Point())[0].Point;
                AssertNear(combo.ActualWidth, at.X + size.Width, 1, "popup right edge");
                AssertNear(combo.ActualHeight, at.Y, 1, "popup top");
                Assert.True(combo.TransformToAncestor(p.Window).Transform(new Point()).X + at.X >= 0, "left of window");

                Assert.IsType<string>(combo.SelectionBoxItem);
                combo.IsDropDownOpen = false;
            }
        }, lang: lang);

        static IEnumerable<string> tagsWithoutBracket(string l) => new[] { "auto", l };
    }

    [Fact]
    public void LiveSwitch_RebuildsBrackets_KeepsSelection_NoPending()
    {
        var store = new FakeAppSettingsStore();
        store.Write("language", "de");
        WithPage(p =>
        {
            var combo = Box(p, "Set.General.Language");
            var shell = (ShellModel)p.Window.DataContext;
            Assert.Equal("Deutsch (němčina)", AutomationProperties.GetName((ComboBoxItem)combo.Items[2]));
            foreach (var lang in new[] { "ja", "hu" })
            {
                shell.SetLanguage(Loc(lang));
                p.Window.UpdateLayout();
                var de = (ComboBoxItem)combo.Items[2];
                Assert.Equal($"Deutsch ({shell["lang.name.de"]})", AutomationProperties.GetName(de));
                Assert.Equal("de", ((ComboBoxItem)combo.SelectedItem).Tag);
                Assert.Equal("Deutsch", combo.SelectionBoxItem);
                Assert.Equal("de", p.Settings.GetValue("Set.General.Language"));
            }
        }, store: store);
    }

    [Fact]
    public void OtherCombos_Unchanged()
    {
        WithPage(p =>
        {
            foreach (var id in new[] { "Set.Sensors.Netcard", "Set.Net.Unit" })
            {
                var combo = Box(p, id);
                Open(p, combo);
                var border = Part<Border>(combo, "DropDownBorder");
                Assert.True(double.IsNaN(border.Width), id);
                Assert.Equal(PlacementMode.Bottom, ((Popup)LogicalTreeHelper.GetParent(border)).Placement);
                combo.IsDropDownOpen = false;
            }
        });
    }

    private static ComboBox Box(Page p, string id) => (ComboBox)LogicalById(p.Window, id)!;

    private static T Part<T>(ComboBox c, string name) where T : class => (T)c.Template.FindName(name, c);

    private static void Open(Page p, ComboBox combo)
    {
        combo.IsDropDownOpen = true;
        p.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        p.Window.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject d)
    {
        yield return d;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var c in Visuals(System.Windows.Media.VisualTreeHelper.GetChild(d, i))) yield return c;
    }

    // ---------- helpers (same pattern as S26FanSettingsTests) ----------

    private static OpenTurzx.Core.Localization.LocalizationService Loc(string lang)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
    }

    private sealed class NoFans : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => Array.Empty<string>();
    }

    private sealed record Page(UiSession Ui, Window Window, SettingsViewModel Settings);

    private static void WithPage(Action<Page> body, string lang = "cs", ThemeMode mode = ThemeMode.Light, FakeAppSettingsStore? store = null)
    {
        using var ui = new UiSession();
        var loc = Loc(lang);
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(store ?? new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, new NoFans());
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = WinW, Height = WinH };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return 0; });
        ui.Invoke(() => { body(new Page(ui, window, settings)); return 0; });
    }

    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Logical(c)) yield return x;
    }

    private static FrameworkElement? LogicalById(DependencyObject root, string id) =>
        Logical(root).OfType<FrameworkElement>().FirstOrDefault(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == id);

    private static Rect BoxOf(FrameworkElement e, Window w)
    {
        var p = e.TransformToAncestor(w).Transform(new Point(0, 0));
        return new Rect(p.X, p.Y, e.ActualWidth, e.ActualHeight);
    }

    private static void AssertNear(double expected, double actual, double tol, string what) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"{what}: expected {expected:0.##}, actual {actual:0.##}");
}
