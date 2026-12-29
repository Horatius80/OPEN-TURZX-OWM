// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Transports;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Shell;

[Collection("Views")]
public sealed class MainWindowDesktopModeTests
{
    private static string LangDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return Path.Combine(d!.FullName, "lang");
    }

    private static (MainWindow Window, DeviceListViewModel List) OpenDevicePage(UiSession ui, DeviceInfo info, ThemeMode mode = ThemeMode.Light)
    {
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "cs" });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var store = new FakeDeviceSettingsStore();
        store.Seed(info.Id, new DeviceSettingsDto(info.Name, 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>()));
        var devices = new FakeDeviceSource(info);
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Alpha"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = (MainWindow)ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        return (window, list);
    }

    private static DependencyObject? FindById(DependencyObject root, string id)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (AutomationProperties.GetAutomationId(c) == id) return c;
            if (FindById(c, id) is { } found) return found;
        }
        return null;
    }

    [Fact]
    public void Dm11_SwitchVisibility_And_RotationBrightnessCollapseWhenOn()
    {
        using var ui = new UiSession();
        var (wStd, _) = OpenDevicePage(ui, new DeviceInfo("d1", "Std", DeviceConnectionState.Connected, 0));
        ui.Invoke(() =>
        {
            Assert.Null(FindById(wStd, "DevDetail.Btn.DesktopMode"));
            var sw = Assert.IsAssignableFrom<UIElement>(FindById(wStd, "DevDetail.DesktopMode"));
            Assert.False(sw.IsVisible);
            return true;
        });

        var (wOn, _) = OpenDevicePage(ui, new DeviceInfo("d2", "Cap", DeviceConnectionState.Connected, 0, IsDesktopMode: true));
        ui.Invoke(() =>
        {
            var sw = Assert.IsAssignableFrom<UIElement>(FindById(wOn, "DevDetail.DesktopMode"));
            Assert.Equal(Visibility.Visible, sw.Visibility);
            var rot = Assert.IsAssignableFrom<UIElement>(FindById(wOn, "DevDetail.Display.Rotation"));
            var bri = Assert.IsAssignableFrom<UIElement>(FindById(wOn, "DevDetail.Brightness"));
            var info = Assert.IsAssignableFrom<UIElement>(FindById(wOn, "DevDetail.DesktopMode.ActiveInfo"));
            var exp = Assert.IsAssignableFrom<UIElement>(FindById(wOn, "DevDetail.DesktopMode.ExportLogs"));
            Assert.Equal(Visibility.Collapsed, rot.Visibility);
            Assert.Equal(Visibility.Collapsed, bri.Visibility);
            Assert.Equal(Visibility.Visible, info.Visibility);
            Assert.Equal(Visibility.Visible, exp.Visibility);
            return true;
        });
    }

    [Fact]
    public void Dm11_Dialogs_HaveExpectedStrings_And20sTimeoutReverts()
    {
        using var ui = new UiSession();
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "cs" });
        ui.Invoke(() =>
        {
            var warn = DialogWindow.CreateDesktopWarn(loc);
            Assert.Equal("Dlg.DesktopWarn", AutomationProperties.GetAutomationId(warn));
            Assert.Equal(loc.Get("dev.desktopMode.warnTitle"), warn.Title);
            warn.Close();

            var drv = DialogWindow.CreateDesktopDriverInstall(loc);
            Assert.Equal("Dlg.DesktopDriver", AutomationProperties.GetAutomationId(drv));
            Assert.Equal(loc.Get("dev.desktopMode.driverTitle"), drv.Title);
            drv.Close();

            var failed = DialogWindow.CreateDesktopFailedReturn(loc);
            Assert.Equal("Dlg.DesktopFailed", AutomationProperties.GetAutomationId(failed));
            Assert.Equal(loc.Get("dev.desktopMode.failedTitle"), failed.Title);
            failed.Close();

            var confirm = DialogWindow.CreateDesktop20sConfirm(loc, ThemeMode.Light, seconds: 2, tickInterval: TimeSpan.FromMilliseconds(20));
            UiSession.PlaceOffscreen(confirm);
            confirm.ShowActivated = false;
            confirm.ShowDialog();
            Assert.Equal(DialogButton.Cancel, confirm.Result);
            return true;
        });
    }

    [Fact]
    public async Task Dm11_ExportLogsButton_And_DriverUacCancel_Work()
    {
        using var ui = new UiSession();
        var (w, list) = OpenDevicePage(ui, new DeviceInfo("d2", "Cap", DeviceConnectionState.Connected, 0, IsDesktopCapable: true));
        bool exported = false;
        ui.Invoke(() =>
        {
            w.ExportDesktopLogsOverride = () => exported = true;
            list.Detail!.ExportDesktopLogsCommand.Execute(null);
            return true;
        });
        Assert.True(exported);

        bool probed = false, op150 = false;
        await ui.Invoke(async () =>
        {
            var d = list.Detail!;
            d.WarnBeforeEnableRequested = () => Task.FromResult(false);
            d.IsDriverPresentProbe = () => { probed = true; return false; };
            d.SwitchToDesktopAction = () => { op150 = true; return true; };
            await d.ToggleDesktopModeAsync();
            return true;
        });
        Assert.False(probed);
        Assert.False(op150);
        Assert.False(list.Detail!.DesktopModeIsOn);
    }
}
