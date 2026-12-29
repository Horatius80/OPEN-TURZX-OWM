// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// OWM look step 5 text-size shot: main window 1140x800, Info page with fake telemetry.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmStep5InfoTextShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";

    [Fact]
    public void Render_Owm_Step5_Text_Info_1140x800() => Shoot("step5-text-info-light-v1.png", new ShotSource());

    [Fact]
    public void Render_Owm_Step5_Text_Info_Short_1140x800() => Shoot("step5-text-info-short-light-v1.png", new ShotSource("Intel Core i5-12400", "AMD Radeon RX 7600", 32));

    private static void Shoot(string file, ShotSource src)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, file);

        using var ui = UiSession.OnApplicationThread();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0) });
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);

        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc);
            w.Width = 1140;
            w.Height = 800;
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            w.AttachInfo(src, new NoTick());
            return w;
        });
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return true; });

        ui.Invoke(() =>
        {
            var root = (FrameworkElement)window.Content;
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
            return true;
        });

        var decoded = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(1140, decoded.PixelWidth);
        Assert.Equal(800, decoded.PixelHeight);
    }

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
