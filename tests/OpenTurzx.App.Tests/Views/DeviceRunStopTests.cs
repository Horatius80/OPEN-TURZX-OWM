// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// A-042: preview Prev/Next while the theme runs show an OK-only notice instead of being disabled.
[Collection("Views")]
public class DeviceRunStopTests
{
    private const string DeviceId = "dev-1";
    private static readonly string[] ThemeNames = { "1.2_ENGv309", "2.AMD", "3.aorus" };

    private sealed record Page(MainWindow Window, DeviceListViewModel Devices, OpenTurzx.Core.Localization.LocalizationService Loc, FakeDialogService Notices);

    private static Page Open(UiSession ui, string lang)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var notices = new FakeDialogService();
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, ThemeNames[0],
            Array.Empty<ScheduleRowDto>(), HideData: false));
        var source = new FakeDeviceSource(new DeviceInfo(DeviceId, "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var list = new DeviceListViewModel(source, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(source, new FakeThemeLibrary(ThemeNames), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = (MainWindow)ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800, NoticeDialogs = notices });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(0); Settle(window); return true; });
        return new Page(window, list, loc, notices);
    }

    private static void Settle(Window w)
    {
        w.UpdateLayout();
        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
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

    private static ButtonBase Arrow(Window w, string id) =>
        Assert.Single(Walk((FrameworkElement)w.Content).OfType<ButtonBase>(), e => AutomationProperties.GetAutomationId(e) == id);

    private static int ActiveIndex(Window w) => ((ShellModel)w.DataContext).Themes.ActiveIndex;

    private static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Theory]
    [InlineData("DevDetail.Preview.Prev", 2)]
    [InlineData("DevDetail.Preview.Next", 1)]
    public void Running_Arrow_ShiftsTheme_WithoutNotice(string id, int expected)
    {
        using var ui = new UiSession();
        var p = Open(ui, "en");
        ui.Invoke(() =>
        {
            p.Devices.Detail!.ThemeRunning = true;
            Settle(p.Window);
            var arrow = Arrow(p.Window, id);
            Assert.True(arrow.IsEnabled, $"{id} must stay clickable while the theme runs");

            Click(arrow);

            Assert.Equal(expected, ActiveIndex(p.Window));
            Assert.Empty(p.Notices.Requests);
            return true;
        });
    }

    [Theory]
    [InlineData("DevDetail.Preview.Prev", 2)]
    [InlineData("DevDetail.Preview.Next", 1)]
    public void Stopped_Arrow_ShiftsTheme_WithoutNotice(string id, int expected)
    {
        using var ui = new UiSession();
        var p = Open(ui, "en");
        ui.Invoke(() =>
        {
            Assert.False(p.Devices.Detail!.ThemeRunning);

            Click(Arrow(p.Window, id));

            Assert.Equal(expected, ActiveIndex(p.Window));
            Assert.Empty(p.Notices.Requests);
            return true;
        });
    }
}
