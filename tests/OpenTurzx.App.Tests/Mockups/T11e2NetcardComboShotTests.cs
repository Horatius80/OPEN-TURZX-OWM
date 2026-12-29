// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// T11e2: real Settings view + real WindowsNetInterfaces-backed SensorOptionsSource (production filter: IPv4 seam + IsUp, no loopback/tunnel),
// Netcard combo open, light and dark. Needs OPENTURZX_SCREENSHOT_DIR=<dir>. Asserts combo count == 1 (Automatic) + matchable adapters.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class T11e2NetcardComboShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";

    [Fact] public void Shot_T11e2_Netcard_Light() => Shot(ThemeMode.Light, "light");
    [Fact] public void Shot_T11e2_Netcard_Dark() => Shot(ThemeMode.Dark, "dark");

    private static void Shot(ThemeMode mode, string tag)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"set {EnvVar}");
        Directory.CreateDirectory(dir!);
        var expected = new WindowsNetInterfaces().Interfaces.Where(i => i.IsUp && !i.IsLoopback && !i.IsTunnel).Select(i => i.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var src = new SensorOptionsSource(() => Array.Empty<OpenTurzx.Core.Telemetry.ITelemetryProvider>(),
            () => Array.Empty<OpenTurzx.Core.Telemetry.Providers.IGpuAdapter>(),
            () => new WindowsNetInterfaces().Interfaces.Where(i => i.IsUp && !i.IsLoopback && !i.IsTunnel).Select(i => i.Name).ToArray());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, src);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        var (bmp, count) = ui.Invoke(() =>
        {
            Pump(window);
            var combo = Walk(window).OfType<ComboBox>().First(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "Set.Sensors.Netcard");
            combo.IsDropDownOpen = true;
            Pump(window);
            var pop = Walk(combo).Concat(Walk(window)).OfType<Popup>().First(p => p.IsOpen && p.Child is not null);
            var child = (FrameworkElement)pop.Child;
            child.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(child.ActualWidth), (int)Math.Ceiling(child.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(child);
            rtb.Freeze();
            var n = combo.Items.Count;
            combo.IsDropDownOpen = false;
            return ((BitmapSource)rtb, n);
        });
        Assert.Equal(1 + expected, count);
        Assert.True(bmp.PixelWidth > 0 && bmp.PixelHeight > 0);
        var path = Path.Combine(dir!, $"t11e2-netcard-{tag}-{DateTime.Now:HHmm}.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.True(new FileInfo(path).Length > 0);
    }

    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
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
}
