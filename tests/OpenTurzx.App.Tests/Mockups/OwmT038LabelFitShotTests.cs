// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// S33 REAL app capture: MainWindow Settings page, cs, 1140x800, fans popup closed, RenderTargetBitmap of the window root.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>. The "nobtn" variant collapses Galerie/Aktualizace in the shot only.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmT038LabelFitShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";

    [Fact] public void Shot_T038_Fr() => Shot("fr");
    [Fact] public void Shot_T038_De() => Shot("de");

    private static void Shot(string lang)
    {
        var mode = ThemeMode.Dark; var file = "T038-settings-" + lang + ".png"; bool hideButtons = lang.Length == 0;
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"set {EnvVar}");
        Directory.CreateDirectory(dir!);
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, new Fans());
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        var bmp = ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (hideButtons)
            {
                foreach (var id in new[] { "Set.General.Gallery", "Set.Update.Enabled" })
                    Find(window, id)!.Visibility = Visibility.Collapsed;
            }
            window.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(window);
            rtb.Freeze();
            return (BitmapSource)rtb;
        });
        var info = ui.Invoke(() => { var b = Find(window, "Set.ClearCache") as Button; return b is null ? "missing" : $"{lang} btn={b.ActualWidth:F1} content={(b.Content as FrameworkElement)?.ActualWidth:F1} text={b.Content}"; });
        File.WriteAllText(Path.Combine(dir!, "T038-fit-" + lang + ".txt"), info);
        Assert.DoesNotContain("missing", info);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(dir!, file));
        enc.Save(fs);
        Assert.True(new FileInfo(Path.Combine(dir!, file)).Length > 0);
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var f = Find(c, id);
            if (f is not null) return f;
        }
        return null;
    }

    private sealed class Fans : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => new[] { "cpu.fan", "fan.cpuopt", "fan.pump", "fan.case1", "fan.case2", "fan.case3" };
    }
}
