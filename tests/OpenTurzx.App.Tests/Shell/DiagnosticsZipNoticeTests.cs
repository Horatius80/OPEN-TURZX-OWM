// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T1248: a failed log export must tell the user, a good one stays silent.
[Collection("Views")]
public sealed class DiagnosticsZipNoticeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("otx-zip-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private FakeDialogService Export(string zip)
    {
        using var ui = new UiSession();
        var notices = new FakeDialogService();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
        var dialogs = new FakeDialogService();
        var source = new FakeDeviceSource();
        var list = new DeviceListViewModel(source, dialogs, new FakeDeviceSettingsStore(), new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(source, new FakeThemeLibrary(), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = (MainWindow)ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800, NoticeDialogs = notices });
        ui.Invoke(() =>
        {
            window.ExportDesktopLogsTo(_dir, zip);
            return true;
        });
        return notices;
    }

    [Fact]
    public void FailedExport_ShowsNotice()
    {
        var notices = Export(Path.Combine(_dir, "missing", "logs.zip"));
        var request = Assert.Single(notices.Requests);
        Assert.Contains("set.log.error", request.ToString());
    }

    [Fact]
    public void GoodExport_ShowsNothing()
    {
        File.WriteAllText(Path.Combine(_dir, "app-1.log"), "x");
        var zip = Path.Combine(_dir, "logs.zip");
        var notices = Export(zip);
        Assert.True(File.Exists(zip));
        Assert.Empty(notices.Requests);
    }
}
