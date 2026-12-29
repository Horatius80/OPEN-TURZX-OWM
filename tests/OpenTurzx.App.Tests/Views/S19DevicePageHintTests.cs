// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Library;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S19 4.2 / 7: empty Motivy list hint + Import link on the Device page; one-time dismissible auto-import line. Headless, UIA only.
[Collection("Views")]
public class S19DevicePageHintTests
{
    private sealed class CountingImport : IImportWindowOpener
    {
        public int Calls { get; private set; }
        public void ShowImport() => Calls++;
    }

    private static (UiSession Ui, Window Win, ShellModel Shell, CountingImport Import) Build(string[] themes)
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
        var import = new CountingImport();
        var library = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(themes), dialogs, null, null, import, null);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var win = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, library, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, win, "Nav.Device");
        ui.Invoke(() => { list.Select(0); win.UpdateLayout(); return true; });
        return (ui, win, ui.Invoke(() => (ShellModel)win.DataContext!), import);
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
            if (Find(c, id) is { } r) return r;
        }
        return null;
    }

    private static void Flush(UiSession ui, Window w) => ui.Invoke(() => { w.UpdateLayout(); w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    [Fact]
    public void Sec4_2_EmptyList_ShowsHintAndImportLink_HidesCombo_ImportOpensWindow()
    {
        var (ui, w, _, import) = Build(Array.Empty<string>());
        using (ui)
        {
            Assert.Equal(Visibility.Visible, ui.Invoke(() => Find(w, "DevDetail.Theme.EmptyHint")!.IsVisible ? Visibility.Visible : Visibility.Collapsed));
            Assert.False(ui.Invoke(() => Find(w, "DevDetail.Theme.Combo")!.IsVisible));
            ui.Invoke(() => { ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(Find(w, "DevDetail.Theme.EmptyHint.Import")!).GetPattern(PatternInterface.Invoke)).Invoke(); return true; });
            Flush(ui, w);
            Assert.Equal(1, import.Calls);
        }
    }

    [Fact]
    public void Sec4_2_NonEmptyList_NoHint_ComboVisible()
    {
        var (ui, w, _, _) = Build(new[] { "Alpha" });
        using (ui)
        {
            Assert.False(ui.Invoke(() => Find(w, "DevDetail.Theme.EmptyHint")!.IsVisible));
            Assert.True(ui.Invoke(() => Find(w, "DevDetail.Theme.Combo")!.IsVisible));
        }
    }

    [Fact]
    public void Sec7_AutoImportHint_ShownAfterRun_DismissHidesIt_NoModal()
    {
        var (ui, w, shell, _) = Build(new[] { "Alpha" });
        using (ui)
        {
            Assert.False(ui.Invoke(() => Find(w, "Shell.AutoImportHint")!.IsVisible));
            ui.Invoke(() => { shell.SetAutoImportHint(new AutoImportResult(0, 0, 0, 0)); return true; });
            Flush(ui, w);
            Assert.True(ui.Invoke(() => Find(w, "Shell.AutoImportHint")!.IsVisible));
            ui.Invoke(() => { ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(Find(w, "Shell.AutoImportHint.Dismiss")!).GetPattern(PatternInterface.Invoke)).Invoke(); return true; });
            Flush(ui, w);
            Assert.False(ui.Invoke(() => Find(w, "Shell.AutoImportHint")!.IsVisible));
        }
    }
}
