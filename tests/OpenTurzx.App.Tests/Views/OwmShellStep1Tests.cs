// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// OWM look step 1: window 1140x800, 246 px rail, nav = Info + Settings only (Themes/About pages removed).
[Collection("Views")]
public class OwmShellStep1Tests
{
    private static OpenTurzx.Core.Localization.LocalizationService Loc()
    {
        var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = System.IO.Path.Combine(d!.FullName, "lang"), Setting = "en" });
    }

    private static Window Show(UiSession ui) => ui.ShowOffscreen(() =>
    {
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) });
        var list = new DeviceListViewModel(devices, dialogs);
        list.Select(0);
        return new MainWindow(
            list,
            new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z")),
            Loc());
    });

    [Fact]
    public void Window_Is1140x800()
    {
        using var ui = new UiSession();
        var w = Show(ui);
        var (width, height) = ui.Invoke(() => (w.Width, w.Height));
        Assert.Equal(1140, width);
        Assert.Equal(800, height);
    }

    [Fact]
    public void Rail_Is246Wide()
    {
        using var ui = new UiSession();
        var w = Show(ui);
        var rail = ui.Invoke(() => { w.UpdateLayout(); return LayoutChecker.Descendants(w).OfType<RailView>().Single().ActualWidth; });
        Assert.Equal(246, rail);
    }

    [Fact]
    public void Nav_Ids_AreExactlyInfoAndSettings_PlusDeviceRows()
    {
        using var ui = new UiSession();
        var w = Show(ui);
        var ids = ui.Invoke(() =>
        {
            w.UpdateLayout();
            var rail = LayoutChecker.Descendants(w).OfType<RailView>().Single();
            var nav = LayoutChecker.Descendants(rail).OfType<System.Windows.Controls.Button>()
                .Select(AutomationProperties.GetAutomationId).Where(i => i.StartsWith("Nav.", StringComparison.Ordinal)).OrderBy(i => i).ToList();
            var rows = LayoutChecker.Descendants(rail).OfType<System.Windows.Controls.ListBoxItem>().Count();
            return (nav, rows);
        });
        Assert.Equal(new[] { "Nav.Info", "Nav.Settings", "Nav.SysInfo" }, ids.nav);
        Assert.Equal(1, ids.rows);
    }

    [Fact]
    public void RemovedPages_ThemeLibraryAndAbout_AreNotInTheMainWindow()
    {
        using var ui = new UiSession();
        var w = Show(ui);
        var found = ui.Invoke(() => LayoutChecker.Descendants(w).Select(AutomationProperties.GetAutomationId).Where(i => i is "Nav.Theme" or "Nav.About").ToList());
        Assert.Empty(found);
    }

    private sealed class SilentBalloonSink : IBalloonSink
    {
        public void Show(string kind, string text)
        {
        }
    }
}
