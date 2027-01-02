// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.App.Tests.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// Pictures for the user guide: Info, Settings and System pages, device page with the open editor menu and the About window.
// All data shown is invented; every window stays off-screen.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class GuidePictureShotTests
{
    private const string ShownVersion = "0.2.0.2";
    // Commit of the published 0.2.0.2 build.
    private const string ShownBuild = "32d93f9";
    private const string DeviceName = "Turzx 8.8\"";

    [Theory]
    [InlineData("cs", ThemeMode.Dark)]
    [InlineData("cs", ThemeMode.Light)]
    [InlineData("en", ThemeMode.Dark)]
    [InlineData("en", ThemeMode.Light)]
    public void Shot_GuidePictures(string lang, ThemeMode mode)
    {
        var repo = RepoRoot();
        var root = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(root)) root = Path.Combine(repo, "work", "guide-shots");
        var dir = Path.Combine(root, lang == "cs" ? "" : lang, mode == ThemeMode.Light ? "light" : "");
        Directory.CreateDirectory(dir);

        var samples = Path.Combine(Path.GetTempPath(), "otowm-guide-" + Guid.NewGuid().ToString("N"));
        WriteSampleTheme(samples);
        var previousFolderOf = ThemeThumbnails.FolderOf;
        var previousShared = InfoLoc.Shared;
        var culture = CultureInfo.GetCultureInfo(lang == "cs" ? "cs-CZ" : "en-US");
        var previousCulture = CultureInfo.CurrentCulture;
        using var ui = UiSession.OnApplicationThread();
        var previousUiCulture = ui.Invoke(() => CultureInfo.CurrentCulture);
        try
        {
            CultureInfo.CurrentCulture = culture;
            ui.Invoke(() => { CultureInfo.CurrentCulture = culture; return true; });
            ThemeThumbnails.FolderOf = key => Path.Combine(samples, key);
            var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(repo, "lang"), Setting = lang });
            InfoLoc.Shared = loc;

            var dashboard = ShowMain(ui, mode, loc, out _);
            UiNavigation.InvokeControl(ui, dashboard, "Nav.Info");
            Settle(ui, dashboard);
            PrepareRail(ui, dashboard);
            Save(ui, dashboard, Path.Combine(dir, "app-dashboard.png"), 1140, 800);

            var settingsPage = ShowMain(ui, mode, loc, out _);
            UiNavigation.InvokeControl(ui, settingsPage, "Nav.Settings");
            Settle(ui, settingsPage);
            PrepareRail(ui, settingsPage);
            Save(ui, settingsPage, Path.Combine(dir, "app-settings.png"), 1140, 800);

            var system = ShowMain(ui, mode, loc, out _, new SystemSource());
            // Taller than the default window so that the page itself is 760 high.
            ui.Invoke(() => system.Height = 808);
            UiNavigation.InvokeControl(ui, system, "Nav.SysInfo");
            Settle(ui, system);
            SaveSystemPage(ui, system, Path.Combine(dir, "app-sysinfo.png"));

            var device = ShowMain(ui, mode, loc, out var list);
            UiNavigation.InvokeControl(ui, device, "Nav.Device");
            ui.Invoke(() => { list.Select(0); device.UpdateLayout(); return true; });
            Settle(ui, device);
            UiNavigation.InvokeControl(ui, device, "DevDetail.EditMenu.Trigger");
            AwaitPreview(ui, device);
            PrepareRail(ui, device);
            ui.Invoke(() =>
            {
                Assert.True(((ShellModel)device.DataContext).Themes.EditMenuOpen, "editor menu must be open");
                Assert.True(Find<FrameworkElement>((DependencyObject)device.Content, "DevDetail.EditMenu")?.IsVisible == true, "editor menu must be drawn");
                return true;
            });
            Save(ui, device, Path.Combine(dir, "app-device.png"), 1140, 800);

            var about = ui.ShowOffscreen(() =>
            {
                var w = new AboutWindow { DataContext = dashboard.DataContext };
                ThemeManager.Apply(mode, w.Resources);
                return w;
            });
            Settle(ui, about);
            ui.Invoke(() =>
            {
                var version = Find<AboutView>(about)!.FindName("VersionText") as TextBlock;
                version!.Text = ShownVersion;
                AutomationProperties.SetName(version, ShownVersion);
                var hash = Find<AboutView>(about)!.FindName("HashText") as TextBlock;
                hash!.Text = ShownBuild;
                about.UpdateLayout();
                Assert.Equal(ShownVersion, version.Text);
                Assert.Equal(ShownBuild, hash.Text);
                Assert.True(hash.IsVisible, "build hash must be drawn");
                AssertTranslated(about);
                return true;
            });
            Render(ui, about, about, Path.Combine(dir, "app-about.png"));
        }
        finally
        {
            ThemeThumbnails.FolderOf = previousFolderOf;
            InfoLoc.Shared = previousShared;
            CultureInfo.CurrentCulture = previousCulture;
            ui.Invoke(() => { CultureInfo.CurrentCulture = previousUiCulture; return true; });
        }
    }

    private static MainWindow ShowMain(UiSession ui, ThemeMode mode, LocalizationService loc, out DeviceListViewModel list, IInfoTelemetrySource? telemetry = null)
    {
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", DeviceName, DeviceConnectionState.Connected, 0));
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", new DeviceSettingsDto(DeviceName, 50, false, 5, 0, 0, 0, 0, "aurora", Array.Empty<ScheduleRowDto>()));
        var devicesModel = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list = devicesModel;
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("aurora"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = (MainWindow)ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(devicesModel, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            w.DeviceVisibilityStore = new FakeAppSettingsStore();
            w.AttachInfo(telemetry ?? new SeedSource(), new SeedTick());
            return w;
        });
        Settle(ui, window);
        return window;
    }

    private static void Settle(UiSession ui, Window window) => ui.Invoke(() =>
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        return true;
    });

    // Replaces only the version number in the side bar, keeping the localized text and date around it.
    private static void PrepareRail(UiSession ui, Window window)
    {
        Settle(ui, window);
        ui.Invoke(() =>
        {
            var rail = Find<RailView>(window)!;
            var version = (TextBlock)rail.FindName("Version");
            version.Text = Regex.Replace(version.Text, @"(?<=v)\d+(\.\d+)+", ShownVersion);
            window.UpdateLayout();
            Assert.Contains("v" + ShownVersion + " ", version.Text, StringComparison.Ordinal);
            Assert.True(Find<FrameworkElement>(window, "Rail.Update.Check")?.IsVisible == true, "refresh icon must be visible");
            AssertTranslated(window);
            return true;
        });
    }

    private static void AssertTranslated(DependencyObject root)
    {
        if (root is TextBlock { IsVisible: true } t) Assert.DoesNotContain("[!", t.Text, StringComparison.Ordinal);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) AssertTranslated(VisualTreeHelper.GetChild(root, i));
    }

    // Bounded wait until the theme thumbnail has replaced the placeholder.
    private static void AwaitPreview(UiSession ui, Window window)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!ui.Invoke(() =>
        {
            var items = ((ShellModel)window.DataContext).ThemeItems;
            return items.Count > 0 && items.All(t => !ReferenceEquals(t.Thumbnail, ThemeThumbnails.PlaceholderImage));
        }))
        {
            Assert.True(DateTime.UtcNow < deadline, "theme preview still shows the placeholder");
            Thread.Sleep(20);
        }

        Settle(ui, window);
    }

    private static void Save(UiSession ui, Window window, string path, int width, int height)
    {
        var size = Render(ui, window, (FrameworkElement)ui.Invoke(() => window.Content), path);
        Assert.Equal((width, height), size);
    }

    // The System page without the side bar: the window content cut to the bounds of the page.
    private static void SaveSystemPage(UiSession ui, Window window, string path)
    {
        var size = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var content = (FrameworkElement)window.Content;
            var page = Find<SysInfoView>(window)!;
            Assert.True(page.IsVisible, "System page must be visible");
            AssertTranslated(page);
            var origin = page.TranslatePoint(new Point(0, 0), content);
            var whole = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            whole.Render(content);
            var cut = new CroppedBitmap(whole, new Int32Rect((int)Math.Round(origin.X), (int)Math.Round(origin.Y), (int)Math.Ceiling(page.ActualWidth), (int)Math.Ceiling(page.ActualHeight)));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(cut));
            using var file = File.Create(path);
            encoder.Save(file);
            return (cut.PixelWidth, cut.PixelHeight);
        });
        Assert.Equal((894, 760), size);
    }

    private static (int, int) Render(UiSession ui, Window window, FrameworkElement visual, string path)
    {
        var size = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(path);
            encoder.Save(file);
            return (bitmap.PixelWidth, bitmap.PixelHeight);
        });
        Assert.True(new FileInfo(path).Length > 0, path);
        return size;
    }

    private static T? Find<T>(DependencyObject root, string? id = null) where T : DependencyObject
    {
        if (root is T hit && (id is null || AutomationProperties.GetAutomationId(hit) == id)) return hit;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (Find<T>(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        }

        return null;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) return dir.FullName;
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    // Invented readings for the System page: four different memory modules and two disks.
    private sealed class SystemSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new()
        {
            ["cpu.model.full|"] = "AMD Ryzen 9 9950X 16-Core Processor", ["cpu.load|"] = 14, ["cpu.max.load|"] = 48, ["cpu.clock|"] = 5150,
            ["cpu.temp|"] = 46, ["cpu.ccd1.temp|"] = 42, ["cpu.ccd2.temp|"] = 39, ["cpu.power|"] = 54, ["cpu.voltage|"] = 1.18,
            ["gpu.model.full|"] = "NVIDIA GeForce RTX 4080 SUPER", ["gpu.load|"] = 18, ["gpu.video.load|"] = 6, ["gpu.clock|"] = 2550,
            ["gpu.mem.clock|"] = 11500, ["gpu.temp|"] = 36, ["gpu.hotspot|"] = 46, ["gpu.mem.temp|"] = 40, ["gpu.power|"] = 42,
            ["gpu.fan|"] = 1150, ["gpu.fan.pct|"] = 38, ["gpu.mem.used|"] = 2150, ["gpu.mem.free|"] = 14234,
            ["mb.vrm.temp|"] = 35, ["mb.chipset.temp|"] = 41,
            ["ram.total.gb|"] = 64, ["ram.used.gb|"] = 24.5,
            ["ram.modules|"] = "1× G.SKILL 16 GiB DDR5 4800 {rated:6000}\n1× Corsair 16 GiB DDR5 4800 {rated:5600}\n"
                + "1× Kingston 16 GiB DDR5 4800\n1× Crucial 16 GiB DDR5 4800",
            ["disk.info|C"] = "Samsung SSD 990 PRO 2TB|NVMe|2000398934016|1", ["disk.info|D"] = "WD_BLACK SN850X 2TB|NVMe|2000398934016|2",
            ["disk.volume.used|C"] = 39, ["disk.volume.used|D"] = 68, ["disk.temp|1"] = 36, ["disk.temp|2"] = 39, ["disk.health|"] = 100,
            ["net.adapters|"] = "Ethernet|Realtek 2.5GbE Controller|2500000000",
            ["net.down|Ethernet"] = 18432, ["net.up|Ethernet"] = 4198,
            ["cpu.fan|"] = 1085, ["fan.cpuopt|"] = 960, ["fan.pump|"] = 2640, ["fan.case1|"] = 680, ["fan.case2|"] = 650,
        };

        public IReadOnlyList<string> FixedDrives => new[] { "C", "D" };
        public bool SafeMode => false;
        public bool Fahrenheit => false;
        public object? Get(string key, string sub = "") => _values.TryGetValue(key + "|" + sub, out var v) ? v : null;
        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    // Own sample layout, wide like the panel preview; no manufacturer assets.
    private static void WriteSampleTheme(string root)
    {
        var folder = Path.Combine(root, "aurora");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "theme.json"),
            """{"schemaVersion":"1.0","name":"Aurora","author":"Open-TURZX-OWM test","canvas":{"width":1920,"height":480},"background":"#0F6E78","elements":[{"kind":"label","id":"title","x":60,"y":180,"text":"AURORA","font":{"size":96,"bold":true,"color":"#E0FBFC","align":"center"},"width":560},{"kind":"ring","id":"cpu-ring","x":760,"y":40,"diameter":400,"thickness":40,"sweep":360,"roundCaps":true,"trackColor":"#1E9AA3","fillColor":"#9B5DE5","gradient":{"to":"#F15BB5"},"binding":{"key":"cpu.load"}},{"kind":"label","id":"cpu-label","x":760,"y":200,"text":"CPU","font":{"size":64,"bold":true,"color":"#FFFFFF","align":"center"},"width":400},{"kind":"datetime","id":"clock","x":1300,"y":150,"pattern":"HH:mm","font":{"size":150,"bold":true,"color":"#FFFFFF","align":"center"},"width":560}]}""");
    }
}
