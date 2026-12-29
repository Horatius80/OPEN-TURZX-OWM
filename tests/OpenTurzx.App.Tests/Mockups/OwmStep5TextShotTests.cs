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

// OWM look step 5: text-size shots (Info and Settings pages, 1140x800), on demand only.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmStep5TextShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private static readonly string[] ThemeNames = { "1.2_ENGv309", "2.AMD" };

    [Theory]
    [InlineData("Nav.Info", "info")]
    [InlineData("Nav.Settings", "settings")]
    [InlineData("Nav.Device", "device")]
    public void Render_Owm_Step5_Text_1140x800(string nav, string tag)
    {
        var path = ShotPath($"step5-light-{tag}-v1.png");
        using var ui = new UiSession();
        var (win, _) = Build(ui);
        UiNavigation.InvokeControl(ui, win, nav);
        ui.Invoke(() => { Pump(win); Capture(win, path); return true; });
        var decoded = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(1140, decoded.PixelWidth);
        Assert.Equal(800, decoded.PixelHeight);
    }

    private static string ShotPath(string name)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        return Path.Combine(dir!, name);
    }

    private static (Window Win, DeviceListViewModel List) Build(UiSession ui)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo(DeviceId, "88inch", DeviceConnectionState.Connected, 0) });
        var store = new FakeDeviceSettingsStore();
        // ref u3: name 88inch, brightness ~10, rotation 0, theme 1 (1.2_ENGv309) selected.
        store.Seed(DeviceId, new DeviceSettingsDto("88inch", 10, false, 5, 0, 0, 0, 0, ThemeNames[0],
            Array.Empty<ScheduleRowDto>(), HideData: false));
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(ThemeNames), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() =>
        {
            list.Select(0);
            Assert.True(list.Detail is not null, "device detail did not load");
            list.Detail!.ThemeRunning = true; // ref u3: theme running, button shows Zastavit
            Pump(window);
            return true;
        });
        return (window, list);
    }

    // Lets layout and pending ApplicationIdle work (popup placement, item containers) finish before a shot.
    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
    }

    private static void Capture(Window win, string path)
    {
        win.UpdateLayout();
        var root = (FrameworkElement)win.Content;
        int w = (int)Math.Ceiling(root.ActualWidth), h = (int)Math.Ceiling(root.ActualHeight);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
