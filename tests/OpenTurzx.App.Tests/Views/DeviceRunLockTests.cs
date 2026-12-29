// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T931 (user decision 2026-12-25, replaces A-014): the editor entry points work while the theme runs.
[Collection("Views")]
public class DeviceRunLockTests
{
    private const string DeviceId = "dev-1";
    private static readonly string[] ThemeNames = { "1.2_ENGv309", "2.AMD", "3.aorus" };

    private sealed record Page(MainWindow Window, DeviceListViewModel Devices)
    {
        public ShellModel Shell => (ShellModel)Window.DataContext;
    }

    private static Page Open(UiSession ui, string[] themeNames, bool select = true)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, ThemeNames[0],
            Array.Empty<ScheduleRowDto>(), HideData: false));
        var source = new FakeDeviceSource(new[] { new DeviceInfo(DeviceId, "TURZX 88inch", DeviceConnectionState.Connected, 0) });
        var list = new DeviceListViewModel(source, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(source, new FakeThemeLibrary(themeNames), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = (MainWindow)ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800, NoticeDialogs = new FakeDialogService() });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        var page = new Page(window, list);
        ui.Invoke(() =>
        {
            list.Select(select ? 0 : -1); // the window auto-selects the only device
            page.Shell.ThemeFileExists = _ => true;
            Settle(window);
            return true;
        });
        return page;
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

    private static FrameworkElement Need(Window w, string id) =>
        Assert.Single(Walk((FrameworkElement)w.Content).OfType<FrameworkElement>(), e => AutomationProperties.GetAutomationId(e) == id);

    // ButtonAutomationPeer.Invoke defers the click, so each click gets its own dispatcher round-trip.
    private static void Invoke(UiSession ui, Window w, string id)
    {
        ui.Invoke(() =>
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(Need(w, id));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            return true;
        });
        ui.Invoke(() => { Settle(w); return true; });
    }

    private static void AssertMenu(UiSession ui, Window w, bool edit, bool open) => ui.Invoke(() =>
    {
        Assert.Equal(edit, Need(w, "DevDetail.EditMenu.EditCurrent").IsEnabled);
        Assert.Equal(open, Need(w, "DevDetail.EditMenu.Open").IsEnabled);
        return true;
    });

    private static void SetRunning(UiSession ui, Page p, bool running) => ui.Invoke(() =>
    {
        p.Devices.Detail!.ThemeRunning = running;
        Settle(p.Window);
        return true;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditMenu_EnabledWhileStoppedAndRunning(bool running)
    {
        using var ui = new UiSession();
        var p = Open(ui, ThemeNames);
        SetRunning(ui, p, running);

        Invoke(ui, p.Window, "DevDetail.EditMenu.Trigger");

        AssertMenu(ui, p.Window, true, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenListEvent_OpensDropListWhileStoppedAndRunning(bool running)
    {
        using var ui = new UiSession();
        var p = Open(ui, ThemeNames);
        SetRunning(ui, p, running);
        Invoke(ui, p.Window, "DevDetail.EditMenu.Trigger"); // sets the anchor icon of the drop-list

        ui.Invoke(() =>
        {
            p.Shell.Themes.MenuOpenCommand.Execute(null); // event path, bypasses the button state
            Settle(p.Window);
            Assert.True(((ComboBox)Need(p.Window, "DevDetail.Theme.Combo")).IsDropDownOpen);
            Assert.True(p.Shell.EditorPickMode);
            return true;
        });
    }

    [Fact]
    public void StopAfterRun_UnlocksMenu_AndRaisesOncePerTransition()
    {
        using var ui = new UiSession();
        var p = Open(ui, ThemeNames);
        var raised = 0;
        ui.Invoke(() =>
        {
            p.Devices.Detail!.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DeviceDetailViewModel.ThemeRunning)) raised++; };
            return true;
        });

        SetRunning(ui, p, true);
        SetRunning(ui, p, true);
        SetRunning(ui, p, false);
        Invoke(ui, p.Window, "DevDetail.EditMenu.Trigger");

        Assert.Equal(2, raised);
        AssertMenu(ui, p.Window, true, true);
    }

    [Fact]
    public void NoSelectedDevice_GateDoesNotThrow_AndListStaysEnabled()
    {
        using var ui = new UiSession();
        var p = Open(ui, ThemeNames, select: false);

        ui.Invoke(() =>
        {
            Assert.Null(p.Devices.Detail);
            Assert.True(p.Shell.CanOpenFromList);
            return true;
        });
    }

    [Fact]
    public void EmptyThemeList_StoppedKeepsOpenDisabled()
    {
        using var ui = new UiSession();
        var p = Open(ui, Array.Empty<string>());

        Invoke(ui, p.Window, "DevDetail.EditMenu.Trigger");

        ui.Invoke(() =>
        {
            Assert.False(Need(p.Window, "DevDetail.EditMenu.Open").IsEnabled);
            return true;
        });
    }
}
