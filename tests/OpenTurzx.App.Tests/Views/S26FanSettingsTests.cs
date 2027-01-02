// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// S26 fans role popup (docs/specs/S26-fans.md, approved target work/owm-look/s26/s26-fans-role-light-v2.png).
// The 4 fixed fan combos are replaced by one "Ventilátory" row with button Set.Fans.Open that opens popup Set.Fans.Popup.
// Everything is looked up at runtime by AutomationId / text, so this file compiles before the layout exists;
// a missing control fails its Assert.NotNull. Runs headless: off-screen window, UiSession (STA), no input emulation.
[Collection("Views")]
public class S26FanSettingsTests
{
    private const string Lang = "cs";
    private const double Tol = 0.5;
    private const double WinW = 1140;
    private const double WinH = 800;
    private const double LeftColumnMaxX = 470;

    // Role rows in popup order. Sensor items = FanSensorIds below (N = 5, so SYS rows = N - 3 = 2).
    private static readonly string[] RoleKeys = { "cpu.fan", "fan.cpuopt", "fan.pump", "fan.case1", "fan.case2" };
    private static readonly string[] RoleLabels = { "CPU ventilátor", "CPU OPT", "Čerpadlo", "SYS #1", "SYS #2" };
    private static readonly string[] FanSensorIds = { "/lpc/it8689e/0/fan/0", "/lpc/it8689e/0/fan/1", "/lpc/it8689e/0/fan/4", "/lpc/it8689e/0/fan/5", "/lpc/it8689e/0/fan/6" };
    private static readonly string[] FanSensorNames = { "CPU Fan", "Pump", "System", "Fan 4", "Fan 5" };

    // T268: the popup must display the sensor FanRoleProvider.ResolveAuto would read for a stored "auto", not Unassigned.
    private const string Auto = "auto";

    private static FakeAppSettingsStore AutoStore()
    {
        var s = new FakeAppSettingsStore();
        s.Write("telemetry.sensor.cpuFan", Auto);
        return s;
    }

    private static string TagOf(Page p, Popup pp, string roleKey)
    {
        var combo = LogicalById(pp, "Set.Fans.Role." + roleKey) as ComboBox;
        Assert.NotNull(combo);
        return ItemKey(combo!.SelectedItem) ?? "";
    }

    private static void ClickReset(Page p, Popup pp)
    {
        var reset = LogicalById(pp!, "Set.Fans.Reset") as UIElement;
        Assert.NotNull(reset);
        p.Ui.Invoke(() =>
        {
            reset!.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonUpEvent, Source = reset });
            p.Window.UpdateLayout();
            p.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    // T268 edge case 4: the popup's displayed sensor is the one FanRoleProvider reads for "auto".
    private sealed class FakeFanSensors : IFanSensors
    {
        private readonly string[] _ids;
        private readonly string[] _names;
        public FakeFanSensors(string[] ids, string[] names) { _ids = ids; _names = names; }
        public FanSnapshot Current { get; private set; } = new(FanStatus.Ok, Array.Empty<FanSensor>());
        public void Seed() => Current = new FanSnapshot(FanStatus.Ok,
            _ids.Select((id, i) => new FanSensor(id, i < _names.Length ? _names[i] : id, 1000 + i)).ToList());
    }

    [Fact]
    public void T268_AutoRow_ShowsResolvedSensor_NotUnassigned()
    {
        var store = AutoStore();
        WithPage(store, p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);
            // "CPU Fan" matches the provider's "CPU" rule -> sensor 0, not Unassigned.
            Assert.Equal(FanSensorIds[0], TagOf(p, pp!, "cpu.fan"));
            Assert.Equal("CPU Fan", ItemText((LogicalById(pp!, "Set.Fans.Role.cpu.fan") as ComboBox)!.SelectedItem));
        });
    }

    [Fact]
    public void T268_Reset_ShowsResolvedFans_AndKeepsAutoInStore()
    {
        var store = SeededStore(); // explicit concrete ids first
        WithPage(store, p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);
            Assert.Equal(FanSensorIds[0], TagOf(p, pp!, "cpu.fan")); // precondition
            ClickReset(p, pp);
            Assert.Equal(FanSensorIds[0], TagOf(p, pp, "cpu.fan"));
            Assert.Equal(FanSensorIds[1], TagOf(p, pp, "fan.pump"));
            Assert.Equal("none", TagOf(p, pp, "fan.cpuopt")); // no "opt" sensor -> Unassigned is correct
            Assert.NotEqual("none", TagOf(p, pp, "fan.case1"));
            Assert.NotEqual("none", TagOf(p, pp, "fan.case2"));
            p.Settings.SaveCommand.Execute(null);
            p.Settings.FlushAsync().GetAwaiter().GetResult();
            Assert.Equal(Auto, store.Read("telemetry.sensor.cpuFan"));
            Assert.Equal(Auto, store.Read("telemetry.sensor.pump"));
        });
    }

    [Fact]
    public void T268_UnresolvableAuto_ShowsUnassigned()
    {
        var store = new FakeAppSettingsStore();
        store.Write("telemetry.sensor.pump", Auto); // no sensor name contains "pump"
        WithPage(store, p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);
            Assert.Equal("none", TagOf(p, pp!, "fan.pump"));
        }, new FanSensors(new[] { "/lpc/it8689e/0/fan/0", "/lpc/it8689e/0/fan/1", "/lpc/it8689e/0/fan/2" }, new[] { "CPU Fan", "System", "Fan 3" }));
    }

    // T268 edge case 6: no sensors at all -> only the CPU row stays and is Unassigned, no crash.
    [Fact]
    public void T268_NoSensors_AutoAndExplicit_OnlyCpuRowUnassigned_NoCrash()
    {
        var store = new FakeAppSettingsStore();
        store.Write("telemetry.sensor.cpuFan", Auto);
        store.Write("telemetry.sensor.pump", FanSensorIds[1]);
        store.Write("telemetry.sensor.caseFan1", Auto);
        WithPage(store, p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);
            Assert.Equal("none", TagOf(p, pp!, "cpu.fan"));
            foreach (var key in RoleKeys.Where(k => k != "cpu.fan"))
                Assert.Null(LogicalById(pp!, "Set.Fans.Role." + key));
        }, new NoFanSensors());
    }

    [Fact]
    public void T268_AutoDisplay_MatchesFanRoleProvider()
    {
        var store = AutoStore();
        WithPage(store, p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);
            var shown = TagOf(p, pp!, "cpu.fan");
            var sensors = new FakeFanSensors(FanSensorIds, FanSensorNames);
            sensors.Seed();
            var provider = new FanRoleProvider(sensors, store.Read);
            var rpm = provider.Read("cpu.fan", "");
            Assert.NotNull(rpm);
            var idx = Array.IndexOf(FanSensorIds, shown);
            Assert.True(idx >= 0, $"popup shows {shown}, not a known sensor");
            Assert.Equal(1000 + idx, Convert.ToDouble(rpm));
        });
    }

    [Fact]
    public void S26_OldFanCombos_AreGone_AndFansButtonReplacesThemInVentilatoryRow()
    {
        WithPage(SeededStore(), p =>
        {
            foreach (var id in new[] { "Set.Sensors.CpuFan", "Set.Sensors.Pump", "Set.Sensors.CaseFan1", "Set.Sensors.CaseFan2" })
                Assert.Null(LogicalById(p.Window, id)); // old fixed fan combo still present

            var btn = LogicalById(p.Window, "Set.Fans.Open") as Button;
            Assert.NotNull(btn);
            Assert.Equal("Volby", Convert.ToString(btn!.Content));

            var label = Logical(p.Window).OfType<TextBlock>().FirstOrDefault(t => Equals(t.Tag, "LblCol") && t.Text == "Ventilátory");
            Assert.NotNull(label);
            AssertNear(CY(label!), CY(btn), 10, "Ventilátory label centre vs Set.Fans.Open centre");
            Assert.Equal(label!.FontSize, btn.FontSize);
        });
    }

    [Fact]
    public void S26_Popup_HeaderRowsOrderTooltips_UnassignedFirstItem_NoGpuRow()
    {
        WithPage(SeededStore(), p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);
            Assert.True(pp!.IsOpen, "Set.Fans.Popup is not open after clicking Set.Fans.Open");

            Assert.True(Logical(pp).OfType<TextBlock>().Any(t => t.Text == "PŘIŘADIT VENTILÁTORY"),
                "popup header PŘIŘADIT VENTILÁTORY not found");

            var roleCombos = Logical(pp).OfType<ComboBox>()
                .Where(c => (AutomationId(c) ?? "").StartsWith("Set.Fans.Role.", StringComparison.Ordinal)).ToList();
            Assert.Equal(RoleKeys.Length, roleCombos.Count);

            double prevY = double.MinValue;
            int sysRows = 0;
            for (int i = 0; i < RoleKeys.Length; i++)
            {
                var combo = LogicalById(pp, "Set.Fans.Role." + RoleKeys[i]) as ComboBox;
                Assert.NotNull(combo);
                double y = CY(combo!);
                Assert.True(y > prevY, $"role row {RoleKeys[i]} at y {y} is not below previous row at {prevY}");
                prevY = y;

                var label = Logical(pp).OfType<TextBlock>()
                    .FirstOrDefault(t => t.Text.Length > 0 && Math.Abs(CY(t) - y) <= 10 && CX(t) < CX(combo!));
                Assert.NotNull(label);
                Assert.Equal(RoleLabels[i], label!.Text);

                if (RoleLabels[i].StartsWith("SYS #", StringComparison.Ordinal))
                {
                    sysRows++;
                    int n = int.Parse(RoleLabels[i].Substring(5));
                    var tip = Convert.ToString(ToolTipService.GetToolTip(label) ?? ToolTipService.GetToolTip(combo!));
                    Assert.Equal("Větrák skříně " + n, tip);
                }

                if (i == 0)
                {
                    Assert.True(combo!.Items.Count > 0, "role combo has no items");
                    Assert.Equal("Nepřiřazeno", ItemText(combo.Items[0]));
                }
            }
            Assert.True(sysRows >= 2, $"expected at least 2 SYS rows, found {sysRows}");

            Assert.False(Logical(pp).OfType<TextBlock>().Any(t => t.Text == "GPU ventilátor"), "GPU row present in fan popup");
            Assert.DoesNotContain(roleCombos, c => (AutomationId(c) ?? "").Contains(".gpu", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public void S26_Popup_VerticallyCentredOnButton_AndFullyInsideWindow()
    {
        WithPage(SeededStore(), p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);
            Assert.True(pp!.IsOpen, "Set.Fans.Popup is not open");
            var child = pp.Child as FrameworkElement;
            Assert.NotNull(child);
            Assert.True(child!.ActualHeight > 0, "popup child has no height");

            var btn = LogicalById(p.Window, "Set.Fans.Open") as FrameworkElement;
            Assert.NotNull(btn);

            double top = child.PointToScreen(new Point(0, 0)).Y;
            double bottom = top + child.ActualHeight;
            double left = child.PointToScreen(new Point(0, 0)).X;
            double right = left + child.ActualWidth;
            double winTop = p.Window.PointToScreen(new Point(0, 0)).Y;
            double winBottom = winTop + p.Window.ActualHeight;
            double winLeft = p.Window.PointToScreen(new Point(0, 0)).X;
            double winRight = winLeft + p.Window.ActualWidth;

            Assert.True(top >= winTop - Tol && bottom <= winBottom + Tol,
                $"popup vertical extent {top}..{bottom} is outside window {winTop}..{winBottom}");
            Assert.True(left >= winLeft - Tol && right <= winRight + Tol,
                $"popup horizontal extent {left}..{right} is outside window {winLeft}..{winRight}");

            bool clamped = top <= winTop + Tol || bottom >= winBottom - Tol;
            if (!clamped)
                AssertNear(CY(btn!), child.PointToScreen(new Point(0, child.ActualHeight / 2)).Y, 2,
                    "popup vertical centre vs Set.Fans.Open centre");
        });
    }

    [Fact]
    public void S26_AssignSensorToCpuFan_MakesSys1Unassigned_AndPersistsOnSave()
    {
        var store = SeededStore();
        WithPage(store, p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);

            var cpu = LogicalById(pp!, "Set.Fans.Role.cpu.fan") as ComboBox;
            var sys1 = LogicalById(pp!, "Set.Fans.Role.fan.case1") as ComboBox;
            Assert.NotNull(cpu);
            Assert.NotNull(sys1);
            Assert.Equal(FanSensorIds[2], ItemKey(sys1!.SelectedItem)); // precondition: SYS #1 holds sensor 3

            var target = cpu!.Items.Cast<object>().FirstOrDefault(i => ItemKey(i) == FanSensorIds[2]);
            Assert.NotNull(target);
            cpu.SelectedItem = target;

            Assert.Equal("Nepřiřazeno", ItemText(sys1!.SelectedItem)); // unique: SYS #1 lost sensor 3
            Assert.Equal(FanSensorIds[2], ItemKey(cpu.SelectedItem));

            p.Settings.SaveCommand.Execute(null);
            Assert.Equal(FanSensorIds[2], store.Read("telemetry.sensor.cpuFan"));
            Assert.NotEqual(FanSensorIds[2], store.Read("telemetry.sensor.caseFan1"));
        });
    }

    [Fact]
    public void S26_SettingsPage_1140x800_NoVisibleVerticalScrollBar_KeyWarningClearOfButtons_LeftColumnInside()
    {
        WithPage(SeededStore(), p =>
        {
            var scroll = Logical(p.Window).OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "PageScroll");
            Assert.NotNull(scroll);
            Assert.NotEqual(Visibility.Visible, scroll!.ComputedVerticalScrollBarVisibility);

            Assert.DoesNotContain(Logical(p.Window).OfType<TextBlock>(), t => t.Text == p.Loc.Get("set.restartnote"));
            var note = Logical(p.Window).OfType<TextBlock>().FirstOrDefault(t => t.Name == "CityNoKey");
            Assert.NotNull(note);
            Assert.True(note!.IsVisible, "key warning must show without a stored key");
            var noteRect = BoxOf(note!, p.Window);
            foreach (var id in new[] { "Set.DownloadLog" })
            {
                var b = LogicalById(p.Window, id) as FrameworkElement;
                Assert.NotNull(b);
                var r = BoxOf(b!, p.Window);
                bool overlap = noteRect.Left < r.Right && r.Left < noteRect.Right && noteRect.Top < r.Bottom && r.Top < noteRect.Bottom;
                Assert.False(overlap, $"key warning {noteRect} overlaps {id} {r}");
            }

            var netcard = LogicalById(p.Window, "Set.Sensors.Netcard") as FrameworkElement;
            Assert.NotNull(netcard);
            var canvas = netcard!.Parent as Canvas;
            Assert.NotNull(canvas);
            int checkedLeft = 0;
            foreach (var el in canvas!.Children.OfType<FrameworkElement>()
                         .Where(e => e is not System.Windows.Shapes.Rectangle && e.Visibility == Visibility.Visible && Left(e) < LeftColumnMaxX))
            {
                checkedLeft++;
                double bottom = BoxOf(el, p.Window).Bottom;
                Assert.True(bottom <= WinH, $"left control {el.GetType().Name} bottom {bottom} > {WinH}");
            }
            Assert.True(checkedLeft > 0, "no left-column controls measured");
        });
    }

    [Fact]
    public void S26_LegacyStoredValueShowsUnassigned_NoStaleItemAppended()
    {
        var store = new FakeAppSettingsStore();
        store.Write("telemetry.sensor.cpuFan", "cpu.fan");
        store.Write("telemetry.sensor.pump", "fan.pump");
        store.Write("telemetry.sensor.caseFan1", "fan.case1");
        store.Write("telemetry.sensor.caseFan2", "fan.case2");
        WithPage(store, p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);

            var cpu = LogicalById(pp!, "Set.Fans.Role.cpu.fan") as ComboBox;
            var sys1 = LogicalById(pp!, "Set.Fans.Role.fan.case1") as ComboBox;
            Assert.NotNull(cpu);
            Assert.NotNull(sys1);

            // Legacy value "cpu.fan" is not in FanSensorIds -> must show as Unassigned
            Assert.Equal("Nepřiřazeno", ItemText(cpu!.SelectedItem));
            // Legacy value "fan.case1" is not in FanSensorIds -> must show as Unassigned
            Assert.Equal("Nepřiřazeno", ItemText(sys1!.SelectedItem));

            // No stale items appended: combo items = "none" + FanSensorIds only
            var itemKeys = cpu!.Items.Cast<object>().Select(i => ItemKey(i)).Where(k => k != null).ToList();
            Assert.Equal(new[] { "none" }.Concat(FanSensorIds).ToArray(), itemKeys);
        });
    }

    [Fact]
    public void S26_AutoRowDoesNotShowRawRoleKey_ShowsResolvedSensor()
    {
        var store = new FakeAppSettingsStore();
        // Store "auto" for cpu.fan; the provider resolves it to the first "CPU" sensor (T268: display the resolved sensor).
        store.Write("telemetry.sensor.cpuFan", "auto");
        store.Write("telemetry.sensor.pump", FanSensorIds[0]);
        WithPage(store, p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);

            var cpu = LogicalById(pp!, "Set.Fans.Role.cpu.fan") as ComboBox;
            Assert.NotNull(cpu);
            // "CPU Fan" matches the "CPU" rule -> sensor 0, never the raw key "cpu.fan"
            Assert.Equal(FanSensorIds[0], ItemKey(cpu!.SelectedItem));
            Assert.Equal("CPU Fan", ItemText(cpu.SelectedItem));
        });
    }

    [Fact]
    public void S26_PopupItemsShowFanNames_NotIds()
    {
        WithPage(SeededStore(), p =>
        {
            OpenPopup(p);
            var pp = PopupOf(p);
            Assert.NotNull(pp);

            var cpu = LogicalById(pp!, "Set.Fans.Role.cpu.fan") as ComboBox;
            Assert.NotNull(cpu);

            // All items (except "none") should show the name from FanSensorNames, not the id
            foreach (var item in cpu!.Items.Cast<object>().Where(i => ItemKey(i) != "none"))
            {
                var key = ItemKey(item)!;
                var idx = Array.IndexOf(FanSensorIds, key);
                Assert.True(idx >= 0, $"item key {key} not found in FanSensorIds");
                Assert.Equal(FanSensorNames[idx], ItemText(item));
            }
        });
    }

    // ---------- fixtures and helpers ----------

    private sealed class FanSensors : ISensorOptionsSource
    {
        private readonly string[] _ids;
        private readonly string[] _names;

        public FanSensors(string[] ids, string[] names) { _ids = ids; _names = names; }

        public IReadOnlyList<string> Entries(string controlId) =>
            controlId == "Set.Fans.Names" ? _names : _ids;
    }

    // T268 edge case 6: no fans detected.
    private sealed class NoFanSensors : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => Array.Empty<string>();
    }

    // ---------- T269: IFanRpmSource seam (live rpm for the popup item text, no UI change in this ticket) ----------

    // rpm per sensor = 1000 + i (same pattern as FakeFanSensors.Seed, tests:77).
    private sealed class RpmSource : IFanRpmSource
    {
        private readonly Dictionary<string, int?> _rpm = new();
        public RpmSource(FanStatus? status = FanStatus.Ok)
        {
            Status = status;
            for (var i = 0; i < FanSensorIds.Length; i++) _rpm[FanSensorIds[i]] = 1000 + i;
        }
        public FanStatus? Status { get; }
        public int? Rpm(string sensorId) => _rpm.TryGetValue(sensorId, out var v) ? v : null;
    }

    private sealed class LegacyRpmSource : IFanRpmSource
    {
        public FanStatus? Status => null; // legacy seam: no status provider wired
        public int? Rpm(string sensorId) => null;
    }

    [Fact]
    public void T269_FanRpmSource_ReturnsSeededRpmAndStatus()
    {
        var seam = new RpmSource();
        Assert.Equal(1000, seam.Rpm(FanSensorIds[0]));
        Assert.Equal(1004, seam.Rpm(FanSensorIds[4]));
        Assert.Equal(FanStatus.Ok, seam.Status);
    }

    [Fact]
    public void T269_FanRpmSource_MissingSensor_NullRpm_NotCrash()
    {
        var seam = new RpmSource();
        Assert.Null(seam.Rpm("/unknown"));
        Assert.Null(seam.Rpm(""));
    }

    [Fact]
    public void T269_FanRpmSource_StatusNull_LegacySeam()
    {
        IFanRpmSource seam = new LegacyRpmSource();
        Assert.Null(seam.Status);
        Assert.Null(seam.Rpm(FanSensorIds[0]));
    }

    [Fact]
    public void T269_FanRpmSource_StatusRoundTrips_NonOkStatus()
    {
        Assert.Equal(FanStatus.Declined, new RpmSource(FanStatus.Declined).Status);
    }

    private sealed record Page(UiSession Ui, Window Window, SettingsViewModel Settings, OpenTurzx.Core.Localization.LocalizationService Loc);

    private static FakeAppSettingsStore SeededStore()
    {
        var s = new FakeAppSettingsStore();
        s.Write("telemetry.sensor.cpuFan", FanSensorIds[0]);
        s.Write("telemetry.sensor.pump", FanSensorIds[1]);
        s.Write("telemetry.sensor.caseFan1", FanSensorIds[2]);
        s.Write("telemetry.sensor.caseFan2", FanSensorIds[3]);
        return s;
    }

    private static void WithPage(FakeAppSettingsStore store, Action<Page> body, ISensorOptionsSource? sensors = null)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = Lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, sensors ?? new FanSensors(FanSensorIds, FanSensorNames));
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

    private static void OpenPopup(Page p)
    {
        UiNavigation.InvokeControl(p.Ui, p.Window, "Set.Fans.Open");
        p.Window.UpdateLayout();
        p.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static Popup? PopupOf(Page p) =>
        Logical(p.Window).OfType<Popup>().FirstOrDefault(x => AutomationId(x) == "Set.Fans.Popup");

    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Logical(c)) yield return x;
    }

    private static FrameworkElement? LogicalById(DependencyObject root, string id) =>
        Logical(root).OfType<FrameworkElement>().FirstOrDefault(e => AutomationId(e) == id);

    private static string? AutomationId(DependencyObject e) => System.Windows.Automation.AutomationProperties.GetAutomationId(e);

    private static double CY(FrameworkElement e) => e.PointToScreen(new Point(0, e.ActualHeight / 2)).Y;

    private static double CX(FrameworkElement e) => e.PointToScreen(new Point(0, 0)).X;

    private static Rect BoxOf(FrameworkElement e, Window w)
    {
        var p = e.TransformToAncestor(w).Transform(new Point(0, 0));
        return new Rect(p.X, p.Y, e.ActualWidth, e.ActualHeight);
    }

    private static double Left(UIElement e) { double v = Canvas.GetLeft(e); return double.IsNaN(v) ? 0 : v; }

    private static string? ItemKey(object? o) => (o as FrameworkElement)?.Tag as string;

    private static string ItemText(object? o) => o is ComboBoxItem c ? c.Content?.ToString() ?? "" : o?.ToString() ?? "";

    private static void AssertNear(double expected, double actual, double tol, string what) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"{what}: expected {expected:0.##}, actual {actual:0.##}");
}
