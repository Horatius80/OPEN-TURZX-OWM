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

// OWM look step 2 picture: main window 1140x800, Info page with fake telemetry.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmShellStep2ShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";

    [Fact]
    public void Render_Owm_Step2_Info_1140x800_FakeTelemetry()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, "step2-ours.png");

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
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            w.AttachInfo(new ShotSource(), new NoTick());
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
        Assert.True(decoded.PixelHeight > 0);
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

        public IReadOnlyList<string> FixedDrives => new[] { "C", "D", "X" };
        public bool SafeMode => false;
        public bool Fahrenheit => false;
        public object? Get(string key, string sub = "") => V.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) =>
            key == "ram.load" ? Enumerable.Range(0, 60).Select(i => (object?)(38 + (6 * Math.Sin(i / 5.0)) + (i % 7))).ToArray() :
            Enumerable.Range(0, 60).Select(i => (object?)(1 + (9 * Math.Exp(-Math.Pow((i - 38) / 5.0, 2))) + ((i * 7) % 5 * 0.3))).ToArray();
    }
}
