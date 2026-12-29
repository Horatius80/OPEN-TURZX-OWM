// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// T1052 (user 2026-12-26, picture placementK2): font weight slider in Settings, 1140x800 window.
[Collection("Views")]
public class FontWeightSliderTests
{
    private const string Id = "Set.General.FontWeight";
    private const string Key = "ui.fontWeight";

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Geometry_AndColours_InAllFourSteps(ThemeMode mode)
    {
        WithPage(p =>
        {
            var s = Slider(p);
            Assert.Equal((1d, 4d, 1d, true, true), (s.Minimum, s.Maximum, s.TickFrequency, s.IsSnapToTickEnabled, s.IsMoveToPointEnabled));
            Assert.Equal(2d, s.Value);
            Assert.True(s.ActualHeight >= 24, $"hit target {s.ActualHeight}");
            var fill = Colour(p, "S18.Br.BtnFill");
            var off = Colour(p, "S18.Br.BtnOffFill");
            var page = Colour(p, "Info.Page");
            var lefts = new double[] { 942, 993, 1045, 1096 };
            for (var step = 1; step <= 4; step++)
            {
                s.Value = step;
                p.Window.UpdateLayout();
                var thumb = Part(p, "ThumbRect");
                Assert.Equal(new Rect(lefts[step - 1], 661, 19, 13), BoxOf(thumb, p.Window));
                Assert.Equal(fill, ((SolidColorBrush)((Rectangle)thumb).Fill).Color);
                Assert.Equal((0d, 0d), (((Rectangle)thumb).RadiusX, ((Rectangle)thumb).RadiusY));
                for (var i = 1; i <= 4; i++)
                {
                    var box = (Rectangle)Part(p, "Box" + i);
                    Assert.Equal(new Rect(lefts[i - 1], 661, 19, 13), BoxOf(box, p.Window));
                    Assert.Equal(1d, box.StrokeThickness);
                    Assert.Equal(page, ((SolidColorBrush)box.Fill).Color);
                    Assert.Equal(i <= step ? fill : off, ((SolidColorBrush)box.Stroke).Color);
                }

                // Rendered pixels: track colours between the boxes, box inside stays page coloured.
                var pixels = Render(p.Window);
                foreach (var x in new[] { 977, 1028, 1080 })
                {
                    var expected = x < lefts[step - 1] ? fill : off;
                    Assert.Equal(expected, pixels(x, 666));
                    Assert.Equal(expected, pixels(x, 667));
                }

                for (var i = 0; i < 4; i++)
                {
                    Assert.Equal(i == step - 1 ? fill : page, pixels((int)lefts[i] + 4, 666));
                }
            }

            var track = BoxOf(Part(p, "TrackOff"), p.Window);
            Assert.Equal(new Rect(942, 666, 173, 2), track);
        }, mode: mode);
    }

    [Fact]
    public void Keys_ReachAllSteps_PendingUntilSave_NothingQueuedByInit()
    {
        var store = new FakeAppSettingsStore();
        store.Write(Key, "3");
        WithPage(p =>
        {
            var s = Slider(p);
            Assert.Equal(3d, s.Value);
            Assert.Equal("3", p.Settings.GetValue(Id));
            Assert.True(s.Focusable);
            Assert.NotNull(s.FocusVisualStyle);
            void Press(System.Windows.Input.Key key) => s.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(s)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
            foreach (var (key, step) in new[] { (System.Windows.Input.Key.Home, 1), (System.Windows.Input.Key.Right, 2), (System.Windows.Input.Key.Up, 3),
                (System.Windows.Input.Key.End, 4), (System.Windows.Input.Key.Left, 3), (System.Windows.Input.Key.Down, 2) })
            {
                Press(key);
                Assert.Equal(step, s.Value);
                Assert.Equal(step.ToString(), p.Settings.GetValue(Id));
                Assert.Equal(p.Loc.Get("set.general.fontweight." + step), Name(p).Text);
            }

            s.Value = 4;
            Assert.Equal("3", store.Read(Key));
            p.Settings.SaveCommand.Execute(null);
            Assert.Equal("4", store.Read(Key));
            // Track click: the point under every box belongs to the slider (IsMoveToPoint moves to that step).
            foreach (var x in new[] { 951, 1002, 1054, 1105, 977 })
            {
                foreach (var y in new[] { 656, 667, 678 })
                {
                    var hit = p.Window.InputHitTest(new Point(x, y)) as DependencyObject;
                    while (hit is not null && !ReferenceEquals(hit, s)) hit = VisualTreeHelper.GetParent(hit);
                    Assert.True(hit is not null, $"point {x},{y} misses the slider");
                }
            }
        }, store: store);
    }

    [Theory]
    [InlineData("cs", true)]
    [InlineData("sk", true)]
    [InlineData("en", true)]
    [InlineData("de", true)]
    [InlineData("fr", true)]
    [InlineData("hu", true)]
    [InlineData("ja", false)]
    [InlineData("ko", false)]
    [InlineData("zh-Hans", false)]
    [InlineData("zh-Hant", false)]
    public void Language_EnabledState_Tooltip_Names_Centres(string lang, bool enabled)
    {
        var store = new FakeAppSettingsStore();
        store.Write(Key, "4");
        WithPage(p =>
        {
            var s = Slider(p);
            var block = Named(p, "FontWeightBlock");
            AssertState(p, lang, enabled, enabled ? 4 : 2);
            var tip = p.Loc.Get("set.general.fontweight.tooltip");
            Assert.False(string.IsNullOrWhiteSpace(tip));
            Assert.Equal(tip, Convert.ToString(block.ToolTip));
            Assert.True(ToolTipService.GetShowOnDisabled(block));
            Assert.Equal(tip, AutomationProperties.GetHelpText(s));
            Assert.Equal(p.Loc.Get("set.general.fontweight.label"), AutomationProperties.GetName(s));
            Assert.NotNull(((Panel)block).Background);
            Assert.Equal("4", p.Settings.GetValue(Id));

            var label = (TextBlock)Named(p, "FontWeightLabel");
            for (var step = 1; step <= (enabled ? 4 : 1); step++)
            {
                if (enabled) s.Value = step;
                p.Window.UpdateLayout();
                foreach (var t in new[] { label, Name(p) })
                {
                    var box = BoxOf(t, p.Window);
                    var (left, width) = InkX(t);
                    AssertNear(1028.5, box.Left + left + (width / 2), 1, $"{lang} step {step} centre of '{t.Text}'");
                }
            }
        }, lang: lang, store: store);
    }

    [Fact]
    public void LiveLanguageChange_DimsAndRestoresStoredStep()
    {
        var store = new FakeAppSettingsStore();
        store.Write(Key, "4");
        WithPage(p =>
        {
            var main = (MainWindow)p.Window;
            foreach (var (lang, enabled) in new[] { ("ja", false), ("de", true), ("zh-Hant", false), ("cs", true) })
            {
                var loc = Loc(lang);
                main.ApplyLanguage(loc);
                p.Window.UpdateLayout();
                AssertState(p with { Loc = loc }, lang, enabled, enabled ? 4 : 2);

                Assert.Equal("4", p.Settings.GetValue(Id));
            }
        }, store: store);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Vertical_AlignedWithThemeRows(ThemeMode mode)
    {
        WithPage(p =>
        {
            var name = Name(p);
            var label = (TextBlock)Named(p, "FontWeightLabel");
            var system = Visuals(ById(p.Window, "Set.General.Theme.System")).OfType<TextBlock>().First();
            var nameBase = BoxOf(name, p.Window).Top + name.BaselineOffset;
            AssertNear(BoxOf(system, p.Window).Top + system.BaselineOffset, nameBase, 0.5, "step name baseline vs Systémový");
            // Visible gaps as in picture K2 (ink rows, descenders included): title, thumb/boxes, step name.
            var pixels = Render(p.Window);
            var page = Colour(p, "Info.Page");
            var runs = new List<(int Top, int Bottom)>();
            for (var y = 625; y < 705; y++)
            {
                if (Enumerable.Range(942, 173).All(x => Distance(pixels(x, y), page) < 40)) continue;
                if (runs.Count > 0 && runs[^1].Bottom == y - 1) runs[^1] = (runs[^1].Top, y);
                else runs.Add((y, y));
            }

            Assert.Equal(3, runs.Count);
            Assert.Equal((661, 673), runs[1]);
            AssertNear(638, runs[0].Top, 1, "title ink top (picture K2)");
            AssertNear(runs[1].Top - runs[0].Bottom - 1, runs[2].Top - runs[1].Bottom - 1, 1, "title/slider and slider/name gaps");
            // Animace v aplikaci (T962) takes the Světlý row: the title stays clear of it.
            var light = BoxOf(ById(p.Window, "Set.General.Theme.Light"), p.Window);
            var labelBase = BoxOf(label, p.Window).Top + label.BaselineOffset;
            Assert.True(labelBase - (Caps(label) * label.FontSize) - 3 >= light.Bottom - 6, $"title over the Světlý row {labelBase} {light}");
        }, mode: mode);
    }

    private static void AssertState(Page p, string lang, bool enabled, int step)
    {
        var s = Slider(p);
        var block = Named(p, "FontWeightBlock");
        Assert.True(block.IsVisible, lang);
        Assert.Equal(enabled, s.IsEnabled);
        Assert.Equal(enabled, block.IsEnabled);
        Assert.Equal(enabled ? 1d : 0.5, block.Opacity);
        Assert.Equal(step, s.Value);
        Assert.Equal(p.Loc.Get("set.general.fontweight." + step), Name(p).Text);
        Assert.Equal(p.Loc.Get("set.general.fontweight.label"), ((TextBlock)Named(p, "FontWeightLabel")).Text);
        Assert.Equal(new Rect(step == 2 ? 993 : 1096, 661, 19, 13), BoxOf(Part(p, "ThumbRect"), p.Window));
    }

    private static Slider Slider(Page p) => (Slider)ById(p.Window, Id);

    private static TextBlock Name(Page p) => (TextBlock)Named(p, "FontWeightStepName");

    private static FrameworkElement Named(Page p, string name) =>
        Logical(p.Window).OfType<FrameworkElement>().First(e => e.Name == name);

    private static FrameworkElement Part(Page p, string name) =>
        Visuals(Slider(p)).OfType<FrameworkElement>().First(e => e.Name == name);

    private static Color Colour(Page p, string key) => ((SolidColorBrush)Slider(p).FindResource(key)).Color;

    private static int Distance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static double Caps(TextBlock t) => new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch).CapsHeight;

    private static (double Left, double Width) InkX(TextBlock t)
    {
        var bounds = VisualTreeHelper.GetDrawing(t).Bounds;
        return (bounds.Left, bounds.Width);
    }

    private static Func<int, int, Color> Render(Window w)
    {
        var root = (FrameworkElement)w.Content;
        var origin = root.TransformToAncestor(w).Transform(new Point(0, 0));
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        return (x, y) =>
        {
            var px = new byte[4];
            bmp.CopyPixels(new Int32Rect(x - (int)origin.X, y - (int)origin.Y, 1, 1), px, 4, 0);
            return Color.FromArgb(px[3], px[2], px[1], px[0]);
        };
    }

    private sealed class NoFans : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => Array.Empty<string>();
    }

    private sealed record Page(Window Window, SettingsViewModel Settings, LocalizationService Loc);

    private static LocalizationService Loc(string lang)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
    }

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
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return 0; });
        ui.Invoke(() => { body(new Page(window, settings, loc)); return 0; });
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject d)
    {
        yield return d;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var c in Visuals(VisualTreeHelper.GetChild(d, i))) yield return c;
    }

    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Logical(c)) yield return x;
    }

    private static FrameworkElement ById(DependencyObject root, string id) =>
        Logical(root).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == id);

    private static Rect BoxOf(FrameworkElement e, Window w)
    {
        var p = e.TransformToAncestor(w).Transform(new Point(0, 0));
        return new Rect(p.X, p.Y, e.ActualWidth, e.ActualHeight);
    }

    private static void AssertNear(double expected, double actual, double tol, string what) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"{what}: expected {expected:0.##}, actual {actual:0.##}");
}
