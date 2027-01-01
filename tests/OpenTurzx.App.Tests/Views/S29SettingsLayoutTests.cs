// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// S29 Settings layout (docs/specs/S29-net-units.md, "USER PICK 2026-11-19" + "CEO decisions (Settings layout)").
// Elements are looked up by AutomationId / text at runtime, so this file compiles before the layout exists;
// a missing control fails its Assert.NotNull. Runs headless: off-screen window, UiSession (STA), no input emulation.
[Collection("Views")]
public class S29SettingsLayoutTests
{
    private const string Lang = "cs";
    private const double RowPitch = 55;
    private const double Tol = 0.5;
    private const double WinW = 1140;
    private const double WinH = 800;
    private const double LeftColumnMaxX = 470;

    // S29 approved layout (SettingsView.xaml, HEAD 7736ae2): fan row replaces the 4 fixed fan combos; model rows follow.
    // Fans.Open (376) and the model rows are not on the 55 grid; their XAML tops are pinned as approved.
    // Model Auto stacks dropped by AutoInkDrop {2,2,1} px (CPU/GPU/RAM) in fb62f35 (S27 item 4, ink centre): 427/482/538 -> 429/484/539.
    private static readonly (string Id, double Top)[] LeftControlApprovedTops =
    {
        ("Set.Net.Unit", 102), ("Set.Sensors.CpuTemp", 157), ("Set.Sensors.CpuVolt", 212), ("Set.Sensors.CpuUsage", 267),
        ("Set.Sensors.Gpu", 322), ("Set.Fans.Open", 376), ("Set.Model.Cpu", 425), ("Set.Model.Cpu.Auto", 429),
        ("Set.Model.Gpu", 481), ("Set.Model.Gpu.Auto", 484), ("Set.Model.Ram", 536), ("Set.Model.Ram.Auto", 539),
    };

    // S29 approved layout: canvas tops of the left-column "LblCol" labels, re-pinned from the runtime probe
    // (work/probe-s29-labels.txt, test S29_Probe_LeftLabelTops_CentredOnPairedControl_WithinOnePixel).
    // Each label centre == its paired control centre (delta 0 px) in the live window.
    private static readonly double[] LeftLabelApprovedTops = { 49, 104, 159, 214, 269, 324, 380, 433.5, 489, 544 };

    [Fact]
    public void S29_NetUnitCombo_IsOneRowBelowNetcard_WithLabelItemsAndBitsSelection()
    {
        WithSettingsPage(p =>
        {
            var netcard = RequireEl(p.Window, "Set.Sensors.Netcard");
            var unit = ById(p.Window, "Set.Net.Unit") as ComboBox;
            Assert.NotNull(unit); // RED: no combo with AutomationId Set.Net.Unit yet
            var canvas = netcard.Parent as Canvas;
            Assert.NotNull(canvas);

            AssertNear(Top(netcard) + RowPitch, Top(unit!), Tol, "Set.Net.Unit Canvas.Top vs netcard+55");

            var label = canvas!.Children.OfType<TextBlock>()
                .FirstOrDefault(t => Equals(t.Tag, "LblCol") && Math.Abs(Top(t) - Top(unit!)) <= 10 && Left(t) < Left(unit!));
            Assert.NotNull(label);
            Assert.Equal(p.Loc.Get("settings.netUnit.label"), label!.Text);

            var texts = unit!.Items.Cast<object>().Select(ItemText).ToList();
            Assert.Equal(new[] { p.Loc.Get("settings.netUnit.bytes"), p.Loc.Get("settings.netUnit.bits1024"), p.Loc.Get("settings.netUnit.bytes1000"), p.Loc.Get("settings.netUnit.bits") }, texts);

            int bitsIndex = texts.IndexOf(p.Loc.Get("settings.netUnit.bits"));
            Assert.True(bitsIndex >= 0, "bits item not found in Set.Net.Unit");
            unit.SelectedIndex = bitsIndex;
            Assert.Equal(OpenTurzx.Core.Telemetry.NetUnitMode.Bits, p.Settings.NetUnitMode);
        });
    }

    [Theory]
    [InlineData(0, "bytes", OpenTurzx.Core.Telemetry.NetUnitMode.Bytes)]
    [InlineData(1, "bits1024", OpenTurzx.Core.Telemetry.NetUnitMode.Bits1024)]
    [InlineData(2, "bytes1000", OpenTurzx.Core.Telemetry.NetUnitMode.Bytes1000)]
    [InlineData(3, "bits", OpenTurzx.Core.Telemetry.NetUnitMode.Bits)]
    public void S29_NetUnitCombo_IndexAndStoredModeMatch(int index, string stored, OpenTurzx.Core.Telemetry.NetUnitMode mode)
    {
        WithSettingsPage(p => Assert.Equal(index, ((ComboBox)ById(p.Window, "Set.Net.Unit")!).SelectedIndex), stored);
        WithSettingsPage(p =>
        {
            var unit = (ComboBox)ById(p.Window, "Set.Net.Unit")!;
            unit.SelectedIndex = index == 0 ? 3 : 0;
            unit.SelectedIndex = index;
            Assert.Equal(mode, p.Settings.NetUnitMode);
        });
    }

    [Fact]
    public void S29_LeftColumn_RowsBelowNetcardMoveDownExactly55_AndBottomsStayInside()
    {
        WithSettingsPage(p =>
        {
            var netcard = RequireEl(p.Window, "Set.Sensors.Netcard");
            var canvas = netcard.Parent as Canvas;
            Assert.NotNull(canvas);

            foreach (var (id, top) in LeftControlApprovedTops)
            {
                var el = RequireEl(p.Window, id);
                AssertNear(top, Top(el), Tol, id + " Canvas.Top");
            }

            var labelTops = canvas!.Children.OfType<TextBlock>()
                .Where(t => Equals(t.Tag, "LblCol") && Left(t) < LeftColumnMaxX)
                .Select(Top).ToList();
            foreach (var old in LeftLabelApprovedTops)
            {
                Assert.True(labelTops.Any(t => Math.Abs(t - old) <= Tol),
                    $"left label expected at {old}");
            }

            int checkedLeft = 0;
            foreach (var el in LeftVisible(canvas))
            {
                checkedLeft++;
                double bottom = WinPos(el, p.Window).Y + el.ActualHeight;
                Assert.True(bottom <= WinH - 8, $"left control {el.GetType().Name} at canvas top {Top(el)} bottom {bottom} > 792");
            }
            Assert.True(checkedLeft > 0, "no left-column controls measured");
        });
    }

    // Runtime probe (Ares, S29 label pin): reads the LIVE label tops of the real window, checks each label centre
    // equals its paired control centre (+-1 px, same pairing rule as SettingsView.LayoutLeftRows), and writes the
    // probe to the file named by env OPENTURZX_PROBE_FILE (optional). Pinned list above is re-derived from this probe.
    [Fact]
    public void S29_Probe_LeftLabelTops_CentredOnPairedControl_WithinOnePixel()
    {
        var rows = new List<string> { "idx|text|labelTop|labelH|labelCentre|pairedId|pairedTag|pairedTop|pairedH|pairedCentre|delta" };
        var deltas = new List<double>();
        WithSettingsPage(p =>
        {
            var netcard = RequireEl(p.Window, "Set.Sensors.Netcard");
            var canvas = netcard.Parent as Canvas;
            Assert.NotNull(canvas);
            var kids = canvas!.Children.OfType<FrameworkElement>().ToList();
            var labels = kids.Select((k, i) => (Lbl: k, Idx: i))
                .Where(x => x.Lbl is TextBlock && Equals(x.Lbl.Tag, "LblCol") && Left(x.Lbl) < LeftColumnMaxX).ToList();
            Assert.NotEmpty(labels);

            foreach (var (lb, idx) in labels)
            {
                var ctl = kids.Skip(idx + 1).FirstOrDefault(k => Equals(k.Tag, "ComboCol") || Equals(k.Tag, "ModelBox") || Equals(k.Tag, "FansBtn"));
                Assert.NotNull(ctl);
                double lbTop = Top(lb);
                double lbH = lb.ActualHeight;
                double lbC = lbTop + lbH / 2;
                double ctTop = Top(ctl!);
                double ctH = double.IsNaN(ctl!.Height) ? ctl.ActualHeight : ctl.Height;
                double ctC = ctTop + ctH / 2;
                double delta = lbC - ctC;
                deltas.Add(delta);
                string id = System.Windows.Automation.AutomationProperties.GetAutomationId(ctl) ?? "";
                rows.Add(string.Join("|", idx, ((TextBlock)lb).Text.Replace("\n", " "), lbTop.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    lbH.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), lbC.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    id, ctl.Tag, ctTop.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    ctH.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), ctC.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    delta.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
            }
        });

        var probePath = Environment.GetEnvironmentVariable("OPENTURZX_PROBE_FILE");
        if (!string.IsNullOrWhiteSpace(probePath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(probePath)!);
            File.WriteAllLines(probePath, rows);
        }

        Assert.Equal(LeftLabelApprovedTops.Length, deltas.Count);
        foreach (var d in deltas)
        {
            Assert.True(Math.Abs(d) <= 1.0, $"left label centre is {d:0.###} px off its paired control centre (max 1 px) - UI bug, not a pin");
        }
    }

    [Fact]
    public void S29_RightColumn_CityInputThenSearchThenCityListThenCurrent_SearchDirectlyUnderInput()
    {
        WithSettingsPage(p =>
        {
            var input = RequireEl(p.Window, "Set.Weather.CityInput");
            var search = RequireEl(p.Window, "Set.Weather.CitySearch");
            var list = RequireEl(p.Window, "Set.Weather.CityList");
            var canvas = input.Parent as Canvas;
            Assert.NotNull(canvas);
            var current = canvas!.Children.OfType<TextBlock>().FirstOrDefault(t => t.Text == p.Loc.Get("set.weather.citycurrent.label"));
            Assert.NotNull(current);

            Assert.True(Top(input) < Top(search), $"Hledat top {Top(search)} is not below city textbox {Top(input)}");
            Assert.True(Top(search) < Top(list), $"Vybrat mesto combo top {Top(list)} is not below Hledat {Top(search)}");
            Assert.True(Top(list) < Top(current!), $"Aktualni mesto label top {Top(current!)} is not below combo {Top(list)}");

            double gap = Top(search) - (Top(input) + input.ActualHeight);
            AssertNear(15, gap, 1, "Hledat gap under city textbox (K2 with the Display FPS row)");
        });
    }

    // user decision 2026-12-26: layout K2 (T1048): the right column no longer shares rows with the left column.
    [Fact]
    public void S29_RightColumn_FirstCheckboxRowFollowsCurrentCity_AndRowsAlignToLeftRows()
    {
        WithSettingsPage(p =>
        {
            var auto = RequireEl(p.Window, "Set.General.Autostart");
            var canvas = auto.Parent as Canvas;
            Assert.NotNull(canvas);
            var current = canvas!.Children.OfType<TextBlock>().FirstOrDefault(t => t.Text == p.Loc.Get("set.weather.citycurrent.label"));
            Assert.NotNull(current);
            var language = RequireEl(p.Window, "Set.General.Language");

            AssertNear(82, Top(auto) - Top(current!), Tol, "first checkbox row vs Aktualni mesto row (K2: language row between)");
            Assert.True(Top(language) > Top(current!) && Top(language) + language.ActualHeight <= Top(auto), "language combo between Aktualni mesto and first checkbox row");
            var rows = new[]
            {
                ("Set.General.Autostart", "Set.General.MsgOnBoot"),
                ("Set.General.Compat", "Set.Display.ShortNames"),
                ("Set.Sensors.HideDisks", "Set.Display.Units"),
            };
            for (int i = 0; i < rows.Length; i++)
            {
                var (l, r) = rows[i];
                AssertNear(Top(auto) + i * 36, Top(RequireEl(p.Window, l)), Tol, $"{l} row pitch");
                AssertNear(Top(RequireEl(p.Window, l)), Top(RequireEl(p.Window, r)), Tol, $"{l} / {r} same row");
            }
        });
    }

    [Fact]
    public void S29_ThemeOptions_AreSquareTickRadioButtons_InOneGroup_ExactlyOneChecked()
    {
        WithSettingsPage(p =>
        {
            var radios = new List<RadioButton>();
            foreach (var id in new[] { "Set.General.Theme.Light", "Set.General.Theme.Dark", "Set.General.Theme.System" })
            {
                var rb = ById(p.Window, id) as RadioButton;
                Assert.NotNull(rb);
                radios.Add(rb!);
            }

            foreach (var rb in radios)
            {
                Assert.Equal("ThemeMode", rb.GroupName);
                Assert.Empty(Walk(rb).OfType<Ellipse>()); // RED: current template draws round Ellipse
                Assert.True(Walk(rb).OfType<Border>()
                    .Any(b => b.ActualWidth > 0 && b.ActualWidth <= 20 && Math.Abs(b.ActualWidth - b.ActualHeight) <= 0.5),
                    "no square Border box (S21.Check style) inside theme radio template");
            }
            Assert.Equal(1, radios.Count(rb => rb.IsChecked == true));
        });
    }

    [Fact]
    public void S29_PageTop_NetcardRowAlignsWithSysInfoFirstCard()
    {
        WithSettingsPage(p =>
        {
            UiNavigation.InvokeControl(p.Ui, p.Window, "Nav.SysInfo");
            p.Window.UpdateLayout();
            var card = RequireEl(p.Window, "SysInfo.Card.Cpu");
            double sysTop = WinPos(card, p.Window).Y;

            UiNavigation.InvokeControl(p.Ui, p.Window, "Nav.Settings");
            p.Window.UpdateLayout();
            var netcard = RequireEl(p.Window, "Set.Sensors.Netcard");
            double setTop = WinPos(netcard, p.Window).Y;

            AssertNear(sysTop, setTop, 2, "Set.Sensors.Netcard window top vs SysInfo first card window top");
        });
    }

    [Fact]
    public void S29_BottomButtons_FullyInside1140x800()
    {
        WithSettingsPage(p =>
        {
            foreach (var id in new[] { "Set.DownloadLog", "Set.ClearCache" })
            {
                var el = RequireEl(p.Window, id);
                var pos = WinPos(el, p.Window);
                Assert.True(pos.X >= 0 && pos.Y >= 0, $"{id} starts outside the window at {pos.X},{pos.Y}");
                Assert.True(pos.X + el.ActualWidth <= WinW, $"{id} right edge {pos.X + el.ActualWidth} > {WinW}");
                Assert.True(pos.Y + el.ActualHeight <= WinH, $"{id} bottom edge {pos.Y + el.ActualHeight} > {WinH}");
            }
        });
    }

    [Fact]
    public void T1118_NetUnitInfoIcon_Exists_Accessible_AndTogglesPopup_WithoutHover()
    {
        WithSettingsPage(p =>
        {
            var btn = ById(p.Window, "Set.Net.Unit.Info") as Button;
            Assert.NotNull(btn);
            Assert.True(btn!.Width >= 24 && btn.Height >= 24, $"Info button click area {btn.Width}x{btn.Height} < 24x24");
            Assert.True(btn.Focusable, "Info button must be Tab-focusable");
            Assert.Null(btn.ToolTip);
            Assert.Equal(p.Loc.Get("settings.netUnit.label"), System.Windows.Automation.AutomationProperties.GetName(btn));
            Assert.Equal(p.Loc.Get("settings.netUnit.tip"), System.Windows.Automation.AutomationProperties.GetHelpText(btn));

            var popup = ById(p.Window, "Set.Net.Unit.Popup") as System.Windows.Controls.Primitives.Popup;
            Assert.NotNull(popup);
            Assert.False(popup!.IsOpen);
            Assert.False(popup.StaysOpen);
            Assert.Equal(System.Windows.Controls.Primitives.PopupAnimation.None, popup.PopupAnimation);

            var invoke = (System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(btn)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!;
            invoke.Invoke();
            p.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(popup.IsOpen, "Invoke should open Set.Net.Unit.Popup");

            var tipText = Walk(popup.Child).OfType<TextBlock>().FirstOrDefault()?.Text;
            Assert.Equal(p.Loc.Get("settings.netUnit.tip"), tipText);
            Assert.Equal(5, tipText!.Split('\n').Length);

            // Second click on icon closes and does not reopen at once
            btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            p.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(popup.IsOpen, "Second click should close Set.Net.Unit.Popup");

            // Re-open, then Esc closes and returns focus to the icon
            invoke.Invoke();
            p.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(popup.IsOpen);
            var source = PresentationSource.FromVisual(btn) ?? PresentationSource.FromVisual(p.Window);
            if (source is not null)
            {
                var esc = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                btn.RaiseEvent(esc);
            }
            p.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(popup.IsOpen, "Esc should close Set.Net.Unit.Popup");
            Assert.True(btn.IsKeyboardFocusWithin || btn.IsFocused, "Focus should return to Set.Net.Unit.Info after Esc");

            // Live language switch updates Name, HelpText, and popup text
            var enLoc = NewLoc("en");
            ((ShellModel)p.Window.DataContext).SetLanguage(enLoc);
            p.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(enLoc.Get("settings.netUnit.label"), System.Windows.Automation.AutomationProperties.GetName(btn));
            Assert.Equal(enLoc.Get("settings.netUnit.tip"), System.Windows.Automation.AutomationProperties.GetHelpText(btn));
            Assert.Equal(enLoc.Get("settings.netUnit.tip"), Walk(popup.Child).OfType<TextBlock>().FirstOrDefault()?.Text);
        });
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void T1118_NetUnitInfoIcon_DoesNotOverlapLabelOrCombo_InAllLanguages(string lang)
    {
        WithSettingsPage(p =>
        {
            var btn = RequireEl(p.Window, "Set.Net.Unit.Info");
            var combo = RequireEl(p.Window, "Set.Net.Unit");
            var canvas = combo.Parent as Canvas;
            Assert.NotNull(canvas);
            var label = canvas!.Children.OfType<TextBlock>()
                .FirstOrDefault(t => Equals(t.Tag, "LblCol") && Math.Abs(Top(t) - Top(combo)) <= 10 && Left(t) < Left(combo));
            Assert.NotNull(label);

            double iconLeft = Left(btn);
            double iconRight = iconLeft + btn.ActualWidth;
            Assert.True(iconRight <= Left(combo) + 0.5, $"[{lang}] Info icon right {iconRight:0.##} overlaps combo left {Left(combo):0.##}");

            var probe = new TextBlock
            {
                Text = label!.Text,
                FontFamily = label.FontFamily,
                FontSize = label.FontSize,
                FontWeight = label.FontWeight,
            };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double textRight = Left(label) + probe.DesiredSize.Width;
            Assert.True(iconLeft >= textRight - 0.5, $"[{lang}] Info icon left {iconLeft:0.##} overlaps label text right {textRight:0.##}");
        }, lang: lang);
    }

    private sealed record Page(UiSession Ui, Window Window, SettingsViewModel Settings, OpenTurzx.Core.Localization.LocalizationService Loc);

    private static OpenTurzx.Core.Localization.LocalizationService NewLoc(string lang)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
    }

    private static void WithSettingsPage(Action<Page> body, string? netUnit = null, string lang = Lang)
    {
        using var ui = new UiSession();
        var loc = NewLoc(lang);
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var store = new FakeAppSettingsStore();
        if (netUnit is not null) store.Write("net.unitMode", netUnit);
        var settings = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = WinW, Height = WinH };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        var page = new Page(ui, window, settings, loc);
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            return 0;
        });
        ui.Invoke(() => { body(page); return 0; });
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var c in Walk(VisualTreeHelper.GetChild(root, i))) yield return c;
    }

    private static FrameworkElement? ById(Window w, string id) =>
        Walk(w).OfType<FrameworkElement>().FirstOrDefault(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == id);

    private static FrameworkElement RequireEl(Window w, string id)
    {
        var e = ById(w, id);
        Assert.NotNull(e);
        return e!;
    }

    private static List<FrameworkElement> LeftVisible(Canvas c) =>
        c.Children.OfType<FrameworkElement>().Where(e => e is not Rectangle && e.Visibility == Visibility.Visible && Left(e) < LeftColumnMaxX).ToList();

    private static List<FrameworkElement> RightVisible(Canvas c) =>
        c.Children.OfType<FrameworkElement>().Where(e => e is not Rectangle && e.Visibility == Visibility.Visible && Left(e) >= LeftColumnMaxX).ToList();

    private static double Top(UIElement e) { double v = Canvas.GetTop(e); return double.IsNaN(v) ? 0 : v; }

    private static double Left(UIElement e) { double v = Canvas.GetLeft(e); return double.IsNaN(v) ? 0 : v; }

    private static Point WinPos(FrameworkElement e, Window w) => e.TransformToAncestor(w).Transform(new Point(0, 0));

    private static string ItemText(object o) => o is ComboBoxItem c ? c.Content?.ToString() ?? "" : o?.ToString() ?? "";

    private static void AssertNear(double expected, double actual, double tol, string what) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"{what}: expected {expected:0.##}, actual {actual:0.##}");
}
