// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Xunit;

namespace OpenTurzx.App.Tests.Mockups;

// OWM look step 1 picture: main window 1140x800, one fake device row selected in the rail, Device page.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
// Renders off-screen through RenderTargetBitmap (no desktop capture, no activation, no input emulation).
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmShellStep1ShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";

    // First TextBlock under the element (Page.Header container -> header title text).
    private static string? FirstText(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is TextBlock tb) return tb.Text;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var t = FirstText(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
            if (t is not null) return t;
        }
        return null;
    }

    private static OpenTurzx.Core.Localization.LocalizationService ShotLoc()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
    }

    [Fact]
    public void Render_Owm_Step1_Device_1140x800_OneDeviceSelected()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, "step1-ours.png");

        using var ui = UiSession.OnApplicationThread();
        var loc = ShotLoc();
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
            return w;
        });
        ui.Invoke(() => { window.UpdateLayout(); return true; });

        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return true; });

        var header = ui.Invoke(() => FirstText(DeviceViewTests.FindElement(window, "Page.Header") as DependencyObject));
        Assert.Equal("Device", header);
        Assert.Equal(1140, ui.Invoke(() => window.Width));
        Assert.Equal(800, ui.Invoke(() => window.Height));

        ui.Invoke(() =>
        {
            var root = (FrameworkElement)window.Content;
            var w = (int)Math.Ceiling(root.ActualWidth);
            var h = (int)Math.Ceiling(root.ActualHeight);
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
            return true;
        });

        Assert.True(new FileInfo(path).Length > 0, path);
        var decoded = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(1140, decoded.PixelWidth);
        Assert.True(decoded.PixelHeight > 0, "rendered PNG must have a height");
    }
}
