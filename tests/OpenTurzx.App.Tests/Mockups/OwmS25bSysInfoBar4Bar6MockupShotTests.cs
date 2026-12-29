// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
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

// S25b mockup ONLY: real SysInfo page with temporary visual-tree overrides (order, Info.* colours, bar height).
// 2x2 sheet: row 1 bar 4 (pitch 30), row 2 bar 6 (pitch 32); left light, right dark. On demand only.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS25bSysInfoBar4Bar6MockupShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;

    [Fact]
    public void Render_Owm_S25b_SysInfo_Bar4_vs_Bar6()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, "sysinfo-bar4-vs-bar6.png");
        var metrics = new List<string>();
        var cells = new[]
        {
            (4, ThemeMode.Light), (4, ThemeMode.Dark), (6, ThemeMode.Light), (6, ThemeMode.Dark),
        };
        var shots = cells.Select(c => Render(c.Item2, c.Item1, metrics)).ToArray();
        var w = shots[0].PixelWidth;
        var h = shots[0].PixelHeight;
        var sheet = new RenderTargetBitmap(w * 2, h * 2, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            for (var i = 0; i < 4; i++)
            {
                var x = (i % 2) * w;
                var y = (i / 2) * h;
                dc.DrawImage(shots[i], new Rect(x, y, w, h));
                var label = $"bar {cells[i].Item1} - {(cells[i].Item2 == ThemeMode.Light ? "light" : "dark")}";
                var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 14, Brushes.White, 1.0);
                dc.DrawRectangle(Brushes.Black, null, new Rect(x + 6, y + 6, ft.Width + 12, ft.Height + 6));
                dc.DrawText(ft, new Point(x + 12, y + 9));
            }
        }
        sheet.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(sheet));
        using (var fs = File.Create(path)) enc.Save(fs);
        File.WriteAllLines(Path.Combine(dir!, "sysinfo-bar4-vs-bar6.metrics.txt"), metrics);
        Assert.Equal(2280, sheet.PixelWidth);
        Assert.Equal(1600, sheet.PixelHeight);
        Assert.Equal(4, metrics.Count);
        Assert.True(new FileInfo(path).Length > 0, "Sheet PNG must be written and non-empty.");
    }

    private static readonly string[] Order =
    {
        "SysInfo.Card.Cpu", "SysInfo.Card.Gpu", "SysInfo.Card.Ram",
        "SysInfo.Card.Storage", "SysInfo.Card.Net", "SysInfo.Card.Fans",
    };

    private static string ColourKey(string id) => id switch
    {
        "SysInfo.Card.Cpu" => "Info.HdrCpu",
        "SysInfo.Card.Gpu" => "Info.HdrGpu",
        "SysInfo.Card.Ram" => "Info.HdrRam",
        _ => "Info.HdrSys",
    };

    private static BitmapSource Render(ThemeMode mode, int barHeight, List<string> metrics)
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
            w.AttachInfo(new SampleSysInfoSource(), new NoTick());
            return w;
        });
        UiNavigation.InvokeControl(ui, win, "Nav.SysInfo");
        ui.Invoke(() => { Pump(win); return true; });
        return ui.Invoke(() =>
        {
            var all = Walk(win).ToList();
            var page = all.OfType<FrameworkElement>().First(e =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SysInfo.Page");
            Assert.True(page.IsVisible, "SysInfo.Page must be visible before the shot is taken.");
            var left = (StackPanel)all.OfType<FrameworkElement>().First(e => e.Name == "LeftColumn");
            var right = (StackPanel)all.OfType<FrameworkElement>().First(e => e.Name == "RightColumn");
            var cards = Order.ToDictionary(id => id, id => all.OfType<Border>().FirstOrDefault(b =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id));
            left.Children.Clear();
            right.Children.Clear();
            for (var i = 0; i < Order.Length; i++)
            {
                var card = cards[Order[i]];
                if (card is null) continue;
                var col = i < 3 ? left : right;
                var first = i % 3 == 0;
                card.Margin = new Thickness(0, first ? 0 : 10, 0, 0);
                col.Children.Add(card);
                var key = ColourKey(Order[i]);
                var stack = (StackPanel)card.Child;
                ((Border)stack.Children[0]).SetResourceReference(Border.BackgroundProperty, key);
                foreach (var fill in Walk(card).OfType<Border>().Where(b => Equals(b.Tag, "BarFill")))
                    fill.SetResourceReference(Border.BackgroundProperty, key);
                foreach (var bar in Walk(card).OfType<Border>().Where(b => Equals(b.Tag, "Bar")))
                    bar.Height = barHeight;
            }

            Pump(win);
            var root = (FrameworkElement)win.Content;
            var sv = all.OfType<ScrollViewer>().First(s => s.Content is Grid g && g.Children.Contains(left));
            var fans = cards["SysInfo.Card.Fans"]!;
            var rowsPanel = (StackPanel)((StackPanel)fans.Child).Children[1];
            var last = (FrameworkElement)rowsPanel.Children[rowsPanel.Children.Count - 1];
            var bottom = last.TranslatePoint(new Point(0, last.ActualHeight), root).Y;
            var cardBottom = fans.TranslatePoint(new Point(0, fans.ActualHeight), root).Y;
            metrics.Add($"bar{barHeight} {mode}: lastFansRowBottomY={bottom:0.#} fansCardBottomY={cardBottom:0.#} rootH={root.ActualHeight:0} viewportH={sv.ViewportHeight:0} extentH={sv.ExtentHeight:0} vScroll={sv.ComputedVerticalScrollBarVisibility}");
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

    // Realistic sample telemetry: Ryzen 9 9950X, RTX 4080 SUPER 16 GB, 4x 16 GB DDR5, 3 disks, 2 NICs.
    private sealed class SampleSysInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new() { "C", "D", "E" };
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public SampleSysInfoSource()
        {
            Set("cpu.model.full", "AMD Ryzen 9 9950X 16-Core Processor");
            Set("cpu.model", "Ryzen 9 9950X");
            Set("cpu.load", 3);
            Set("cpu.clock", 4136);
            Set("cpu.temp", 47);

            Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
            Set("gpu.load", 0);
            Set("gpu.clock", 2595);
            Set("gpu.temp", 31);
            Set("gpu.power", 58);
            Set("gpu.mem.used", 2048);
            Set("gpu.mem.free", 6144);

            Set("ram.total.gb", 64);
            Set("ram.used.gb", 24.8);
            Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");

            Set("disk.info", "Samsung SSD 990 PRO 2TB|NVMe|2000398934016|1", "C");
            Set("disk.info", "WD_BLACK SN850X 4000GB|NVMe|4000787030016|2", "D");
            Set("disk.info", "Crucial MX500 500GB|SATA|536870912000|3", "E");
            Set("disk.volume.used", 61, "C");
            Set("disk.volume.used", 38, "D");
            Set("disk.volume.used", 72, "E");
            Set("disk.temp", 41, "1");
            Set("disk.temp", 39, "2");
            Set("disk.temp", 35, "3");

            Set("net.down", 5120);
            Set("net.up", 640);
            Set("net.down", 4800, "Ethernet");
            Set("net.up", 520, "Ethernet");
            Set("net.down", 320, "Wi-Fi");
            Set("net.up", 120, "Wi-Fi");
            Set("cpu.fan", 1450);
            Set("gpu.fan", 1120);
            Set("fan.pump", 2650);
            Set("fan.case1", 980);
            Set("fan.case2", 1010);
            Set("net.adapters",
                "Ethernet|Intel(R) Ethernet Controller I225-V|2500000000\n" +
                "Wi-Fi|Intel(R) Wi-Fi 6E AX211 160MHz|1200000000");
        }

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }
}
