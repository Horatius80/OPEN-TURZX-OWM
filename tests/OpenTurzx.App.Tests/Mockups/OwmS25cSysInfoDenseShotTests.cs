// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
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

// S25c dense fixture (5 disks, 3 adapters): light/dark side-by-side shot (1140x800, Czech), on demand only.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS25cSysInfoDenseShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;

    [Fact]
    public void Render_Owm_S25c_SysInfo_Dense_LightDark()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, "sysinfo-dense.png");
        var light = Render(ThemeMode.Light);
        var dark = Render(ThemeMode.Dark);
        Assert.Equal(light.PixelWidth, dark.PixelWidth);
        Assert.Equal(light.PixelHeight, dark.PixelHeight);
        var sbs = new RenderTargetBitmap(light.PixelWidth * 2, light.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(light, new Rect(0, 0, light.PixelWidth, light.PixelHeight));
            dc.DrawImage(dark, new Rect(light.PixelWidth, 0, dark.PixelWidth, dark.PixelHeight));
        }
        sbs.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(sbs));
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.Equal(2280, sbs.PixelWidth);
        Assert.Equal(800, sbs.PixelHeight);
        Assert.True(new FileInfo(path).Length > 0, "Side-by-side PNG must be written and non-empty.");
    }

    private static BitmapSource Render(ThemeMode mode)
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
            var page = Walk(win).OfType<FrameworkElement>().FirstOrDefault(e =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SysInfo.Page");
            Assert.True(page is not null && page.IsVisible, "SysInfo.Page must be visible before the shot is taken.");
            Console.WriteLine("S25c shot level: " + ((FrameworkElement)page!).Tag);
            File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable(EnvVar)!, "level.txt"), (string)((FrameworkElement)page!).Tag);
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

    // Realistic sample telemetry: Ryzen 9 9950X, RTX 4080 SUPER 16 GB, 4x 16 GB DDR5, 3 disks, 2 NICs.
    private sealed class SampleSysInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new() { "C", "D", "E", "F", "G" };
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
            Set("disk.info", "Seagate IronWolf 8TB|SATA|8001563222016|4", "F");
            Set("disk.info", "Kingston KC3000 1TB|NVMe|1000204886016|5", "G");
            Set("disk.volume.used", 55, "F");
            Set("disk.volume.used", 20, "G");
            Set("disk.temp", 33, "4");
            Set("disk.temp", 44, "5");

            Set("net.down", 5120);
            Set("net.up", 640);
            Set("net.down", 4800, "Ethernet");
            Set("net.up", 520, "Ethernet");
            Set("net.down", 320, "Wi-Fi");
            Set("net.up", 120, "Wi-Fi");
            Set("cpu.fan", 1450);
            Set("gpu.fan", 1120);
            Set("fan.cpuopt", 1300);
            Set("fan.pump", 2650);
            Set("fan.case1", 980);
            Set("fan.case2", 1010);
            Set("net.adapters",
                "Ethernet|Intel(R) Ethernet Controller I225-V|2500000000\n" +
                "Wi-Fi|Intel(R) Wi-Fi 6E AX211 160MHz|1200000000\n" +
                "Ethernet 2|Realtek PCIe 2.5GbE Family Controller|2500000000");
            Set("net.down", 100, "Ethernet 2");
            Set("net.up", 10, "Ethernet 2");
        }

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }
}
