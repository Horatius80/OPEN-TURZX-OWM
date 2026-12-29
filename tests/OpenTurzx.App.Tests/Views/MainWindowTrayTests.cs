// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T312 / A-007: the title-bar minimise button hides the window to the tray (like the X button); tray Show restores it.
[Collection("Views")]
public class MainWindowTrayTests
{
    private static (UiSession Ui, Window Win) Build()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var ui = new UiSession();
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>(), HideData: false));
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var library = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(Array.Empty<string>()), dialogs, null, null, null, null);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var win = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, library, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        return (ui, win);
    }

    [Fact]
    public void Minimize_HidesToTray_NotMinimized_ThenShowRestoresNormal()
    {
        var (ui, win) = Build();
        using (ui)
        {
            Assert.True(ui.Invoke(() => win.IsVisible));
            UiNavigation.InvokeControl(ui, win, "Win.Minimize");
            Assert.False(ui.Invoke(() => win.IsVisible));
            Assert.NotEqual(WindowState.Minimized, ui.Invoke(() => win.WindowState));

            ui.Invoke(() => { win.Show(); return true; });
            Assert.True(ui.Invoke(() => win.IsVisible));
            Assert.Equal(WindowState.Normal, ui.Invoke(() => win.WindowState));
        }
    }
}
