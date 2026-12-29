// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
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

// S25d SysInfo picker shots: light, dark and light with the Storage filter popup open.
// On demand only (Category=Screenshots); set OPENTURZX_SCREENSHOT_DIR to the output directory.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS25dPickerShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;

    [Fact]
    public void Render_Owm_S25d_Picker_Light_Dark_Popup()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);

        var light = Render(ThemeMode.Light, openStoragePopup: false);
        Save(light, Path.Combine(dir!, "picker-light-v2.png"));
        var dark = Render(ThemeMode.Dark, openStoragePopup: false);
        Save(dark, Path.Combine(dir!, "picker-dark-v2.png"));
        var popup = Render(ThemeMode.Light, openStoragePopup: true);
        Save(popup, Path.Combine(dir!, "picker-popup-light-v2.png"));

        Assert.Equal(1140, light.PixelWidth);
        Assert.Equal(800, light.PixelHeight);
        Assert.Equal(light.PixelWidth, dark.PixelWidth);
        Assert.Equal(light.PixelHeight, dark.PixelHeight);
        Assert.Equal(light.PixelWidth, popup.PixelWidth);
        Assert.Equal(light.PixelHeight, popup.PixelHeight);
    }

    // v3: Storage popup, 3 disks, light. Popup side = side with more space (funnel near top -> below).
    [Fact]
    public void Render_Owm_S25d_Picker_V3_Storage_Popup_Light_3Disks()
    {
        var dir = OutputDir();
        var img = Render(ThemeMode.Light, openStoragePopup: true, filterSuffix: "Storage", disks: 3);
        Save(img, Path.Combine(dir, "picker-storage-popup-light-v5.png"));

        Assert.Equal(1140, img.PixelWidth);
        Assert.Equal(800, img.PixelHeight);
    }

    // v3: Fans popup open, dark theme.
    [Fact]
    public void Render_Owm_S25d_Picker_V3_Fans_Popup_Dark()
    {
        var dir = OutputDir();
        var img = Render(ThemeMode.Dark, openStoragePopup: true, filterSuffix: "Fans", disks: 3);
        Save(img, Path.Combine(dir, "picker-fans-popup-dark-v5.png"));

        Assert.Equal(1140, img.PixelWidth);
        Assert.Equal(800, img.PixelHeight);
    }

    // v3: 20 disks, Storage popup must be capped inside the window with a scrollbar (light and dark).
    [Fact]
    public void Render_Owm_S25d_Picker_V3_Storage_20Disks_Light_Dark()
    {
        var dir = OutputDir();
        var light = Render(ThemeMode.Light, openStoragePopup: true, filterSuffix: "Storage", disks: 20);
        Save(light, Path.Combine(dir, "picker-storage-20disks-light-v5.png"));
        var dark = Render(ThemeMode.Dark, openStoragePopup: true, filterSuffix: "Storage", disks: 20);
        Save(dark, Path.Combine(dir, "picker-storage-20disks-dark-v5.png"));

        Assert.Equal(1140, light.PixelWidth);
        Assert.Equal(800, light.PixelHeight);
        Assert.Equal(light.PixelWidth, dark.PixelWidth);
        Assert.Equal(light.PixelHeight, dark.PixelHeight);
    }

    private static string OutputDir()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        return dir!;
    }

    private static void Save(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.True(new FileInfo(path).Length > 0, $"PNG must be written and non-empty: {path}");
    }

    private static BitmapSource Render(ThemeMode mode, bool openStoragePopup, string filterSuffix = "Storage", int disks = 3)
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
            // Two hidden disks -> badge "-2" on the Storage picker.
            var st = new TmpSettings();
            st.Write("sysinfo.deviceVisibility", "diskmodel:WD_BLACK SN850X 4000GB" + (char)9 + "Hidden" + (char)10 + "diskmodel:Crucial MX500 500GB" + (char)9 + "Hidden");
            w.DeviceVisibilityStore = st;
            var tk = new TmpTick();
            w.AttachInfo(new TmpSrc(disks), tk);
            tk.Fire();
            Pump(w);
            Pump(w);
            return w;
        });
        UiNavigation.InvokeControl(ui, win, "Nav.SysInfo");
        ui.Invoke(() => { Pump(win); return true; });

        if (openStoragePopup)
        {
            ui.Invoke(() =>
            {
                var btn = Walk(win).OfType<ButtonBase>().FirstOrDefault(b =>
                    AutomationProperties.GetAutomationId(b) == "SysInfo.Filter." + filterSuffix);
                Assert.True(btn is not null, $"SysInfo.Filter.{filterSuffix} button must exist.");
                btn!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump(win);
                return true;
            });
        }

        return ui.Invoke(() =>
        {
            var page = Walk(win).OfType<FrameworkElement>().FirstOrDefault(e =>
                AutomationProperties.GetAutomationId(e) == "SysInfo.Page");
            Assert.True(page is not null && page.IsVisible, "SysInfo.Page must be visible before the shot is taken.");
            var root = (FrameworkElement)win.Content;
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            if (!openStoragePopup)
            {
                bmp.Freeze();
                return (BitmapSource)bmp;
            }

            // Popup lives in its own window: composite its child onto the root capture at the product's real placement.
            var frame = Logical(win).OfType<FrameworkElement>().FirstOrDefault(e =>
                AutomationProperties.GetAutomationId(e) == "SysInfo.FilterPopup." + filterSuffix);
            Assert.True(frame is not null && frame.ActualWidth > 0, $"SysInfo.FilterPopup.{filterSuffix} content must exist and be laid out.");
            var btnNow = Walk(win).OfType<ButtonBase>().First(b => AutomationProperties.GetAutomationId(b) == "SysInfo.Filter." + filterSuffix);
            var fw = (int)Math.Ceiling(frame!.ActualWidth);
            var fh = (int)Math.Ceiling(frame.ActualHeight);
            var popup = FindOwningPopup(frame);
            Assert.True(popup is not null, "Storage filter popup must be owned by a System.Windows.Controls.Primitives.Popup.");
            var btnTl = btnNow.TransformToAncestor(root).Transform(new Point(0, 0));
            var placements = popup!.CustomPopupPlacementCallback(new Size(fw, fh), new Size(btnNow.ActualWidth, btnNow.ActualHeight), new Point());
            Assert.True(placements is not null && placements.Length > 0, "Popup placement callback must return at least one placement.");
            var chosen = placements[^1].Point;
            foreach (var pl in placements)
            {
                var x = btnTl.X + pl.Point.X;
                var y = btnTl.Y + pl.Point.Y;
                if (x >= 0 && y >= 0 && x + fw <= root.ActualWidth && y + fh <= root.ActualHeight)
                {
                    chosen = pl.Point;
                    break;
                }
            }
            var origin = new Point(btnTl.X + chosen.X, btnTl.Y + chosen.Y);
            var fb = new RenderTargetBitmap(fw, fh, 96, 96, PixelFormats.Pbgra32);
            fb.Render(frame);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(bmp, new Rect(0, 0, bmp.PixelWidth, bmp.PixelHeight));
                dc.DrawImage(fb, new Rect(origin.X, origin.Y, fw, fh));
            }
            var outBmp = new RenderTargetBitmap(bmp.PixelWidth, bmp.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            outBmp.Render(dv);
            outBmp.Freeze();
            return (BitmapSource)outBmp;
        });
    }

    private static Popup? FindOwningPopup(DependencyObject d)
    {
        for (DependencyObject? cur = d; cur is not null; cur = LogicalTreeHelper.GetParent(cur))
        {
            if (cur is Popup p) return p;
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

    private static IEnumerable<DependencyObject> Logical(DependencyObject d)
    {
        foreach (var o in LogicalTreeHelper.GetChildren(d))
        {
            if (o is not DependencyObject c) continue;
            yield return c;
            foreach (var x in Logical(c)) yield return x;
        }
    }

    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
    }

    private sealed class TmpSettings : OpenTurzx.App.ViewModels.IAppSettingsStore
    {
        private readonly Dictionary<string,string> _v = new();
        public string? Read(string key) => _v.TryGetValue(key, out var x) ? x : null;
        public int WriteCount { get; private set; }
        public void Write(string key, string value) { _v[key] = value; WriteCount++; }
    }
    private sealed class TmpTick : IUiTick
    {
        public event EventHandler? Tick;
        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }

    // Realistic sample telemetry: Ryzen 9 9950X, RTX 4080 SUPER 16 GB, 4x 16 GB DDR5, 2 NICs.
    // disks: 3 = default sample (C, D, E); larger counts add C.. letters with the same fixture pattern as S25dPickerViewTests.Fixture.
    private sealed class TmpSrc : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new() { "C", "D", "E" };
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public TmpSrc(int disks = 3)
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
            for (int i = 3; i < disks; i++)
            {
                var letter = ((char)('C' + i)).ToString();
                Drives.Add(letter);
                Set("disk.info", $"Test SSD {letter} 1TB|NVMe|1000204886016|{i + 1}|{0xB0000000u + (uint)i:X8}", letter);
                Set("disk.temp", 35 + i, (i + 1).ToString());
                Set("disk.volume.used", 40 + i, letter);
            }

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
                "Wi-Fi|Intel(R) Wi-Fi 6E AX211 160MHz|1200000000");
        }

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }
}
