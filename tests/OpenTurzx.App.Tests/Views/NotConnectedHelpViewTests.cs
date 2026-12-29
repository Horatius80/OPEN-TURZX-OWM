// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T244: not-connected help link (rail) and help panel (over the content column).
// Off-screen STA harness (UiSession); clicks go through the UIA Invoke pattern, never OS input.
[Collection("Views")]
public class NotConnectedHelpViewTests
{
    private const string LinkId = "Dev.NotConnected.Link";
    private const string HelpId = "Dev.NotConnected.Help";

    [Fact]
    public void Link_VisibleWithNoDevice_PanelHidden()
    {
        using var ui = new UiSession();
        var (window, _) = ShowMain(ui);

        Assert.True(IsShown(ui, window, LinkId));
        Assert.False(IsShown(ui, window, HelpId));
    }

    [Fact]
    public void Link_HiddenWhenADeviceExists()
    {
        using var ui = new UiSession();
        var (window, _) = ShowMain(ui, new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));

        Assert.False(IsShown(ui, window, LinkId));
    }

    [Fact]
    public void Click_OpensPanel_CloseHidesIt()
    {
        using var ui = new UiSession();
        var (window, devices) = ShowMain(ui);

        Invoke(ui, window, LinkId);
        Assert.True(IsShown(ui, window, HelpId));

        ui.Invoke(() => { devices.CloseNotConnectedHelp(); return true; });
        Assert.False(IsShown(ui, window, HelpId));
    }

    [Fact]
    public void NavItem_ClosesPanel()
    {
        using var ui = new UiSession();
        var (window, _) = ShowMain(ui);

        Invoke(ui, window, LinkId);
        Assert.True(IsShown(ui, window, HelpId));

        Invoke(ui, window, "Nav.Settings");
        Assert.False(IsShown(ui, window, HelpId));
    }

    private static (Window Window, DeviceListViewModel Devices) ShowMain(UiSession ui, params DeviceInfo[] infos)
    {
        var devices = new DeviceListViewModel(new FakeDeviceSource(infos), new FakeDialogService());
        var window = ui.ShowOffscreen(() => new MainWindow(
            devices,
            new ThemeLibraryViewModel(new FakeDeviceSource(infos), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService())));
        return (window, devices);
    }

    private static bool IsShown(UiSession ui, Window window, string id) => ui.Invoke(() =>
    {
        window.UpdateLayout();
        return FindById(window, id) is UIElement { IsVisible: true };
    });

    private static void Invoke(UiSession ui, Window window, string id)
    {
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            var element = Assert.IsAssignableFrom<UIElement>(FindById(window, id));
            var peer = UIElementAutomationPeer.CreatePeerForElement(element);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            return true;
        });
        // UIA Invoke is queued on the dispatcher: drain it before asserting.
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static DependencyObject? FindById(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id) return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        }

        return null;
    }
}
