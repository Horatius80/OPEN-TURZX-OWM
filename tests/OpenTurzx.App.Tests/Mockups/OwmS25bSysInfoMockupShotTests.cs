// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// S25b SysInfo redesign mockup: option A (bar under row) vs B (bar inline), light+dark, 2x2 sheet (A light, A dark / B light, B dark).
// On demand only. Product XAML untouched: the real window is rendered and the SysInfo page content is replaced by the mockup grid.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS25bSysInfoMockupShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;

    [Fact]
    public void Render_Owm_S25b_SysInfo_AB_LightDark()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, "sysinfo-AB.png");
        var shots = new[] { Render(ThemeMode.Light, false), Render(ThemeMode.Dark, false), Render(ThemeMode.Light, true), Render(ThemeMode.Dark, true) };
        var w = shots[0].PixelWidth; var h = shots[0].PixelHeight;
        var sheet = new RenderTargetBitmap(w * 2, h * 2, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (var i = 0; i < 4; i++) dc.DrawImage(shots[i], new Rect((i % 2) * w, (i / 2) * h, w, h));
        sheet.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(sheet));
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.Equal(2280, sheet.PixelWidth);
        Assert.Equal(1600, sheet.PixelHeight);
        Assert.True(new FileInfo(path).Length > 0, "Sheet PNG must be written and non-empty.");
    }

    private static BitmapSource Render(ThemeMode mode, bool inline)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var storage = new DeviceStorage((long)(66.43 * Mb), (long)(29.72 * Mb), 0, 0, "chs_88inch.dev1_rom1.90");
        var devices = new FakeDeviceSource(new[] { new DeviceInfo(DeviceId, "88inch", DeviceConnectionState.Connected, 0, storage) });
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("88inch", 10, false, 5, 0, 0, 0, 0, "1.2_ENGv309", Array.Empty<ScheduleRowDto>()));
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("1.2_ENGv309"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var win = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            w.AttachInfo(new EmptySource(), new NoTick());
            return w;
        });
        UiNavigation.InvokeControl(ui, win, "Nav.SysInfo");
        ui.Invoke(() => { Pump(win); return true; });
        ui.Invoke(() =>
        {
            var page = Walk(win).OfType<UserControl>().FirstOrDefault(e =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SysInfo.Page");
            Assert.True(page is not null && page.IsVisible, "SysInfo.Page must be visible before the mockup is injected.");
            page!.Content = new Mock(page, inline).Build();
            Pump(win);
            return true;
        });
        return ui.Invoke(() =>
        {
            Pump(win);
            var root = (FrameworkElement)win.Content;
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            bmp.Freeze();
            return (BitmapSource)bmp;
        });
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

    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    private sealed class EmptySource : IInfoTelemetrySource
    {
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        public IReadOnlyList<string> FixedDrives { get; } = new List<string>();
        public object? Get(string key, string sub = "") => null;
        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    // Value column = number right-aligned in NumW + unit left-aligned in UnitW, identical widths in every row, so digits and units line up.
    private sealed class Mock
    {
        private const double NumW = 46, UnitW = 36, LabW = 92;
        private readonly FrameworkElement _r;
        private readonly bool _inline;
        private Brush _bar = Brushes.Gray;
        public Mock(FrameworkElement r, bool inline) { _r = r; _inline = inline; }
        private Brush B(string k) => (Brush)_r.FindResource(k);
        private FontFamily F(string k) => (FontFamily)_r.FindResource(k);

        public UIElement Build()
        {
            var g = new Grid { Margin = new Thickness(30, 40, 30, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var l = new StackPanel(); var r = new StackPanel();
            Grid.SetColumn(r, 2);
            g.Children.Add(l); g.Children.Add(r);

            l.Children.Add(Card("CPU", "BarCpu", c =>
            {
                c.Add(Name("AMD Ryzen 9 9950X 16-Core Processor"));
                c.Add(Metric("ZATÍŽENÍ", "3", "%", 0.03));
                c.Add(Metric("TAKT", "4136", "MHz", 0.75));
                c.Add(Metric("TEPLOTA", "47", "°C", 0.47));
            }));
            l.Children.Add(Card("GPU", "BarGpu", c =>
            {
                c.Add(Name("NVIDIA GeForce RTX 4080 SUPER"));
                c.Add(Metric("ZATÍŽENÍ", "0", "%", 0));
                c.Add(Metric("TAKT", "2595", "MHz", 0.8));
                c.Add(Metric("TEPLOTA", "31", "°C", 0.31));
                c.Add(Metric("PŘÍKON", "58", "W", 0.2));
                c.Add(Metric("PAMĚŤ", "2.0", "GB", 0.125));
            }));
            l.Children.Add(Card("RAM", "BarRam", c =>
            {
                c.Add(Name("4× G.SKILL 16 GB DDR5 3600 (jmenovitě 6000)"));
                c.Add(Metric("VYUŽITO", "24.8", "GB", 0.39));
                c.Add(Metric("CELKEM", "64", "GB", -1));
            }));

            r.Children.Add(Card("ÚLOŽIŠTĚ", "BarCpu", c =>
            {
                c.Add(Disk("C: Samsung SSD 990 PRO 2TB", 61, "1.1 TB zbývá", "41"));
                c.Add(Disk("D: WD_BLACK SN850X 4000GB", 38, "2.3 TB zbývá", "39"));
                c.Add(Disk("E: Crucial MX500 500GB", 72, "138 GB zbývá", "35"));
            }));
            r.Children.Add(Card("SÍŤ", "BarGpu", c =>
            {
                c.Add(Name("Ethernet · Intel I225-V · 2.5 Gb/s"));
                c.Add(Metric("STAŽENO", "12.4", "Mb/s", 0.005));
                c.Add(Metric("ODESLÁNO", "1.8", "Mb/s", 0.001));
                c.Add(Name("Wi-Fi · Intel AX211 · 1.2 Gb/s"));
                c.Add(Metric("STAŽENO", "0.0", "Mb/s", 0));
            }));
            r.Children.Add(Card("VENTILÁTORY", "BarRam", c =>
            {
                c.Add(Metric("CPU FAN", "1180", "RPM", 0.39));
                c.Add(Metric("PUMPA", "2650", "RPM", 0.66));
                c.Add(Metric("CASE 1", "820", "RPM", 0.34));
                c.Add(Metric("CASE 2", "815", "RPM", 0.34));
            }));
            return g;
        }

        private Border Card(string title, string bar, Action<List<UIElement>> fill)
        {
            _bar = B("Info." + bar);
            var items = new List<UIElement>();
            fill(items);
            var body = new StackPanel { Margin = new Thickness(18, 8, 18, 8) };
            foreach (var i in items) body.Children.Add(i);
            var strip = new Border
            {
                Background = B("Info.HdrSys"), CornerRadius = new CornerRadius(10, 10, 0, 0), Height = 34, Padding = new Thickness(18, 0, 18, 0),
                Child = new TextBlock { Text = title, FontFamily = F("TitleFont"), FontSize = 16, Foreground = B("Info.OnHueText"), VerticalAlignment = VerticalAlignment.Center }
            };
            var sp = new StackPanel(); sp.Children.Add(strip); sp.Children.Add(body);
            return new Border { Background = B("Info.Body"), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 10), Child = sp };
        }

        private UIElement Name(string s) => new TextBlock
        {
            Text = s, FontFamily = F("BodyFontRegular"), FontSize = 15, Foreground = B("Info.Text"),
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 3)
        };

        private TextBlock T(string s, bool regular, HorizontalAlignment ha) => new TextBlock
        {
            Text = s, FontFamily = F(regular ? "BodyFontRegular" : "BodyFont"), FontSize = 15,
            Foreground = B("Info.Text"), HorizontalAlignment = ha, VerticalAlignment = VerticalAlignment.Center
        };

        private Border Bar(double frac, double h)
        {
            frac = Math.Clamp(frac, 0, 1);
            var track = new Border { Background = B("Info.Track"), CornerRadius = new CornerRadius(h / 2), Height = h, VerticalAlignment = VerticalAlignment.Center };
            var fill = new Grid();
            fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(frac, GridUnitType.Star) });
            fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - frac, GridUnitType.Star) });
            fill.Children.Add(new Border { Background = _bar, CornerRadius = new CornerRadius(h / 2) });
            track.Child = fill;
            return track;
        }

        private static void Place(UIElement e, Grid g, int row, int col, int span = 1)
        {
            Grid.SetRow(e, row); Grid.SetColumn(e, col); Grid.SetColumnSpan(e, span); g.Children.Add(e);
        }

        private void Value(Grid g, int row, int col, string num, string unit, bool regularNum = true)
        {
            Place(T(num, regularNum, HorizontalAlignment.Right), g, row, col);
            var u = T(unit, false, HorizontalAlignment.Left); u.Margin = new Thickness(5, 0, 0, 0);
            Place(u, g, row, col + 1);
        }

        // 4 columns: label | flex | number | unit.
        private static Grid Cols(double labW)
        {
            var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = labW > 0 ? new GridLength(labW) : GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NumW) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(UnitW) });
            return g;
        }

        private UIElement Metric(string label, string num, string unit, double frac)
        {
            var g = Cols(LabW);
            if (_inline)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
                Place(T(label, false, HorizontalAlignment.Left), g, 0, 0);
                if (frac >= 0) { var b = Bar(frac, 8); b.Margin = new Thickness(4, 0, 12, 0); Place(b, g, 0, 1); }
            }
            else
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(frac >= 0 ? 8 : 0) });
                Place(T(label, false, HorizontalAlignment.Left), g, 0, 0, 2);
                if (frac >= 0) Place(Bar(frac, 4), g, 1, 0, 4);
            }
            Value(g, 0, 2, num, unit);
            return g;
        }

        // Disk block (Gadgets-like): name + % first line, free space + temperature second line; bar under (A) or between name and % (B).
        private UIElement Disk(string name, int pct, string free, string temp)
        {
            var g = Cols(_inline ? 170 : 0);
            g.Margin = new Thickness(0, 3, 0, 4);
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            var nm = T(name, true, HorizontalAlignment.Left); nm.TextTrimming = TextTrimming.CharacterEllipsis;
            Place(nm, g, 0, 0, _inline ? 1 : 2);
            Value(g, 0, 2, pct.ToString(), "%");
            var row2 = 1;
            if (_inline)
            {
                var b = Bar(pct / 100.0, 8); b.Margin = new Thickness(6, 0, 12, 0); Place(b, g, 0, 1);
            }
            else
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
                Place(Bar(pct / 100.0, 4), g, 1, 0, 4);
                row2 = 2;
            }
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            Place(T(free, false, HorizontalAlignment.Left), g, row2, 0, 2);
            Value(g, row2, 2, temp, "°C");
            return g;
        }
    }
}
