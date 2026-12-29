// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// OWM look step 6 / S23 phase A mock-up: Info header (tag on hero row, full-width name). RAM header text overridden to "32G DDR5 6000".
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmStep6HeaderShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string LongCpu = "AMD Ryzen 9 9950X 16-Core Processor";
    private const string LongGpu = "NVIDIA GeForce RTX 4080 SUPER";
    private const string ShortCpu = "12th Gen Intel(R) Core(TM) i5-12400";
    private const string ShortGpu = "AMD Radeon RX 7600";

    [Fact]
    public void Render_S23_Header_Light_Cs_1140x800_Grid()
    {
        var parts = new[]
        {
            Shoot("s23-parts-v4-cs-long-long.png", "cs", 1140, 800, LongCpu, LongGpu, false),
            Shoot("s23-parts-v4-cs-long-short.png", "cs", 1140, 800, LongCpu, LongGpu, true),
            Shoot("s23-parts-v4-cs-short-long.png", "cs", 1140, 800, ShortCpu, ShortGpu, false),
            Shoot("s23-parts-v4-cs-short-short.png", "cs", 1140, 800, ShortCpu, ShortGpu, true),
        };
        Grid("s23-header-light-v4.png", parts, 1140, 800);
    }

    [Fact(Skip = "Small-screen header is covered by automated tests; v2 output is the 1140x800 cs grid only")]
    public void Render_S23_Header_Light_De_960x600()
    {
        Shoot("s23-header-de-960-v2.png", "de", 855, 600, LongCpu, LongGpu, false, new Rect(0, 0, 960, 600));
    }

    private static string OutPath(string file)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        return Path.Combine(dir!, file);
    }

    private static void Grid(string file, string[] parts, int w, int h)
    {
        var path = OutPath(file);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            for (var i = 0; i < parts.Length; i++)
            {
                var bmp = BitmapDecoder.Create(new Uri(parts[i]), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                dc.DrawImage(bmp, new Rect(i % 2 * w, i / 2 * h, w, h));
            }
        }

        var rtb = new RenderTargetBitmap(2 * w, 2 * h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static string Shoot(string file, string lang, int width, int height, string cpu, string gpu, bool shortNames, Rect? workArea = null)
    {
        var path = OutPath(file);
        var src = new ShotSource(cpu, gpu, 32);

        using var ui = UiSession.OnApplicationThread();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0) });
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs);
        var store = new FakeAppSettingsStore();
        if (shortNames) store.Write("info.shortNames", "true");
        var settings = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);

        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc);
            if (workArea is { } wa) w.WorkAreaProvider = new FixedWorkArea(wa);
            else { w.Width = width; w.Height = height; }
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            w.AttachInfo(src, new NoTick());
            return w;
        });
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return true; });
        ui.Invoke(() =>
        {
            // Phase A only: static RAM header text (type + speed come from Core in phase B).
            var ram = Descend(window).OfType<System.Windows.Controls.TextBlock>().First(t => System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "Info.Ram.Total");
            ram.Text = "32G DDR5 6000";
            window.UpdateLayout();
            return true;
        });

        ui.Invoke(() =>
        {
            // Render the window's own visual root (includes the WIN-FIT LayoutTransform of the content); size = outer window.
            var root = (FrameworkElement)(workArea is null ? window.Content : VisualTreeHelper.GetChild(window, 0));
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
            return true;
        });

        if (workArea is not null) ui.Invoke(() => { Console.WriteLine($"SHOT scale={((window.Content as FrameworkElement)?.LayoutTransform as ScaleTransform)?.ScaleX} outer={window.Width}x{window.Height}"); return true; });
        var decoded = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(width, decoded.PixelWidth);
        Assert.Equal(height, decoded.PixelHeight);
        return path;
    }

    private static IEnumerable<DependencyObject> Descend(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Descend(c)) yield return x;
        }
    }

    private sealed record FixedWorkArea(Rect WorkArea) : IWorkAreaProvider;

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    private sealed class ShotSource : IInfoTelemetrySource
    {
        private static readonly Dictionary<string, object?> V = new()
        {
            ["cpu.model|"] = "AMD Ryzen 7 7700", ["cpu.load|"] = 3, ["cpu.temp|"] = 47, ["cpu.clock|"] = 4136, ["cpu.fan|"] = 1161,
            ["gpu.model|"] = "NVIDIA GeForce RTX 4080 SUPER", ["gpu.load|"] = 0, ["gpu.temp|"] = 31, ["gpu.clock|"] = 2595, ["gpu.fan|"] = 1301,
            ["ram.total|"] = 63122, ["ram.total.gb|"] = 64, ["ram.load|"] = 40, ["ram.free|"] = 37687, ["ram.used|"] = 25435,
            ["net.up|"] = 4, ["net.down|"] = 10,
            ["disk.volume.used|C"] = 46, ["disk.volume.used|D"] = 52, ["disk.volume.used|X"] = 76, ["disk.temp|1"] = 37, ["disk.activity|1"] = 5,
            ["cpu.power|"] = 27, ["cpu.voltage|"] = 1.21, ["gpu.power|"] = 58, ["gpu.voltage|"] = 1.01,
        };

        private readonly Dictionary<string, object?> _o = new();

        public ShotSource() { }

        public ShotSource(string cpu, string gpu, int ramGb) { _o["cpu.model|"] = cpu; _o["gpu.model|"] = gpu; _o["ram.total.gb|"] = ramGb; _o["ram.total|"] = (ramGb * 1024) - 1; }

        public IReadOnlyList<string> FixedDrives => new[] { "C", "D", "X" };
        public bool SafeMode => false;
        public bool Fahrenheit => false;
        public object? Get(string key, string sub = "") => _o.TryGetValue(key + "|" + sub, out var o) ? o : V.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) =>
            key == "ram.load" ? Enumerable.Range(0, 60).Select(i => (object?)(38 + (6 * Math.Sin(i / 5.0)) + (i % 7))).ToArray() :
            Enumerable.Range(0, 60).Select(i => (object?)(1 + (9 * Math.Exp(-Math.Pow((i - 38) / 5.0, 2))) + ((i * 7) % 5 * 0.3))).ToArray();
    }
}
