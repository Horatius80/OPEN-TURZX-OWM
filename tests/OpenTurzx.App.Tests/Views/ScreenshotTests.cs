// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Shell;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// Opt-in on-demand renderer (excluded from tools\test.ps1 via Category!=Screenshots). Renders the real XAML windows
// off-screen through RenderTargetBitmap at 100 % and 150 % scale. No desktop capture, no activation, no input emulation.
// Usage: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class ScreenshotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";

    [Fact]
    public void Render_Dark() => RenderAll(ThemeMode.Dark, "dark");

    [Fact]
    public void Render_Light() => RenderAll(ThemeMode.Light, "light");

    private static void RenderAll(ThemeMode mode, string modeName)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var loc = CreateLocalization();
        var written = 0;

        // Every main-window shot navigates to its page first (rail UIA Invoke) and asserts Page.Header text.
        void Shoot(UiSession ui, Window w, string page, string expectedHeader)
        {
            var header = ui.Invoke(() => FindHeaderText(w));
            Assert.Equal(expectedHeader, header);
            written += Save(ui, w, dir!, page, modeName);
        }

        // S14 2.4 Info dashboard (Nav.Info default page): full sample telemetry injected through the
        // IInfoTelemetrySource seam (AttachInfo -> InfoViewModel), rendered at 1000x640 (S14 sec 1).
        using (var ui = new UiSession())
        {
            var (w, _) = ShowMain(ui, mode, loc, new FakeDeviceSource(
                new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0)), null,
                info: new FullSampleTelemetry());
            UiNavigation.InvokeControl(ui, w, "Nav.Info");
            Shoot(ui, w, "info", "Info");
            var cpuHero = ui.Invoke(() => FindAutomationName(w, "Info.Cpu.Load"));
            Assert.Matches(@"^\d+%$", cpuHero);
        }

        // Device page with one connected 88inch device + detail panel.
        using (var ui = new UiSession())
        {
            var (w, list) = ShowMain(ui, mode, loc, new FakeDeviceSource(
                new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0)), null);
            UiNavigation.InvokeControl(ui, w, "Nav.Device");
            ui.Invoke(() => { list.Select(0); w.UpdateLayout(); return true; });
            Shoot(ui, w, "device", "Device");
        }

        // Theme library with 4 sample OpenTheme folders (test-generated, no manufacturer assets); "aurora" active.
        var sampleKeys = new[] { "aurora", "neon-grid", "minimal-clock", "sunset" };
        // Static, self-authored sample layouts (S03 sec 2). Thumbnails render with no telemetry (NoData), so bound
        // ring/bar elements draw their track only; colour comes from track/background/static label elements.
        var sampleJson = new System.Collections.Generic.Dictionary<string, string>
        {
            ["aurora"] = """{"schemaVersion":"1.0","name":"Aurora","author":"Open-TURZX-OWM test","canvas":{"width":480,"height":1920},"background":"#0F6E78","elements":[{"kind":"label","id":"title","x":0,"y":120,"text":"AURORA","font":{"size":56,"bold":true,"color":"#E0FBFC","align":"center"},"width":480},{"kind":"datetime","id":"clock","x":0,"y":420,"pattern":"HH:mm","font":{"size":130,"bold":true,"color":"#FFFFFF","align":"center"},"width":480},{"kind":"ring","id":"cpu-ring","x":40,"y":700,"diameter":400,"thickness":40,"sweep":360,"roundCaps":true,"trackColor":"#1E9AA3","fillColor":"#9B5DE5","gradient":{"to":"#F15BB5"},"binding":{"key":"cpu.load"}},{"kind":"label","id":"cpu-label","x":0,"y":1180,"text":"CPU","font":{"size":64,"bold":true,"color":"#FFFFFF","align":"center"},"width":480}]}""",
            ["neon-grid"] = """{"schemaVersion":"1.0","name":"Neon Grid","author":"Open-TURZX-OWM test","canvas":{"width":480,"height":1920},"background":"#0A0A14","elements":[{"kind":"label","id":"title","x":0,"y":120,"text":"NEON GRID","font":{"size":52,"bold":true,"color":"#FF00C8","align":"center"},"width":480},{"kind":"label","id":"cpu-label","x":40,"y":340,"text":"CPU","font":{"size":48,"bold":true,"color":"#00F5FF"},"width":400},{"kind":"bar","id":"cpu-bar","x":40,"y":420,"direction":"ltr","length":400,"thickness":60,"cornerRadius":30,"trackColor":"#00F5FF","fillColor":"#00F5FF","segments":{"length":20,"gap":8},"binding":{"key":"cpu.load"}},{"kind":"label","id":"gpu-label","x":40,"y":620,"text":"GPU","font":{"size":48,"bold":true,"color":"#FF00C8"},"width":400},{"kind":"bar","id":"gpu-bar","x":40,"y":700,"direction":"ltr","length":400,"thickness":60,"cornerRadius":30,"trackColor":"#FF00C8","fillColor":"#FF00C8","segments":{"length":20,"gap":8},"binding":{"key":"gpu.load"}},{"kind":"label","id":"ram-label","x":40,"y":900,"text":"RAM","font":{"size":48,"bold":true,"color":"#39FF14"},"width":400},{"kind":"bar","id":"ram-bar","x":40,"y":980,"direction":"ltr","length":400,"thickness":60,"cornerRadius":30,"trackColor":"#39FF14","fillColor":"#39FF14","segments":{"length":20,"gap":8},"binding":{"key":"ram.load"}}]}""",
            ["minimal-clock"] = """{"schemaVersion":"1.0","name":"Minimal Clock","author":"Open-TURZX-OWM test","canvas":{"width":480,"height":1920},"background":"#F5F5F0","elements":[{"kind":"datetime","id":"clock","x":0,"y":760,"pattern":"HH:mm","font":{"size":150,"bold":true,"color":"#1A1A1A","align":"center"},"width":480},{"kind":"datetime","id":"date","x":0,"y":1000,"pattern":"dddd, d MMMM","font":{"size":44,"color":"#555555","align":"center"},"width":480}]}""",
            ["sunset"] = """{"schemaVersion":"1.0","name":"Sunset","author":"Open-TURZX-OWM test","canvas":{"width":480,"height":1920},"background":"#5B2A86","elements":[{"kind":"bar","id":"sun-band","x":0,"y":0,"direction":"ttb","length":1100,"thickness":480,"trackColor":"#FF7E47","fillColor":"#FF7E47","gradient":{"to":"#FFB347"},"binding":{"key":"cpu.load"}},{"kind":"label","id":"condition","x":0,"y":300,"text":"Clear skies","font":{"size":60,"bold":true,"color":"#FFFFFF","align":"center"},"width":480},{"kind":"label","id":"temperature","x":0,"y":420,"text":"21°C","font":{"size":180,"bold":true,"color":"#FFFFFF","align":"center"},"width":480}]}""",
        };
        var sampleRoot = Path.Combine(Path.GetTempPath(), "otowm-themes-" + Guid.NewGuid().ToString("N"));
        foreach (var key in sampleKeys)
        {
            var folder = Path.Combine(sampleRoot, key);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "theme.json"),
                sampleJson[key]);
        }
        var previousFolderOf = ThemeThumbnails.FolderOf;
        ThemeThumbnails.FolderOf = key => Path.Combine(sampleRoot, key);
        try
        {
            using var ui = UiSession.OnApplicationThread();
            var seeded = new FakeDeviceSettingsStore();
            seeded.Seed("dev-1", new DeviceSettingsDto("Panel A", 10, false, 0, 0, 0, 0, 0, "aurora", Array.Empty<ScheduleRowDto>()));
            var (w, _) = ShowMain(ui, mode, loc, new FakeDeviceSource(
                new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0)), null,
                new FakeThemeLibrary(sampleKeys), deviceSettings: seeded);
            UiNavigation.InvokeControl(ui, w, "Nav.Theme");
            var shell = ui.Invoke(() => (ShellModel)w.DataContext);
            AwaitThumbnails(ui, shell, sampleKeys.Length);
            var active = ui.Invoke(() => shell.ThemeItems.Where(t => t.IsActive).Select(t => t.Index).ToArray());
            Assert.Single(active);
            Assert.Equal(Array.IndexOf(sampleKeys, "aurora"), active[0]);
            Shoot(ui, w, "themes", "Theme");
        }
        finally
        {
            ThemeThumbnails.FolderOf = previousFolderOf;
        }

        // Settings and About.
        using (var ui = new UiSession())
        {
            var (w, _) = ShowMain(ui, mode, loc, new FakeDeviceSource(), null);
            UiNavigation.InvokeControl(ui, w, "Nav.Settings");
            Shoot(ui, w, "settings", "Settings");
            UiNavigation.InvokeControl(ui, w, "Nav.About");
            Shoot(ui, w, "about", "About");
        }

        // Banner visible (shown over the default Info page).
        using (var ui = new UiSession())
        {
            var banners = new BannerViewModel(new NullSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
            ui.Invoke(() => { banners.Post("Update", "banner.update.found", null); return true; });
            var (w, _) = ShowMain(ui, mode, loc, new FakeDeviceSource(
                new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0)), banners);
            UiNavigation.InvokeControl(ui, w, "Nav.Info");
            Shoot(ui, w, "banner", "Info");
        }

        // Companion-only row (device list page).
        using (var ui = new UiSession())
        {
            var (w, _) = ShowMain(ui, mode, loc, new CompanionOnlySource(), null);
            UiNavigation.InvokeControl(ui, w, "Nav.Device");
            Shoot(ui, w, "companion-only", "Device");
        }

        // Dlg.Confirm.
        using (var ui = new UiSession())
        {
            var d = ui.ShowOffscreen(() =>
            {
                var dw = DialogWindow.Create(new ConfirmRequest("Dlg.Confirm", "dlg.confirm.wxkey.title", "dlg.confirm.wxkey.msg", DialogButton.Cancel), loc);
                ThemeManager.Apply(mode, dw.Resources);
                return dw;
            });
            ui.Invoke(() => { d.UpdateLayout(); return true; });
            written += Save(ui, d, dir!, "dialog-confirm", modeName);
        }

        // Editor window (real EditorWindow through the opener seam) with a populated property panel.
        using (var ui = new UiSession())
        {
            var editor = new EditorWindowOpener(() => null, _ => CreateEditorDocument(), CreateEditorDocument,
                new FakeDialogService(), loc) { BeforeShow = UiSession.PlaceOffscreen };
            ui.Invoke(() => { editor.OpenTheme("shot"); return true; });
            var w = ui.Invoke(() =>
            {
                var ew = editor.Windows.Single();
                ew.ShowInTaskbar = false;
                ew.WindowStartupLocation = WindowStartupLocation.Manual;
                ew.Left = -32000;
                ew.Top = -32000;
                ThemeManager.Apply(mode, ew.Resources);
                ew.UpdateLayout();
                return (Window)ew;
            });
            written += Save(ui, w, dir!, "editor", modeName);
            ui.Invoke(() => { w.Close(); return true; });
        }

        // Min-size renders (WIN-FIX: fixed 1000x640 main window): Device + Settings, 100 % only,
        // written as <page>-<mode>-min.png. Header asserted before each save.
        using (var ui = new UiSession())
        {
            var (w, list) = ShowMain(ui, mode, loc, new FakeDeviceSource(
                new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0)), null,
                width: MinWidth, height: MinHeight);
            UiNavigation.InvokeControl(ui, w, "Nav.Device");
            ui.Invoke(() => { list.Select(0); w.UpdateLayout(); return true; });
            var header = ui.Invoke(() => FindHeaderText(w));
            Assert.Equal("Device", header);
            written += Save(ui, w, dir!, "device", modeName, min: true);
        }

        using (var ui = new UiSession())
        {
            var (w, _) = ShowMain(ui, mode, loc, new FakeDeviceSource(), null,
                width: MinWidth, height: MinHeight);
            UiNavigation.InvokeControl(ui, w, "Nav.Settings");
            var header = ui.Invoke(() => FindHeaderText(w));
            Assert.Equal("Settings", header);
            written += Save(ui, w, dir!, "settings", modeName, min: true);
        }

        Assert.Equal(20, written);
    }

    [Fact]
    public void Render_DeviceDisplayData_Light() =>
        RenderDeviceCard(ThemeMode.Light, "device-displaydata-light.png", "DevDetail.Display.BurnPrevent");

    [Fact]
    public void Render_DeviceDisplayData_Dark() =>
        RenderDeviceCard(ThemeMode.Dark, "device-displaydata-dark.png", "DevDetail.Display.BurnPrevent");

    [Fact]
    public void Render_DeviceThemeCard_Light() =>
        RenderDeviceCard(ThemeMode.Light, "device-themecard-light.png", "DevDetail.Theme.RandomAtStart");

    // Device page at 1000x640 with a 68inch device. The whole card (Border Style.Card) holding the given controls is
    // BringIntoView'd inside the DevDetail ScrollViewer (content below the fold is allowed). Asserts that every control
    // lies inside that card and that the card's controls are inside the ScrollViewer viewport, then writes the PNG.
    private static void RenderDeviceCard(ThemeMode mode, string fileName, params string[] controlIds)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var loc = CreateLocalization();
        var seeded = new FakeDeviceSettingsStore();
        seeded.Seed("dev-1", new DeviceSettingsDto("Panel A", 40, true, 5, 90, 2, 1, 2, "theme-a",
            new[] { new ScheduleRowDto(60, 120, 30) }, true, true, true, true));

        using var ui = new UiSession();
        var (w, list) = ShowMain(ui, mode, loc, new FakeDeviceSource(
            new DeviceInfo("dev-1", "TURZX 68inch", DeviceConnectionState.Connected, 0)), null,
            deviceSettings: seeded, width: MainWidth, height: MainHeight);
        UiNavigation.InvokeControl(ui, w, "Nav.Device");
        ui.Invoke(() => { list.Select(0); w.UpdateLayout(); return true; });
        Assert.Equal("Device", ui.Invoke(() => FindHeaderText(w)));

        var first = ui.Invoke(() => DeviceViewTests.FindElement(w, controlIds[0]) as FrameworkElement);
        Assert.NotNull(first);
        var card = ui.Invoke(() => FindCardAncestor(w, first!));
        Assert.NotNull(card);
        var scroll = ui.Invoke(() => FindScrollViewerAncestor(card!));
        Assert.NotNull(scroll);

        ui.Invoke(() => { card!.BringIntoView(); w.UpdateLayout(); return true; });
        var root = ui.Invoke(() => (FrameworkElement)w.Content);

        foreach (var id in controlIds)
        {
            var el = ui.Invoke(() => DeviceViewTests.FindElement(w, id) as FrameworkElement);
            Assert.NotNull(el);
            var inCard = ui.Invoke(() => ReferenceEquals(FindCardAncestor(w, el!), card));
            Assert.True(inCard, $"{id} is not inside the expected card");
            var (top, bottom, viewport) = ui.Invoke(() =>
            {
                var y = el!.TransformToAncestor(scroll!).Transform(new Point(0, 0)).Y;
                return (y, y + el.ActualHeight, scroll!.ViewportHeight);
            });
            Assert.True(top >= 0 && bottom <= viewport,
                $"{id} not in ScrollViewer viewport: top={top} bottom={bottom} viewport={viewport}");
        }

        var path = Path.Combine(dir!, fileName);
        ui.Invoke(() =>
        {
            w.UpdateLayout();
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
            return true;
        });
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 8 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G', path);
    }

    // Nearest ancestor Border that carries the window's Style.Card (the Display data / Theme cards).
    private static Border? FindCardAncestor(Window w, DependencyObject el)
    {
        var card = w.FindResource("Style.Card");
        for (var d = VisualTreeHelper.GetParent(el); d != null; d = VisualTreeHelper.GetParent(d))
            if (d is Border b && ReferenceEquals(b.Style, card)) return b;
        return null;
    }

    private static ScrollViewer? FindScrollViewerAncestor(DependencyObject el)
    {
        for (var d = VisualTreeHelper.GetParent(el); d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer sv) return sv;
        return null;
    }

    private static EditorDocument CreateEditorDocument()
    {
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "Screenshot", Canvas = new OpenCanvas { Width = 480, Height = 1920 } },
            new ShotClock());
        var list = new List<OpenElement>();
        var y = 80;
        foreach (var kind in new[] { "label", "datetime", "ring", "bar", "image" })
        {
            var el = ElementFactory.Create(doc, kind)!;
            el.X = 40;
            el.Y = y;
            el.Title = kind + " 1";
            // S03: ring/bar require a binding (unbound = skipped); static label needs text.
            if (el is OpenRingElement ring) ring.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
            if (el is OpenBarElement bar) bar.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
            if (el is OpenLabelElement lbl) lbl.Text = "CPU";
            y += 300;
            list.Add(el);
        }

        doc.Model.Elements = list;
        doc.Selection.SelectOnly(list[2].Id);
        return doc;
    }

    private sealed class ShotClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);
    }

    private static (Window Window, DeviceListViewModel List) ShowMain(
        UiSession ui, ThemeMode mode, LocalizationService loc, IDeviceSource devices, BannerViewModel? banners,
        FakeThemeLibrary? library = null, IInfoTelemetrySource? info = null, IDeviceSettingsStore? deviceSettings = null,
        double width = MainWidth, double height = MainHeight)
    {
        var dialogs = new FakeDialogService();
        var list = deviceSettings is null
            ? new DeviceListViewModel(devices, dialogs)
            : new DeviceListViewModel(devices, dialogs, deviceSettings, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, library ?? new FakeThemeLibrary(), dialogs);
        var dir = Path.Combine(Path.GetTempPath(), "otowm-shot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = new SettingsStoreAdapter(new OpenTurzx.Core.Settings.SettingsStore(dir));
        var settings = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), store, dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = banners is null
                ? new MainWindow(list, themes, settings, weather, loc)
                : new MainWindow(list, themes, settings, weather, banners, loc);
            // All main-window shots are fixed at the S14 default size (S14 sec 1).
            w.Width = width;
            w.Height = height;

            if (info is not null)
            {
                w.AttachInfo(info, new NoTick());
            }

            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        ui.Invoke(() => { window.UpdateLayout(); return true; });
        return (window, list);
    }

    private const double MainWidth = 1000;
    private const double MainHeight = 640;
    private const double MinWidth = 1000;
    private const double MinHeight = 640;

    // Page.Header (MainWindow.xaml) -> first TextBlock text; null if the header is missing.
    private static string? FindHeaderText(DependencyObject root)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == "Page.Header")
        {
            return FindFirstText(fe);
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = FindHeaderText(VisualTreeHelper.GetChild(root, i));
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    private static string? FindFirstText(DependencyObject root)
    {
        if (root is TextBlock tb)
        {
            return tb.Text;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = FindFirstText(VisualTreeHelper.GetChild(root, i));
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    // Returns the number of files written (2: 100 % and 150 %).
    // min: 100 % only, file suffix "-min" (min-size renders write 1 file each).
    private static int Save(UiSession ui, Window window, string dir, string page, string mode, bool min = false)
    {
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            return true;
        });

        var count = 0;
        var scales = min ? new[] { (1.0, "") } : new[] { (1.0, ""), (1.5, "@150") };
        var tag = min ? "-min" : "";
        foreach (var (scale, suffix) in scales)
        {
            var path = Path.Combine(dir, $"{page}-{mode}{tag}{suffix}.png");
            ui.Invoke(() =>
            {
                // Render the client content: the Window's ActualHeight includes the non-client title bar, which
                // RenderTargetBitmap(window) does not paint (that produced the white strip).
                var root = (FrameworkElement)window.Content;
                var w = (int)Math.Ceiling(root.ActualWidth * scale);
                var h = (int)Math.Ceiling(root.ActualHeight * scale);
                var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                rtb.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(path);
                enc.Save(fs);
                return true;
            });
            Assert.True(new FileInfo(path).Length > 0, path);
            count++;
        }

        return count;
    }

    // Bounded poll (10 s) until every gallery item has left the placeholder. The UI dispatcher runs on its own
    // STA thread, so each Invoke also lets queued thumbnail callbacks land.
    private static void AwaitThumbnails(UiSession ui, ShellModel shell, int expected)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        int ready;
        int total;
        do
        {
            (ready, total) = ui.Invoke(() =>
            {
                var items = shell.ThemeItems;
                return (items.Count(t => !ReferenceEquals(t.Thumbnail, ThemeThumbnails.PlaceholderImage)), items.Count);
            });
            if (total == expected && ready == expected)
            {
                return;
            }

            Thread.Sleep(20);
        }
        while (DateTime.UtcNow < deadline);

        Assert.Fail($"Gallery thumbnails still placeholder after 10 s: {ready}/{expected} rendered, {total} items.");
    }

    private static LocalizationService CreateLocalization() =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = "en" });

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private static string? FindAutomationName(DependencyObject root, string automationId)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == automationId)
        {
            return AutomationProperties.GetName(fe);
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = FindAutomationName(VisualTreeHelper.GetChild(root, i), automationId);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    // Full sample telemetry for the Info render (realistic CPU ~35 %, GPU ~20 %, RAM ~45 %, temps, clocks, fans,
    // power, voltage, net up/down with 60 history points, 3 fixed disks with usage and disk temp). Test-only.
    private sealed class FullSampleTelemetry : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal)
        {
            ["cpu.model|"] = "Ryzen 7 5800X",
            ["cpu.load|"] = 35,
            ["cpu.temp|"] = 58,
            ["cpu.clock|"] = 4300,
            ["cpu.fan|"] = 1100,
            ["cpu.power|"] = 68,
            ["cpu.voltage|"] = 1.18,
            ["gpu.model|"] = "RTX 4070",
            ["gpu.load|"] = 20,
            ["gpu.temp|"] = 52,
            ["gpu.clock|"] = 1900,
            ["gpu.fan|"] = 1300,
            ["gpu.power|"] = 115,
            ["gpu.voltage|"] = 0.95,
            ["ram.total.gb|"] = 32,
            ["ram.total|"] = 32768,
            ["ram.load|"] = 45,
            ["ram.free|"] = 17920,
            ["ram.used|"] = 14848,
            ["net.up|"] = 150.0,
            ["net.down|"] = 2048.0,
            ["disk.temp|1"] = 38,
            ["disk.activity|1"] = 12,
            ["disk.volume.used|C"] = 45,
            ["disk.volume.used|D"] = 30,
            ["disk.volume.used|E"] = 10,
        };

        public IReadOnlyList<string> FixedDrives { get; } = new[] { "C", "D", "E" };
        public bool SafeMode => false;
        public bool Fahrenheit => false;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n)
        {
            if (key is not ("net.up" or "net.down"))
            {
                return Array.Empty<object?>();
            }

            var peak = key == "net.down" ? 2048.0 : 150.0;
            return Enumerable.Range(0, n)
                .Select(i => (object?)(peak * (0.55 + 0.45 * Math.Abs(Math.Sin(i / 4.0)))))
                .ToArray();
        }
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    private sealed class NullSink : IBalloonSink
    {
        public void Show(string kind, string text)
        {
        }
    }

    private sealed class CompanionOnlySource : IDeviceSource
    {
        public IReadOnlyList<DeviceInfo> Devices => Array.Empty<DeviceInfo>();
        public bool CompanionOnly => true;
        public event EventHandler? Changed { add { } remove { } }
        public bool Forget(string id) => false;
    }
}
