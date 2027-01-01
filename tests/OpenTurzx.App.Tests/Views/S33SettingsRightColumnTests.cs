// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// S33 (docs/specs/S33-settings-right-column.md, USER 2026-11-19). Positions asserted from runtime layout, 1140x800 window.
[Collection("Views")]
public class S33SettingsRightColumnTests
{
    private const double WinW = 1140;
    private const double WinH = 800;

    [Fact]
    public void S33_1_FansButtonLeft_EqualsComboColumnLeft()
    {
        WithPage(p =>
        {
            var btn = LogicalById(p.Window, "Set.Fans.Open")!;
            var combo = LogicalById(p.Window, "Set.Sensors.Netcard")!;
            AssertNear(BoxOf(combo, p.Window).Left, BoxOf(btn, p.Window).Left, 0.5, "Fans button left vs combo column left");
        });
    }

    [Fact]
    public void S33_2_SaveButton_InLeftColumn_CentredUnderList_BelowRam_NoScrollbar()
    {
        WithPage(p =>
        {
            var save = BoxOf(LogicalById(p.Window, "Set.Save")!, p.Window);
            var netcard = BoxOf(LogicalById(p.Window, "Set.Sensors.Netcard")!, p.Window);
            var ram = BoxOf(LogicalById(p.Window, "Set.Model.Ram")!, p.Window);
            var lbl = Logical(p.Window).OfType<TextBlock>().First(t => Equals(t.Tag, "LblCol"));
            var listL = BoxOf(lbl, p.Window).Left;
            var gal = BoxOf(LogicalById(p.Window, "Set.General.Gallery")!, p.Window);
            AssertNear((listL + netcard.Right) / 2, (gal.Left + save.Right) / 2, 1.5, "Galerie+Save pair centre vs label/combo list centre");
            AssertNear(gal.Left - listL, save.Left - gal.Right, 1.0, "equal gaps left/middle");
            AssertNear(save.Left - gal.Right, netcard.Right - save.Right, 1.0, "equal gaps middle/right");
            Assert.True(save.Top >= ram.Bottom, $"Save top {save.Top} must be below RAM bottom {ram.Bottom}");
            Assert.True(save.Right < netcard.Right + 0.5, "Save inside left column");
            AssertNear(BoxOf(LogicalById(p.Window, "Set.DownloadLog")!, p.Window).Bottom, save.Bottom, 0.5, "Save bottom vs Log bottom");
            AssertNear(748, save.Bottom, 0.5, "Save bottom (runtime probe)");
            var msg = BoxOf(LogicalById(p.Window, "Set.Save.Message")!, p.Window);
            Assert.True(msg.Bottom <= save.Top + 0.5 && msg.Top >= ram.Bottom - 0.5, "Save message between RAM and Save");
            Assert.True(save.Bottom <= WinH, $"Save bottom {save.Bottom} > {WinH}");
            var sv = Logical(p.Window).OfType<ScrollViewer>().First(s => s.Name == "PageScroll");
            Assert.NotEqual(System.Windows.Controls.ScrollBarVisibility.Auto, sv.VerticalScrollBarVisibility);
        });
    }

    // user decision 2026-12-26: layout K2 (T1048) replaces S33 item 15 (heading = Galerie top, Galerie 72 px beside radios).
    [Fact]
    public void S33_3_RightColumn_Order_K2()
    {
        WithPage(p =>
        {
            Rect R(string id) => BoxOf(LogicalById(p.Window, id)!, p.Window);
            var cityB = R("Set.Weather.CityCurrent");
            var lang = R("Set.General.Language"); var lw = R("Set.General.LangWeather"); var upd = R("Set.Update.Enabled");
            Assert.True(lang.Top >= cityB.Bottom, $"language combo {lang.Top} not under Aktuální město {cityB.Bottom}");
            Assert.True(R("Set.General.Autostart").Top >= lang.Bottom - 0.5, "checkbox rows follow the language row");
            var updBox = BoxOf(Visuals(LogicalById(p.Window, "Set.Update.Enabled")!).OfType<Border>().First(x => x.Width == 13), p.Window);
            Assert.True(lw.Left >= upd.Right - 0.5, $"Počasí {lw} beside Aktualizace {upd}");
            AssertNear(lw.Top + lw.Height / 2, updBox.Top + updBox.Height / 2, 1, "Aktualizace check box centred on Počasí");
            var light = R("Set.General.Theme.Light"); var dark = R("Set.General.Theme.Dark"); var sys = R("Set.General.Theme.System");
            Assert.True(light.Top < dark.Top && dark.Top < sys.Top);
            Assert.True(light.Top >= R("Set.General.AutostartDelay").Bottom - 0.5, "radios below delay row");
            var gal = R("Set.General.Gallery"); var save = R("Set.Save");
            Assert.True(gal.Right < save.Left, "Galerie left of Uložit");
            Assert.Equal("Import motivů", ((TextBlock)((Button)LogicalById(p.Window, "Set.General.Gallery")!).Content).Text);
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void K2_RightColumn_VisibleGaps_WithFpsRow(ThemeMode mode)
    {
        WithPage(p =>
        {
            Rect R(string id) => BoxOf(LogicalById(p.Window, id)!, p.Window);
            (double, double) B(string id) { var r = R(id); return (r.Top, r.Bottom); }
            (double, double) Box(string id)
            {
                var box = Visuals(LogicalById(p.Window, id)!).OfType<Border>().First(x => x.Width == 13);
                var r = BoxOf(box, p.Window);
                return (r.Top, r.Bottom);
            }
            (double, double) Cap(string id)
            {
                var t = (TextBlock)LogicalById(p.Window, id)!;
                var (top, bottom) = CapOf(t, p.Window);
                return (Math.Round(top), Math.Round(bottom));
            }
            var rows = new (string Name, (double Top, double Bottom) E)[]
            {
                ("input", B("Set.Weather.CityInput")), ("search", B("Set.Weather.CitySearch")), ("city", B("Set.Weather.CityList")),
                ("current", Cap("Set.Weather.CityCurrent.Label")), ("language", B("Set.General.Language")), ("row1", Box("Set.General.Autostart")),
                ("row2", Box("Set.General.Compat")), ("row3", Box("Set.Sensors.HideDisks")), ("weather", B("Set.General.LangWeather")),
                ("delay", B("Set.General.AutostartDelay")), ("heading", Cap("Set.Theme.Heading")), ("light", Box("Set.General.Theme.Light")),
                ("dark", Box("Set.General.Theme.Dark")), ("system", Box("Set.General.Theme.System")), ("bottom", B("Set.DownloadLog")),
            };
            var gaps = rows.Skip(1).Select((r, i) => $"{r.Name} {r.E.Top - rows[i].E.Bottom:0.##}").ToList();
            // K2 plus the Display FPS row (v0.1.x): it sits between the delay row and the theme heading, the rows above moved closer together.
            double[] wanted = { 15, 16, 23, 17, 24, 23, 23, 21, 19, 73, 26, 26, 26, 26 };
            Assert.Equal(wanted.Length, gaps.Count);
            Assert.True(rows.Skip(1).Select((r, i) => Math.Abs(r.E.Top - rows[i].E.Bottom - wanted[i])).All(d => d <= 1.1), string.Join(", ", gaps) + " | " + string.Join(", ", rows.Select(r => $"{r.Name} {r.E.Top:0.#}-{r.E.Bottom:0.#}")));
            Assert.True(Math.Abs(R("Set.General.MsgOnBoot").Top - R("Set.General.Autostart").Top) < 0.5, "row 1 aligned");
            var head = (TextBlock)LogicalById(p.Window, "Set.Theme.Heading")!;
            var hr = BoxOf(head, p.Window);
            var lines = Logical(p.Window).OfType<System.Windows.Shapes.Rectangle>().Where(x => x.Name is "HeadLineLeft" or "HeadLineRight").OrderBy(x => Canvas.GetLeft(x)).Select(x => BoxOf(x, p.Window)).ToList();
            Assert.Equal(2, lines.Count);
            AssertNear(929, hr.Left + hr.Width / 2, 1, "heading centre");
            AssertNear(743, lines[0].Left, 0.5, "left line start");
            AssertNear(1115, lines[1].Right, 0.5, "right line end");
            AssertNear(12, hr.Left - lines[0].Right, 1, "left line to text");
            AssertNear(12, lines[1].Left - hr.Right, 1, "text to right line");
            Assert.True(lines.All(l => l.Height == 1));
        }, mode: mode);
    }

    [Fact]
    public void K2_GalleryAndSave_SameSize_EqualGaps()
    {
        WithPage(p =>
        {
            var gal = (Button)LogicalById(p.Window, "Set.General.Gallery")!;
            var save = (Button)LogicalById(p.Window, "Set.Save")!;
            var g = BoxOf(gal, p.Window); var s = BoxOf(save, p.Window);
            Assert.Equal(new Size(173, 101), g.Size);
            Assert.Equal(new Size(173, 101), s.Size);
            Assert.Equal((304d, 647d, 504d, 647d), (g.Left, g.Top, s.Left, s.Top));
            Assert.Equal((20d, 24d), (gal.FontSize, save.FontSize)); // the gallery caption wraps to two lines in the longer languages
        });
    }

    [Fact]
    public void K2_LanguageCombo_AutoPlusThirteenLanguages_PendingUntilSave()
    {
        var store = new FakeAppSettingsStore();
        store.Write("language", "de");
        WithPage(p =>
        {
            var combo = (ComboBox)LogicalById(p.Window, "Set.General.Language")!;
            var tags = combo.Items.Cast<ComboBoxItem>().Select(i => (string)i.Tag).ToArray();
            Assert.Equal(new[] { "auto", "cs", "de", "en", "fr", "hu", "it", "ja", "ko", "pl", "sk", "ua", "zh-Hans", "zh-Hant" }, tags);
            Assert.Equal("de", ((ComboBoxItem)combo.SelectedItem).Tag);
            Assert.Equal("Jazyk rozhraní", System.Windows.Automation.AutomationProperties.GetName(combo));
            foreach (var item in combo.Items.Cast<ComboBoxItem>())
            {
                combo.SelectedItem = item;
                Assert.Equal((string)item.Tag, p.Settings.GetValue("Set.General.Language"));
            }
            combo.SelectedIndex = 1;
            Assert.Equal("de", store.Read("language"));
            p.Settings.SaveCommand.Execute(null);
            Assert.Equal("cs", store.Read("language"));
        }, store: store);
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("hu")]
    [InlineData("en")]
    public void K2_WeatherButtonBadge_Centred_AndNoOverlap(string lang)
    {
        WithPage(p =>
        {
            var btn = (Button)LogicalById(p.Window, "Set.General.LangWeather")!;
            var group = (StackPanel)btn.Content;
            var text = (TextBlock)group.Children[0]; var pill = (Border)group.Children[1];
            var b = BoxOf(btn, p.Window); var g = BoxOf(group, p.Window); var badge = BoxOf(pill, p.Window);
            var (top, bottom) = CapOf(text, p.Window);
            AssertNear((top + bottom) / 2, badge.Top + badge.Height / 2, 1, "badge centre vs cap centre");
            AssertNear(b.Left + b.Width / 2, g.Left + g.Width / 2, 1, "text + badge centred");
            Assert.True(g.Left >= b.Left && g.Right <= b.Right, $"group {g} outside button {b}");
            Assert.Equal(text.Text, System.Windows.Automation.AutomationProperties.GetName(btn));

            Rect R(string id) => BoxOf(LogicalById(p.Window, id)!, p.Window);
            foreach (var (label, ctl) in new[] { ("Set.Weather.CityInput.Label", "Set.Weather.CityInput"), ("Set.Weather.CitySelect.Label", "Set.Weather.CityList"),
                ("Set.Weather.CityCurrent.Label", "Set.Weather.CityCurrent"), ("Set.General.Language.Label", "Set.General.Language"), ("Set.General.AutostartDelay.Label", "Set.General.AutostartDelay") })
            {
                Assert.True(R(label).Right <= R(ctl).Left + 0.5, $"{lang}: {label} {R(label)} over {ctl} {R(ctl)}");
            }
            var error = (Label)LogicalById(p.Window, "Set.General.AutostartDelay.Error")!;
            error.Content = "Xg"; error.Visibility = Visibility.Visible;
            p.Window.UpdateLayout();
            var head = (TextBlock)LogicalById(p.Window, "Set.Theme.Heading")!;
            Assert.True(BoxOf(error, p.Window).Bottom <= CapOf(head, p.Window).Top, "error label over heading");
        }, lang: lang);
    }

    private static (double Top, double Bottom) CapOf(TextBlock t, Window w)
    {
        var face = new System.Windows.Media.Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch);
        var baseline = BoxOf(t, w).Top + t.BaselineOffset;
        return (baseline - face.CapsHeight * t.FontSize, baseline);
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject d)
    {
        yield return d;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var c in Visuals(System.Windows.Media.VisualTreeHelper.GetChild(d, i))) yield return c;
    }

    // ---------- helpers (same pattern as S26FanSettingsTests) ----------

    private sealed class NoFans : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => Array.Empty<string>();
    }

    private sealed record Page(UiSession Ui, Window Window, SettingsViewModel Settings);

    private static void WithPage(Action<Page> body, string lang = "cs", ThemeMode mode = ThemeMode.Light, FakeAppSettingsStore? store = null)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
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
