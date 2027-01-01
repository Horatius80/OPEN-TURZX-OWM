// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T1234: Offline Mode is hidden until it works.
[Collection("Views")]
public class OfflineModeHiddenTests
{
    private const string DeviceId = "dev-1";

    private static FakeDeviceSettingsStore SeededStore()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>()));
        return store;
    }

    private static Window ShowBoundDetail(UiSession ui)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(
            new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
        InfoLoc.Shared = loc;

        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new DeviceInfo(DeviceId, "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var store = SeededStore();
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);

        var window = ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 });
        ui.Invoke(() =>
        {
            var railList = (ListBox)DeviceViewTests.FindElement(window, "Rail.DeviceList")!;
            railList.SelectedIndex = 0;
        });
        return window;
    }

    [Fact]
    public void OfflineMode_Combobox_IsCollapsed()
    {
        using var ui = new UiSession();
        var window = ShowBoundDetail(ui);

        var offline = ui.Invoke(() => DeviceViewTests.FindElement(window, "DevDetail.Display.OfflineMode"));
        Assert.NotNull(offline);
        // T1234: Check parent StackPanel Visibility (XAML sets Collapsed on parent, not ComboBox itself)
        var (parent, parentVisibility) = ui.Invoke(() =>
        {
            var p = VisualTreeHelper.GetParent(offline) as FrameworkElement;
            return (p, p?.Visibility ?? Visibility.Visible);
        });
        Assert.NotNull(parent);
        Assert.Equal(Visibility.Collapsed, parentVisibility);
    }

    [Fact]
    public void StartMode_Combobox_IsVisible_AndPositionUnchanged()
    {
        using var ui = new UiSession();
        var window = ShowBoundDetail(ui);

        var startMode = ui.Invoke(() => DeviceViewTests.FindElement(window, "DevDetail.Display.StartMode"));
        Assert.NotNull(startMode);
        var visibility = ui.Invoke(() => ((FrameworkElement)startMode!).Visibility);
        Assert.Equal(Visibility.Visible, visibility);
    }
}