// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// T065 (user request 2026-12-03). Window coordinates at 1140x800, dark + light.
[Collection("Views")]
public class T065SettingsCityInputAlignTests
{
    private const double WinW = 1140;
    private const double WinH = 800;

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T065_CityInput_AlignsWithStartupDelayBox(ThemeMode theme)
    {
        WithPage(theme, w =>
        {
            var c = Box(w, "Set.Weather.CityInput");
            var s = Box(w, "Set.General.AutostartDelay");
            // T083 (user request 2026-12-03): Enter city box has the SAME left/right edges and width as the Select city combo (supersedes T065 x943 target).
            var combo = Box(w, "Set.Weather.CityList");
            Near(combo.Left, c.Left, "CityInput left vs Select city combo left");
            Near(combo.Right, c.Right, "CityInput right vs Select city combo right");
            Near(combo.Width, c.Width, "CityInput width vs Select city combo width");
            Near(66, c.Top, "CityInput top");
            Near(39, c.Height, "CityInput height");
        });
    }

    private static void WithPage(ThemeMode theme, Action<Window> body)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = WinW, Height = WinH };
            ThemeManager.Apply(theme, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            return 0;
        });
        ui.Invoke(() => { body(window); return 0; });
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var c in Walk(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return c;
    }

    private static Rect Box(Window w, string id)
    {
        var e = Walk(w).OfType<FrameworkElement>().FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == id);
        Assert.NotNull(e);
        var p = e!.TransformToAncestor(w).Transform(new Point(0, 0));
        return new Rect(p.X, p.Y, e.ActualWidth, e.ActualHeight);
    }

    private static void Near(double expected, double actual, string what) =>
        Assert.True(Math.Abs(expected - actual) <= 1.0, $"{what}: expected {expected} +-1, actual {actual}");
}
