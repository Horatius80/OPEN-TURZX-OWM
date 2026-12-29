// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// OWM look step 4 picture: Device sub-page (Zarizeni), 1140x800, one connected 88inch with SD card (ref u8).
// Shot: sub-page with the folder combo closed. Light renders are the ref-compare set (refs are light); Dark is separate.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmShellStep4ShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private const long Mb = 1024L * 1024L;
    private static readonly string[] ThemeNames =
    {
        "1.2_ENGv309", "2.AMD", "3.aorus", "4.APEX", "5.AresGif1", "6.2_ENGv309", "7.AresVid1", "8.Assassin's Creed",
    };
    private static readonly string[] FakeFiles = { "clip_a.gif", "clip_b.mp4", "photo_c.jpg" };

    [Theory]
    [InlineData(ThemeMode.Light, "light")]
    [InlineData(ThemeMode.Dark, "dark")]
    public void Render_Owm_Step4_Device_u8_SubPage_FolderComboClosed_1140x800(ThemeMode mode, string tag)
    {
        var path = ShotPath($"step4-ours-u8-{tag}-v1.png");
        using var ui = new UiSession();
        var (win, _) = Build(ui, mode);
        ui.Invoke(() =>
        {
            InvokeButton(win, "DevDetail.Btn.Device");
            Pump(win);
            Assert.True(Need(win, "DevSub.Folder.Combo").IsVisible, "device sub-page did not open");
            var combo = (ComboBox)Need(win, "DevSub.Folder.Combo");
            Assert.False(combo.IsDropDownOpen, "folder combo must be closed for this shot");
            Assert.True(combo.ItemsSource is not null || combo.Items.Count > 0, "folder combo has no roots");
            Capture(win, path, null);
            return true;
        });
        AssertPng(path);
    }

    private static string ShotPath(string name)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        return Path.Combine(dir!, name);
    }

    private static (Window Win, DeviceListViewModel List) Build(UiSession ui, ThemeMode mode)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        // Seeded storage incl. SD card (SD roots shown when SdTotal > 0).
        var storage = new DeviceStorage((long)(66.43 * Mb), (long)(29.72 * Mb), 7L * 1024L * Mb, 2L * 1024L * Mb, "chs_88inch.dev1_rom1.90");
        var devices = new FakeDeviceSource(new[] { new DeviceInfo(DeviceId, "88inch", DeviceConnectionState.Connected, 0, storage) });
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("88inch", 10, false, 5, 0, 0, 0, 0, ThemeNames[0],
            Array.Empty<ScheduleRowDto>(), HideData: false));
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock())
        {
            FileOps = new FakeFileOps(storage),
        };
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(ThemeNames), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() =>
        {
            list.Select(0);
            Assert.True(list.Detail is not null, "device detail did not load");
            Pump(window);
            return true;
        });
        return (window, list);
    }

    private sealed class FakeFileOps : IDeviceFileOps
    {
        private readonly DeviceStorage _storage;
        public FakeFileOps(DeviceStorage storage) => _storage = storage;
        public Task<DeviceStorage?> ReadStorageAsync(string id) => Task.FromResult<DeviceStorage?>(_storage);
        public Task<IReadOnlyList<string>> ListAsync(string id, string root) => Task.FromResult<IReadOnlyList<string>>(FakeFiles);
        public Task<bool> UploadAsync(string id, string root, string localPath) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, string root, string name) => Task.FromResult(false);
        public Task<bool> PlayAsync(string id, string root, string name) => Task.FromResult(false);
        public Task StopAsync(string id) => Task.CompletedTask;
        public bool IsSupported(string id) => true;
    }

    // Lets layout and pending ApplicationIdle work (sub-page item containers) finish before a shot.
    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
    }

    // Writes the window root; popups (none expected for this shot) would be composited at their root position.
    private static void Capture(Window win, string path, IReadOnlyList<FrameworkElement>? popups)
    {
        win.UpdateLayout();
        var root = (FrameworkElement)win.Content;
        int w = (int)Math.Ceiling(root.ActualWidth), h = (int)Math.Ceiling(root.ActualHeight);
        var rootBmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rootBmp.Render(root);
        BitmapSource output = rootBmp;
        if (popups is { Count: > 0 })
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(rootBmp, new Rect(0, 0, w, h));
                foreach (var p in popups)
                {
                    int pw = (int)Math.Ceiling(p.ActualWidth), ph = (int)Math.Ceiling(p.ActualHeight);
                    var pb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                    pb.Render(p);
                    var at = ScreenRect(p, win).TopLeft;
                    dc.DrawImage(pb, new Rect(at.X, at.Y, pw, ph));
                }
            }
            var composed = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            composed.Render(dv);
            output = composed;
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(output));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void AssertPng(string path)
    {
        var decoded = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(1140, decoded.PixelWidth);
        Assert.Equal(800, decoded.PixelHeight);
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        if (d is Popup p && p.Child is DependencyObject pc)
        {
            yield return pc;
            foreach (var x in Walk(pc)) yield return x;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Walk(c)) yield return x;
        }
    }

    private static FrameworkElement Need(Window win, string id)
    {
        var el = Walk((DependencyObject)win.Content).OfType<FrameworkElement>()
            .FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
        Assert.True(el is not null, $"missing AutomationId {id}");
        return el!;
    }

    // Element rectangle in window-root pixels (works for popup children too).
    private static Rect ScreenRect(FrameworkElement e, Window w)
    {
        var o = e.PointToScreen(new Point(0, 0));
        var r = ((FrameworkElement)w.Content).PointToScreen(new Point(0, 0));
        return new Rect(o.X - r.X, o.Y - r.Y, e.ActualWidth, e.ActualHeight);
    }

    private static void InvokeButton(Window win, string id)
    {
        var p = UIElementAutomationPeer.CreatePeerForElement(Need(win, id))?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.True(p is not null, $"{id} has no Invoke pattern");
        p!.Invoke();
        win.UpdateLayout();
    }
}
