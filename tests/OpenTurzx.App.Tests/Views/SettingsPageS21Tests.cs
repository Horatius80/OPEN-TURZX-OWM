// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S21 settings page (OWM look step 5). Reference numbers are ref px of the 1140x800 window at 100 % DPI.
// Headless: UiSession.ShowOffscreen (off-screen, non-activating). Access via UIA patterns, fakes only, no input emulation.
[Collection("Views")]
public class SettingsPageS21Tests
{
    private sealed class RecordingShell : IShellActions
    {
        public int WeatherOpens { get; private set; }
        public void ImportOld() { }
        public void OpenSettingsFolder() { }
        public void RetryFpsHelper() { }
        public void CheckUpdateNow() { }
        public void OpenLogFolder() { }
        public void OpenWeather() => WeatherOpens++;
        public void OpenProjectPage() { }
    }

    private sealed record Rig(UiSession Ui, Window Win, FakeAppSettingsStore Store, RecordingShell Shell, SettingsViewModel Vm) : IDisposable
    {
        public void Dispose() => Ui.Dispose();
    }

    // Production always sets a scheduler (Adapters.cs); run the debounced flush right away off-thread.
    private sealed class ImmediateScheduler : IDebounceScheduler
    {
        public void Schedule(int delayMs, Action callback) => System.Threading.Tasks.Task.Run(callback);
    }

    private static Rig Open(FakeAppSettingsStore? store = null, string lang = "cs", ISensorOptionsSource? sensors = null, IAutostartController? autostart = null)
    {
        store ??= new FakeAppSettingsStore();
        var shell = new RecordingShell();
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs, null, shell, autostart, sensors ?? new TwoSensors()) { SaveScheduler = new ImmediateScheduler() };
        var ui = new UiSession();
        var win = ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(none, dialogs),
            new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            vm,
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            Loc(lang)) { Width = 1140, Height = 800 });
        UiNavigation.InvokeControl(ui, win, "Nav.Settings");
        Flush(ui, win);
        return new Rig(ui, win, store, shell, vm);
    }

    private static LocalizationService Loc(string lang = "cs")
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
    }

    private static void Flush(UiSession ui, Window win) =>
        ui.Invoke(() => { win.UpdateLayout(); win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
            if (Find(c, id) is { } r) return r;
        }
        return null;
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Walk(c)) yield return x;
        }
    }

    // Must run on the UI thread (called inside ui.Invoke).
    private static T Need<T>(Window w, string id) where T : FrameworkElement
    {
        var el = Find(w, id) as T;
        Assert.True(el is not null, $"missing AutomationId {id}");
        return el!;
    }

    private static Rect RectOf(Rig r, string id) =>
        r.Ui.Invoke(() =>
        {
            var e = Need<FrameworkElement>(r.Win, id);
            var o = e.PointToScreen(new Point(0, 0));
            var root = ((FrameworkElement)r.Win.Content).PointToScreen(new Point(0, 0));
            return new Rect(o.X - root.X, o.Y - root.Y, e.ActualWidth, e.ActualHeight);
        });

    private static void AssertRect(Rig r, string id, double x, double? y = null, double? w = null, double? h = null, double tol = 2)
    {
        var b = RectOf(r, id);
        Assert.True(Math.Abs(b.X - x) <= tol, $"{id} x: actual {b.X:0.#}, expected {x}+-{tol}");
        if (y is double yy) Assert.True(Math.Abs(b.Y - yy) <= tol, $"{id} y: actual {b.Y:0.#}, expected {yy}+-{tol}");
        if (w is double ww) Assert.True(Math.Abs(b.Width - ww) <= tol, $"{id} w: actual {b.Width:0.#}, expected {ww}+-{tol}");
        if (h is double hh) Assert.True(Math.Abs(b.Height - hh) <= tol, $"{id} h: actual {b.Height:0.#}, expected {hh}+-{tol}");
    }

    private static void AssertCentreY(Rig r, string id, double cy, double tol = 2)
    {
        var b = RectOf(r, id);
        var centre = b.Y + b.Height / 2;
        Assert.True(Math.Abs(centre - cy) <= tol, $"{id} centre y: actual {centre:0.#}, expected {cy}+-{tol}");
    }

    private static void Toggle(Rig r, string id) =>
        r.Ui.Invoke(() =>
        {
            ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(Need<CheckBox>(r.Win, id)).GetPattern(PatternInterface.Toggle)).Toggle();
            return true;
        });

    private static void Select(Rig r, string id) =>
        r.Ui.Invoke(() =>
        {
            ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(Need<RadioButton>(r.Win, id)).GetPattern(PatternInterface.SelectionItem)).Select();
            return true;
        });

    // ButtonAutomationPeer.Invoke is deferred: pump to ApplicationIdle in a separate call before the store is read.
    private static void Click(Rig r, string id)
    {
        r.Ui.Invoke(() =>
        {
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(Need<Button>(r.Win, id)).GetPattern(PatternInterface.Invoke)).Invoke();
            return true;
        });
        Flush(r.Ui, r.Win);
    }

    private sealed class TwoSensors : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => new[] { "CPU Package", "GPU Core" };
    }

    private static void SetText(Rig r, string id, string value) =>
        r.Ui.Invoke(() =>
        {
            ((IValueProvider)UIElementAutomationPeer.CreatePeerForElement(Need<TextBox>(r.Win, id)).GetPattern(PatternInterface.Value)).SetValue(value);
            return true;
        });

    private static void SelectIndex(Rig r, string id, int index) =>
        r.Ui.Invoke(() =>
        {
            Need<ComboBox>(r.Win, id).SelectedIndex = index;
            return true;
        });

    // Live items are debounced (S08 4.1, 500 ms): poll with a time limit instead of a fixed sleep.
    private static bool WaitFor(Func<bool> cond, int limitMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < limitMs)
        {
            if (cond()) return true;
            Thread.Sleep(20);
        }
        return cond();
    }

    // Expected combo left (window px): 246 + 31 + ceil(widest natural label width) + 2 + 12, floored by the 220 min combo width.
    private static double ExpectedComboLeft(Rig r) =>
        r.Ui.Invoke(() =>
        {
            var labels = Walk(r.Win).OfType<TextBlock>().Where(t => Equals(t.Tag, "LblCol")).ToList();
            Assert.True(labels.Count >= 10, $"label column TextBlocks (Tag=LblCol) missing: found {labels.Count}, expected >= 10");
            var widest = 0.0;
            foreach (var t in labels)
            {
                var w = t.Width;
                t.Width = double.NaN;
                t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                widest = Math.Max(widest, t.DesiredSize.Width);
                t.Width = w;
            }
            return Math.Min(246 + 31 + Math.Ceiling(widest) + 2 + 12, 704 - 220);
        });

    // S21d 1: de "CPU-Temperatursensor" is one line, not clipped (no mid-word break).
    [Fact]
    public void S21d_De_CpuTempLabel_SingleLine_NotClipped()
    {
        using var r = Open(lang: "de");
        var (h, oneLine, w, natural) = r.Ui.Invoke(() =>
        {
            var t = Walk(r.Win).OfType<TextBlock>().First(x => x.Text == "CPU-Temperatursensor");
            var probe = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontWeight = t.FontWeight, FontFamily = t.FontFamily };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return (t.ActualHeight, probe.DesiredSize.Height, t.ActualWidth, probe.DesiredSize.Width);
        });
        Assert.True(h > 0 && h <= oneLine + 1, $"label wraps: height {h} vs one line {oneLine}");
        Assert.True(w >= natural - 0.5, $"label clipped: width {w} < natural {natural}");
    }

    // S21d 4: every left label's vertical centre = its combo / text box centre (1 px), single- or multi-line.
    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    public void S21d_LeftLabels_CentredOnTheirControl(string lang)
    {
        using var r = Open(lang: lang);
        var rows = r.Ui.Invoke(() =>
        {
            var list = new List<(string text, double labelCy, double ctlCy)>();
            var canvas = (Canvas)Walk(r.Win).OfType<TextBlock>().First(x => Equals(x.Tag, "LblCol")).Parent;
            var kids = canvas.Children.OfType<FrameworkElement>().ToList();
            for (var i = 0; i < kids.Count; i++)
            {
                if (kids[i] is not TextBlock lb || !Equals(lb.Tag, "LblCol")) continue;
                var ctl = kids.Skip(i + 1).First(k => Equals(k.Tag, "ComboCol") || Equals(k.Tag, "ModelBox") || Equals(k.Tag, "FansBtn"));
                var lc = lb.TranslatePoint(new Point(0, lb.ActualHeight / 2), canvas).Y;
                var cc = ctl.TranslatePoint(new Point(0, ctl.ActualHeight / 2), canvas).Y;
                list.Add((lb.Text, lc, cc));
            }
            return list;
        });
        Assert.True(rows.Count >= 10, $"expected >=10 left rows, got {rows.Count}");
        foreach (var (text, lc, cc) in rows)
            Assert.True(Math.Abs(lc - cc) <= 1.0, $"[{lang}] '{text}' label centre {lc:0.#} vs control centre {cc:0.#}");
    }

    // S21d 2: long selected text -> one line, ellipsis, tooltip = full text.
    [Fact]
    public void S21d_Combo_LongItem_Ellipsis_And_Tooltip()
    {
        var longName = "NVIDIA GeForce RTX 4080 SUPER Founders Edition Very Long Sensor Name 0123456789 ABCDEFGHIJKLMNOP";
        using var r = Open(sensors: new LongSensor(longName));
        SelectIndex(r, "Set.Sensors.Gpu", 1);
        Flush(r.Ui, r.Win);
        var (trim, fits, tip, selText) = r.Ui.Invoke(() =>
        {
            var combo = Need<ComboBox>(r.Win, "Set.Sensors.Gpu");
            var tb = Walk(combo).OfType<TextBlock>().FirstOrDefault(x => x.Text == longName);
            return (tb?.TextTrimming, tb is not null && tb.ActualWidth <= combo.ActualWidth - 20, combo.ToolTip as string, tb?.Text);
        });
        Assert.Equal(longName, selText);
        Assert.Equal(TextTrimming.CharacterEllipsis, trim);
        Assert.True(fits, "selected text must stay inside the combo (clear of the arrow)");
        Assert.Equal(longName, tip);
    }

    // S21d 3: Auto = checkbox centred above its (full) label; stack fits the row; right edge at the combo right edge.
    // T1045: all three rows (CPU/GPU/RAM) must show the caption on ONE line (ActualHeight < 1.5 * one-line probe height).
    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("hu")]
    public void S21d_AutoStack_CentredAboveLabel_FitsRow(string lang)
    {
        using var r = Open(lang: lang);
        var (boxCx, textCx, textW, natural, stackH, boxH, stackR) = r.Ui.Invoke(() =>
        {
            var cb = Need<CheckBox>(r.Win, "Set.Model.Cpu.Auto");
            var tb = Walk(cb).OfType<TextBlock>().First();
            var box = Walk(cb).OfType<Border>().First(b => b.Width == 13);
            var probe = new TextBlock { Text = tb.Text, FontSize = tb.FontSize, FontFamily = tb.FontFamily };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var bc = box.TranslatePoint(new Point(box.ActualWidth / 2, 0), cb).X;
            var tc = tb.TranslatePoint(new Point(tb.ActualWidth / 2, 0), cb).X;
            return (bc, tc, tb.ActualWidth, probe.DesiredSize.Width, cb.ActualHeight, Need<TextBox>(r.Win, "Set.Model.Cpu").ActualHeight, RectOf(r, "Set.Model.Cpu.Auto").Right);
        });
        Assert.True(Math.Abs(boxCx - textCx) <= 2, $"box centre {boxCx} vs label centre {textCx}");
        Assert.True(textW >= natural - 0.5, $"Auto text clipped/wrapped: {textW} < {natural}");
        Assert.True(stackH <= boxH + 0.5, $"stack {stackH} taller than row box {boxH}");
        Assert.True(Math.Abs(stackR - 704) <= 2, $"stack right {stackR} != combo right 704");

        // T1045: caption on one line in all three rows.
        var rows = r.Ui.Invoke(() =>
        {
            var list = new List<(string id, double h, double oneLine)>();
            foreach (var id in new[] { "Set.Model.Cpu.Auto", "Set.Model.Gpu.Auto", "Set.Model.Ram.Auto" })
            {
                var cb = Need<CheckBox>(r.Win, id);
                var tb = Walk(cb).OfType<TextBlock>().First();
                var probe = new TextBlock { Text = tb.Text, FontSize = tb.FontSize, FontFamily = tb.FontFamily, TextWrapping = TextWrapping.NoWrap };
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                list.Add((id, tb.ActualHeight, probe.DesiredSize.Height));
            }
            return list;
        });
        foreach (var (id, h, oneLine) in rows)
            Assert.True(h < 1.5 * oneLine, $"[{lang}] {id}: caption wraps: height {h:F1} >= 1.5 x one line {oneLine:F1}");
    }

    // User 2026-11-18: grid checkbox label cap band (cap top..baseline of line 1) centred on the box, 1 px, 1140x800.
    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    public void S21d_GridCheckbox_LabelCapBand_CentredOnBox(string lang)
    {
        using var r = Open(lang: lang);
        var ids = new[] { "Set.General.Autostart", "Set.General.Compat", "Set.Sensors.HideDisks", "Set.General.MsgOnBoot", "Set.Display.ShortNames", "Set.Display.Units" };
        var offs = r.Ui.Invoke(() =>
        {
            var list = new List<(string, double)>();
            foreach (var id in ids)
            {
                var cb = Need<CheckBox>(r.Win, id);
                var tb = Walk(cb).OfType<TextBlock>().First();
                var box = Walk(cb).OfType<Border>().First(b => b.Width == 13);
                var ft = new FormattedText("H", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black, 1.0);
                var tf = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
                var cap = tf.CapsHeight * tb.FontSize;
                var lineH = tb.LineHeight > 0 ? tb.LineHeight : ft.Height;
                var tbTop = tb.TranslatePoint(new Point(0, 0), cb).Y;
                var baseline = tbTop + (lineH - ft.Height) / 2 + ft.Baseline;
                var capCentre = baseline - cap / 2;
                var boxCentre = box.TranslatePoint(new Point(0, box.ActualHeight / 2), cb).Y;
                list.Add((id, capCentre - boxCentre));
            }
            return list;
        });
        foreach (var (id, off) in offs)
            Assert.True(Math.Abs(off) <= 1.0, $"{lang} {id}: label cap centre - box centre = {off:F2} px");
    }

    private sealed class LongSensor : ISensorOptionsSource
    {
        private readonly string _n;
        public LongSensor(string n) => _n = n;
        public IReadOnlyList<string> Entries(string controlId) => new[] { _n, "GPU Core" };
    }

    // User 2026-11-18: no visible vertical scrollbar at 1140x800 (section cards below the ref block are reached by wheel/UIA).
    [Fact]
    public void S21_NoVisibleVerticalScrollBar_At1140x800()
    {
        using var r = Open();
        var (vis, vp, refH) = r.Ui.Invoke(() =>
        {
            r.Win.UpdateLayout();
            var sv = Walk(r.Win).OfType<ScrollViewer>().First(s => s.Name == "PageScroll");
            var rb = Walk(r.Win).OfType<Viewbox>().First(v => v.Name == "RefBox");
            return (sv.ComputedVerticalScrollBarVisibility, sv.ViewportHeight, rb.ActualHeight);
        });
        Assert.True(vp > 0 && refH > 0, "layout not measured");
        Assert.True(refH <= vp + 0.5, $"ref block {refH} must fit viewport {vp}");
        Assert.NotEqual(Visibility.Visible, vis);
    }

    // S21 USER decisions 2026-11-18: every ref-block target >= 24 DIP tall, no overlaps, block fits the viewport (no scroll).
    [Fact]
    public void S21_RefBlock_Targets24_NoOverlap_FitsViewport()
    {
        using var r = Open();
        var (items, fitsBottom) = r.Ui.Invoke(() =>
        {
            var netcard = Need<FrameworkElement>(r.Win, "Set.Sensors.Netcard");
            var canvas = (Canvas)VisualTreeHelper.GetParent(netcard);
            var root = ((FrameworkElement)r.Win.Content).PointToScreen(new Point(0, 0));
            var list = new List<(string Id, Rect B, bool Target)>();
            foreach (var c in canvas.Children.OfType<FrameworkElement>())
            {
                var id = AutomationProperties.GetAutomationId(c);
                if (string.IsNullOrEmpty(id) || c.Visibility != Visibility.Visible || c.ActualHeight <= 0) continue;
                var o = c.PointToScreen(new Point(0, 0));
                var w = c.ActualWidth;
                if (c is CheckBox or RadioButton or TextBlock { TextWrapping: TextWrapping.NoWrap })
                {
                    var fixedW = c.Width;
                    c.Width = double.NaN;
                    c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); // natural width: overflow/clip shows as overlap
                    w = Math.Max(w, c.DesiredSize.Width);
                    c.Width = fixedW;
                }
                list.Add((id, new Rect(o.X - root.X, o.Y - root.Y, w, c.ActualHeight), c is CheckBox or RadioButton));
            }
            var sv = Walk(r.Win).OfType<ScrollViewer>().First(s => s.Name == "PageScroll");
            var cb = canvas.PointToScreen(new Point(0, canvas.ActualHeight)).Y;
            return (list, cb <= sv.PointToScreen(new Point(0, sv.ViewportHeight)).Y + 0.5);
        });
        foreach (var t in items.Where(i => i.Target)) Assert.True(t.B.Height >= 24 - 0.01, $"{t.Id} height {t.B.Height:0.#} < 24");
        for (var a = 0; a < items.Count; a++)
            for (var b = a + 1; b < items.Count; b++)
                Assert.False(Rect.Intersect(items[a].B, items[b].B) is { IsEmpty: false, Width: > 0.5, Height: > 0.5 }, $"{items[a].Id} {items[a].B} overlaps {items[b].Id} {items[b].B}");
        Assert.True(fitsBottom, "ref block must fit the viewport without vertical scroll");
    }

    // Sec 1 + sec 2 + sec 3 + sec 4 + sec 5 + sec 6 + sec 7: measured bounds of ref controls (+-2 px).
    [Fact]
    public void S21_Bounds_RefControls_WithinTwoPixels()
    {
        using var r = Open();

        // S21d 1+3: label column = widest left label (measured) + 2, gap 12; combo right edge fixed (divider - 12); min width 220.
        var rows = new (string Id, double Cy)[]
        {
            ("Set.Sensors.Netcard", 77), ("Set.Sensors.CpuTemp", 187), ("Set.Sensors.CpuVolt", 242),
            ("Set.Sensors.CpuUsage", 297), ("Set.Sensors.Gpu", 352),
        };
        var comboLeft = ExpectedComboLeft(r);
        foreach (var (id, cy) in rows)
        {
            AssertRect(r, id, comboLeft, w: 704 - comboLeft);
            AssertCentreY(r, id, cy);
            Assert.True(RectOf(r, id).Width >= 220 - 0.5, $"{id} narrower than 220");
        }

        // model text boxes start at the combo left; right edge 12 px before the Auto stack.
        foreach (var id in new[] { "Set.Model.Cpu", "Set.Model.Gpu", "Set.Model.Ram" })
        {
            AssertRect(r, id, comboLeft);
            Assert.True(Math.Abs(RectOf(r, id + ".Auto").X - (RectOf(r, id).Right + 12)) <= 2, $"{id}: 12 px gap to Auto stack");
        }

        // sec 3: city block.
        // User request 2026-12-03 (T083): Enter city has the same left/right edges and width as the Select city combo; top/height unchanged.
        var cityCombo = RectOf(r, "Set.Weather.CityList");
        AssertRect(r, "Set.Weather.CityInput", cityCombo.X, 66, cityCombo.Width, 39);
        AssertRect(r, "Set.Weather.CityList", 889, 190, 226, 27); // user decision 2026-12-26: K2 layout (T1048)
        AssertRect(r, "Set.Weather.CitySearch", 939, 130, 176, 35);
        AssertRect(r, "Set.General.Language", 889, 279, 226, 27);

        // S21e: S21h grid: left col Autostart, Compat, HideDisks; right col MsgOnBoot, ShortNames, Units; row centres 328 / 383 / 438 (= left rows 5-7), then full-width delay line (box x943 y474 170x38).
        AssertRect(r, "Set.General.Autostart", 744);
        AssertCentreY(r, "Set.General.Autostart", 339);
        AssertRect(r, "Set.General.Compat", 744);
        AssertCentreY(r, "Set.General.Compat", 377);
        AssertRect(r, "Set.Sensors.HideDisks", 744);
        AssertCentreY(r, "Set.Sensors.HideDisks", 415);
        AssertRect(r, "Set.General.MsgOnBoot", 942);
        AssertCentreY(r, "Set.General.MsgOnBoot", 339);
        AssertRect(r, "Set.Display.ShortNames", 942);
        AssertCentreY(r, "Set.Display.ShortNames", 377);
        AssertRect(r, "Set.Display.Units", 942);
        AssertCentreY(r, "Set.Display.Units", 415);
        AssertRect(r, "Set.General.AutostartDelay", 943, 500, 170, 38);
        AssertCentreY(r, "Set.General.AutostartDelay", 519);

        // sec 6: language & weather button, theme radios (x744, centres 608 / 645 / 682, S33 item 15), save button, restart note.
        AssertRect(r, "Set.General.LangWeather", 942, 445, 173, 30);
        AssertRect(r, "Set.General.Theme.Light", 744);
        AssertCentreY(r, "Set.General.Theme.Light", 608.5);
        AssertRect(r, "Set.General.Theme.Dark", 744);
        AssertCentreY(r, "Set.General.Theme.Dark", 647.5);
        AssertRect(r, "Set.General.Theme.System", 744);
        AssertCentreY(r, "Set.General.Theme.System", 686.5);
        AssertRect(r, "Set.Save", 504, 647, 173, 101);
        AssertRect(r, "Set.General.Gallery", 304, 647, 173, 101); // S33 v2: bottom 748 = DownloadLog bottom (runtime probe)
        AssertRect(r, "Set.RestartNote", 544, 781); // user decision 2026-12-25: key warning + note are centred together in the gray strip (was 773)

        // sec 7: bottom buttons, y755..783.
        AssertRect(r, "Set.DownloadLog", 1012, 719, 103, 29);
    }

    // CEO decision GAP-2/3: sensor combos and model override rows, new keys persisted.
    [Fact]
    public void S21_SensorRows_AndModelOverrides_PersistNewKeys()
    {
        var store = new FakeAppSettingsStore();
        store.Write("telemetry.modelOverride.cpu", "Intel Core i5");
        store.Write("telemetry.modelOverride.gpu", "RTX 4060");
        using var r = Open(store);

        foreach (var id in new[] { "Set.Sensors.CpuVolt", "Set.Sensors.Gpu" }) // fan keys: S26 popup role-combo persist test covers them
        {
            var count = r.Ui.Invoke(() => Need<ComboBox>(r.Win, id).Items.Count);
            Assert.True(count >= 2, $"{id}: expected Auto entry plus telemetry entries, got {count} items");
        }
        SelectIndex(r, "Set.Sensors.Gpu", 1);
        Flush(r.Ui, r.Win);
        // S37 (restart flow): telemetry.sensor.gpu is save-gated (written on Save + restart dialog Yes), so selection only stages it.
        // The view harness cannot inject a restarter, so assert pending-restart instead of the persisted key.
        Assert.False(WaitFor(() => r.Store.Read("telemetry.sensor.gpu") is not null), "S37: telemetry.sensor.gpu must NOT be written on selection");
        Assert.True(r.Ui.Invoke(() => r.Vm.HasPendingRestart), "S37: GPU selection must set HasPendingRestart");

        // Ref state: CPU and GPU overrides on (auto off), RAM auto on.
        Assert.False(r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.Model.Cpu.Auto").IsChecked == true), "CPU auto must be off when an override is stored");
        Assert.False(r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.Model.Gpu.Auto").IsChecked == true), "GPU auto must be off when an override is stored");
        Assert.True(r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.Model.Ram.Auto").IsChecked == true), "RAM auto must be on without an override");
        Assert.False(r.Ui.Invoke(() => Need<TextBox>(r.Win, "Set.Model.Ram").IsEnabled), "RAM textbox must be disabled while auto");
        Assert.Equal("Intel Core i5", r.Ui.Invoke(() => Need<TextBox>(r.Win, "Set.Model.Cpu").Text));

        SetText(r, "Set.Model.Cpu", "Ryzen 9");
        Click(r, "Set.Save");
        Flush(r.Ui, r.Win);
        Assert.Equal("Ryzen 9", r.Store.Read("telemetry.modelOverride.cpu"));
    }

    // sec 5 + GAP-6, A-094: delay always enabled, any int >= 0, invalid -> error + field reset "0", applied on Ulozit.
    [Fact]
    public void S21_AutostartDelay_AlwaysEnabled_AnyNonNegativeInt_InvalidResetsToZero()
    {
        var store = new FakeAppSettingsStore();
        store.Write("shell.autostart", "false");
        store.Write("shell.autostartDelaySec", "20");
        using var r = Open(store);

        Assert.True(r.Ui.Invoke(() => Need<TextBox>(r.Win, "Set.General.AutostartDelay").IsEnabled), "delay must be enabled while autostart is off");

        SetText(r, "Set.General.AutostartDelay", "-1");
        Flush(r.Ui, r.Win);
        Assert.Equal(Visibility.Visible, r.Ui.Invoke(() => Need<Label>(r.Win, "Set.General.AutostartDelay.Error").Visibility));
        Assert.Equal("0", r.Ui.Invoke(() => Need<TextBox>(r.Win, "Set.General.AutostartDelay").Text));
        Assert.Equal("20", r.Store.Read("shell.autostartDelaySec"));
        Click(r, "Set.Save");
        Assert.Equal("0", r.Store.Read("shell.autostartDelaySec"));

        SetText(r, "Set.General.AutostartDelay", "7");
        Flush(r.Ui, r.Win);
        Assert.Equal(Visibility.Collapsed, r.Ui.Invoke(() => Need<Label>(r.Win, "Set.General.AutostartDelay.Error").Visibility));
        Click(r, "Set.Save");
        Assert.Equal("7", r.Store.Read("shell.autostartDelaySec"));

        SetText(r, "Set.General.AutostartDelay", "45");
        Flush(r.Ui, r.Win);
        Assert.Equal(Visibility.Collapsed, r.Ui.Invoke(() => Need<Label>(r.Win, "Set.General.AutostartDelay.Error").Visibility));
        Click(r, "Set.Save");
        Assert.Equal("45", r.Store.Read("shell.autostartDelaySec"));

        SetText(r, "Set.General.AutostartDelay", "500");
        Flush(r.Ui, r.Win);
        Assert.Equal(Visibility.Collapsed, r.Ui.Invoke(() => Need<Label>(r.Win, "Set.General.AutostartDelay.Error").Visibility));
        Click(r, "Set.Save");
        Assert.Equal("500", r.Store.Read("shell.autostartDelaySec"));

        SetText(r, "Set.General.AutostartDelay", "abc");
        Flush(r.Ui, r.Win);
        Assert.Equal(Visibility.Visible, r.Ui.Invoke(() => Need<Label>(r.Win, "Set.General.AutostartDelay.Error").Visibility));
        Assert.Equal("0", r.Ui.Invoke(() => Need<TextBox>(r.Win, "Set.General.AutostartDelay").Text));

        SetText(r, "Set.General.AutostartDelay", "");
        Flush(r.Ui, r.Win);
        Assert.Equal(Visibility.Visible, r.Ui.Invoke(() => Need<Label>(r.Win, "Set.General.AutostartDelay.Error").Visibility));
        Assert.Equal("0", r.Ui.Invoke(() => Need<TextBox>(r.Win, "Set.General.AutostartDelay").Text));

        Toggle(r, "Set.General.Autostart");
        Flush(r.Ui, r.Win);
        Click(r, "Set.Save");
        Assert.Equal("true", r.Store.Read("shell.autostart"));
    }

    // A-095: a refused autostart apply reverts the VM, so the checkbox has to follow it back.
    [Fact]
    public void S21_RefusedAutostartSave_CheckboxShowsStoredState()
    {
        foreach (var stored in new string?[] { null, "true" })
        {
            var store = new FakeAppSettingsStore();
            if (stored is not null) { store.Write("shell.autostart", stored); }
            var autostart = new OpenTurzx.App.Tests.FakeAutostartController(AutostartApplyResult.Failure("denied"));
            using var r = Open(store, autostart: autostart);
            var expected = stored == "true";

            Toggle(r, "Set.General.Autostart");
            Flush(r.Ui, r.Win);
            Click(r, "Set.Save");

            Assert.Single(autostart.Calls);
            Assert.Equal("set.error.autostart", r.Vm.SaveMessage);
            Assert.Equal(expected, r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.General.Autostart").IsChecked));
        }
    }

    // r2c2 "Fahrenheit" = display.units (SCOPE11), checked = imperial, live (no Save).
    [Fact]
    public void S21_FahrenheitCheckbox_MapsDisplayUnits_Live()
    {
        var store = new FakeAppSettingsStore();
        store.Write("display.units", "metric");
        using var r = Open(store);

        Assert.False(r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.Display.Units").IsChecked == true), "Fahrenheit must be unchecked for metric");

        Toggle(r, "Set.Display.Units");
        Flush(r.Ui, r.Win);
        Assert.True(WaitFor(() => r.Store.Read("display.units") == "imperial"), "Fahrenheit on must persist display.units=imperial live");

        Toggle(r, "Set.Display.Units");
        Flush(r.Ui, r.Win);
        Assert.True(WaitFor(() => r.Store.Read("display.units") == "metric"), "Fahrenheit off must persist display.units=metric live");
    }

    // S21g: Set.General.Compat toggles shell.compatStart live.
    [Fact]
    public void S21g_CompatCheckbox_TogglePersistsShellCompatStart()
    {
        using var r = Open();
        Assert.False(r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.General.Compat").IsChecked == true), "Compat must default to unchecked");
        Toggle(r, "Set.General.Compat");
        Flush(r.Ui, r.Win);
        Assert.True(WaitFor(() => r.Store.Read("shell.compatStart") == "true"), "Compat on must persist shell.compatStart=true live");
        Toggle(r, "Set.General.Compat");
        Flush(r.Ui, r.Win);
        Assert.True(WaitFor(() => r.Store.Read("shell.compatStart") == "false"), "Compat off must persist shell.compatStart=false live");
    }

    // user decision 2026-12-26 (K2, T1048): the right column has its own equal-gap rhythm; tops asserted absolutely (was: snap to left rows).
    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    public void S21h_RightColumn_Tops_K2(string lang)
    {
        using var r = Open(lang: lang);
        double Top(string id) => RectOf(r, id).Y;
        var tops = new (string Id, double Top)[]
        {
            ("Set.Weather.CityInput", 66), ("Set.Weather.CitySearch", 130), ("Set.Weather.CityList", 190), ("Set.General.Language", 279),
            ("Set.General.MsgOnBoot", 327), ("Set.General.Autostart", 327), ("Set.Display.ShortNames", 365), ("Set.General.Compat", 365),
            ("Set.Display.Units", 403), ("Set.Sensors.HideDisks", 403), ("Set.General.LangWeather", 445), ("Set.General.AutostartDelay", 500),
        };
        foreach (var (id, top) in tops)
        {
            Assert.True(Math.Abs(Top(id) - top) <= 1, $"{id} top {Top(id):0.##} vs {top}");
        }
    }

    // S22 sec 2: Set.Display.ShortNames checkbox sits in the free option slot row 6 col 2 (x942, centre y383), default unchecked,
    // toggles and persists info.shortNames (live apply).
    [Fact]
    public void S22_ShortNames_CheckboxAtFreeSlot_DefaultOff_TogglePersistsInfoShortNames()
    {
        using var r = Open();
        AssertRect(r, "Set.Display.ShortNames", 942);
        AssertCentreY(r, "Set.Display.ShortNames", 377);
        Assert.False(r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.Display.ShortNames").IsChecked == true), "Short names must default to unchecked");

        Toggle(r, "Set.Display.ShortNames");
        Flush(r.Ui, r.Win);
        Assert.True(WaitFor(() => r.Store.Read("info.shortNames") == "true"), "Short names on must persist info.shortNames=true live");

        Toggle(r, "Set.Display.ShortNames");
        Flush(r.Ui, r.Win);
        Assert.True(WaitFor(() => r.Store.Read("info.shortNames") == "false"), "Short names off must persist info.shortNames=false live");
    }

    // S22 sec 2 round-trip: a stored info.shortNames=true reloads the checkbox as checked.
    [Fact]
    public void S22_ShortNames_StoredTrue_ReloadsChecked()
    {
        var store = new FakeAppSettingsStore();
        store.Write("info.shortNames", "true");
        using var r = Open(store);

        Assert.True(r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.Display.ShortNames").IsChecked == true), "Stored info.shortNames=true must reload checked");
    }

    [Theory]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    public void T962_AnimationsCheckbox_BoxAlignedWithLightRadio_AndNoOverlap(OpenTurzx.App.Shell.ThemeMode mode)
    {
        using var r = Open();
        r.Ui.Invoke(() =>
        {
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, r.Win.Resources);
            r.Win.UpdateLayout();
            var anim = Need<CheckBox>(r.Win, "Set.General.Animations");
            var light = Need<RadioButton>(r.Win, "Set.General.Theme.Light");
            Assert.Equal(696, Canvas.GetLeft(anim), 1);

            static IEnumerable<DependencyObject> Desc(DependencyObject root)
            {
                yield return root;
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
                    foreach (var c in Desc(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return c;
            }
            var animBox = Desc(anim).OfType<Border>().First(b => Math.Abs(b.Width - 13) < 0.5 && Math.Abs(b.Height - 13) < 0.5);
            var lightBox = Desc(light).OfType<Border>().First(b => Math.Abs(b.Width - 13) < 0.5 && Math.Abs(b.Height - 13) < 0.5);
            var animTop = animBox.TranslatePoint(new Point(0, 0), r.Win).Y;
            var lightTop = lightBox.TranslatePoint(new Point(0, 0), r.Win).Y;
            Assert.True(Math.Abs(animTop - lightTop) <= 0.5, $"[{mode}] anim box Y {animTop:0.##} != light box Y {lightTop:0.##}");
            Assert.True(Math.Abs((animTop + animBox.ActualHeight) - (lightTop + lightBox.ActualHeight)) <= 0.5);

            var fw = Desc(r.Win).OfType<FrameworkElement>().First(e => e.Name == "FontWeightBlock");
            var animBottom = anim.TranslatePoint(new Point(0, anim.ActualHeight), r.Win).Y;
            var fwTop = fw.TranslatePoint(new Point(0, 0), r.Win).Y;
            Assert.True(animBottom <= fwTop + 0.5, $"[{mode}] anim bottom {animBottom:0.##} overlaps FontWeightBlock top {fwTop:0.##}");
            return true;
        });
    }

    [Fact]
    public void T962_AnimationsCheckbox_DefaultOff_Persists_AndReloadsChecked()
    {
        var store = new FakeAppSettingsStore();
        using (var r = Open(store))
        {
            AssertRect(r, "Set.General.Animations", 942);
            Assert.False(r.Ui.Invoke(() => Need<CheckBox>(r.Win, "Set.General.Animations").IsChecked == true));
            Toggle(r, "Set.General.Animations");
            Flush(r.Ui, r.Win);
            Assert.True(WaitFor(() => r.Store.Read("ui.animations") == "true"), "Checking Set.General.Animations must store ui.animations=true");
        }

        using (var reopened = Open(store))
        {
            Assert.True(reopened.Ui.Invoke(() => Need<CheckBox>(reopened.Win, "Set.General.Animations").IsChecked == true), "Stored ui.animations=true must reload checked");
        }
    }

    // sec 6: three theme radios, exactly one checked, preview live, persisted on Ulozit only.
    [Fact]
    public void S21_ThemeMode_ThreeRadios_PersistOnSave()
    {
        var store = new FakeAppSettingsStore();
        store.Write("ui.theme", "dark");
        using var r = Open(store);

        var states = r.Ui.Invoke(() => new[]
        {
            Need<RadioButton>(r.Win, "Set.General.Theme.Light").IsChecked == true,
            Need<RadioButton>(r.Win, "Set.General.Theme.Dark").IsChecked == true,
            Need<RadioButton>(r.Win, "Set.General.Theme.System").IsChecked == true,
        });
        Assert.Equal(new[] { false, true, false }, states);

        Select(r, "Set.General.Theme.System");
        Flush(r.Ui, r.Win);
        Assert.True(WaitFor(() => r.Store.Read("ui.theme") == "system"), "Theme radio must apply and persist immediately");
    }

    // sec 6: "Jazyk & Pocasi" opens the existing WeatherWindow (through the shell seam).
    [Fact]
    public void S21_LangWeatherButton_OpensWeatherWindow()
    {
        using var r = Open();
        Assert.Equal(0, r.Shell.WeatherOpens);

        Click(r, "Set.General.LangWeather");
        Flush(r.Ui, r.Win);

        Assert.Equal(1, r.Shell.WeatherOpens);
    }

    // GAP-10: Set.Save, Set.RestartNote, Set.DownloadLog present and visible.
    [Fact]
    public void S21_BottomControls_SavePresent_RestartNote_DownloadLog()
    {
        using var r = Open();

        foreach (var id in new[] { "Set.Save", "Set.RestartNote", "Set.DownloadLog" })
        {
            var visible = r.Ui.Invoke(() => Need<FrameworkElement>(r.Win, id).IsVisible);
            Assert.True(visible, $"{id} must be present and visible");
        }
        var note = r.Ui.Invoke(() => Need<FrameworkElement>(r.Win, "Set.RestartNote") switch
        {
            ContentControl cc => cc.Content as string ?? string.Empty,
            TextBlock tb => tb.Text,
            _ => string.Empty,
        });
        Assert.False(string.IsNullOrWhiteSpace(note), "Set.RestartNote must carry the restart text");
    }

    // Regression guard: kept controls (sensors, update button, start options) stay present.
    [Fact]
    public void S21_KeptControls_StillPresent()
    {
        using var r = Open();

        var kept = new[]
        {
            "Set.Sensors.Netcard", "Set.Sensors.CpuTemp", "Set.Sensors.CpuUsage",
            "Set.Update.Enabled",
        };
        foreach (var id in kept)
        {
            var present = r.Ui.Invoke(() => Find(r.Win, id) is not null);
            Assert.True(present, $"kept control {id} missing");
        }
    }
}
