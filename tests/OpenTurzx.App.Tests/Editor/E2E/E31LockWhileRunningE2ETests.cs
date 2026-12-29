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
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T541 (S50 E31): editor entry points of the MAIN WINDOW while the screen runs.
// T931 (user decision 2026-12-25, replaces docs/audits/R4a-behaviour.md A-014): they stay usable while running.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E31LockWhileRunningE2ETests
{
    private const string DeviceId = "dev-1";
    private const string Trigger = "DevDetail.EditMenu.Trigger";
    private const string Menu = "DevDetail.EditMenu";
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
            list.Select(select ? 0 : -1);
            page.Shell.ThemeFileExists = _ => true;
            Settle(window);
            return true;
        });
        return page;
    }

    private static void Settle(Window w)
    {
        w.UpdateLayout();
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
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

    private static FrameworkElement? Find(Window w, string id) =>
        Walk((FrameworkElement)w.Content).OfType<FrameworkElement>().SingleOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static FrameworkElement Need(Window w, string id)
    {
        var e = Find(w, id);
        Assert.NotNull(e);
        return e;
    }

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

    private static void SetRunning(UiSession ui, Page p, bool running) => ui.Invoke(() =>
    {
        p.Devices.Detail!.ThemeRunning = running;
        Settle(p.Window);
        return true;
    });

    private static void AssertMenu(UiSession ui, Window w, bool edit, bool open) => ui.Invoke(() =>
    {
        Assert.Equal(edit, Need(w, "DevDetail.EditMenu.EditCurrent").IsEnabled);
        Assert.Equal(open, Need(w, "DevDetail.EditMenu.Open").IsEnabled);
        return true;
    });

    // Records name dialogs instead of showing them modal.
    private static List<Window> CaptureNameDialogs(UiSession ui, Page p)
    {
        var shown = new List<Window>();
        ui.Invoke(() => { p.Window.NameDialogShower = shown.Add; return true; });
        return shown;
    }

    // Clicks the way a user would: editor button, then "New", each only when present and enabled.
    private static void TryNewThroughEditorButton(UiSession ui, Page p)
    {
        if (ui.Invoke(() => Need(p.Window, Trigger).IsEnabled)) Invoke(ui, p.Window, Trigger);
        if (ui.Invoke(() => Find(p.Window, "DevDetail.EditMenu.New") is { IsEnabled: true })) Invoke(ui, p.Window, "DevDetail.EditMenu.New");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditMenu_EnabledWhileStoppedAndRunning(bool running)
    {
        using var ui = new UiSession();
        var p = Open(ui, ThemeNames);
        SetRunning(ui, p, running);

        Invoke(ui, p.Window, Trigger);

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
        Invoke(ui, p.Window, Trigger); // sets the anchor icon of the drop-list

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
    public void EditorButton_WhileStopped_OpensMenu_AndNewAsksForName()
    {
        using var ui = new UiSession();
        var p = Open(ui, ThemeNames);
        var shown = CaptureNameDialogs(ui, p);
        ui.Invoke(() => { Assert.Null(Find(p.Window, Menu)); return true; });

        Invoke(ui, p.Window, Trigger);
        ui.Invoke(() => { Assert.NotNull(Find(p.Window, Menu)); return true; });
        Invoke(ui, p.Window, "DevDetail.EditMenu.New");

        Assert.Single(shown);
    }

    [Fact]
    public void New_WhileRunning_AsksForName()
    {
        using var ui = new UiSession();
        var p = Open(ui, ThemeNames);
        var shown = CaptureNameDialogs(ui, p);
        SetRunning(ui, p, true);

        TryNewThroughEditorButton(ui, p);

        Assert.Single(shown);
    }

    [Fact]
    public void StopAfterRun_UnlocksEntryPoints_AndRaisesOncePerTransition()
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
        Invoke(ui, p.Window, Trigger);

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

        Invoke(ui, p.Window, Trigger);

        ui.Invoke(() =>
        {
            Assert.False(Need(p.Window, "DevDetail.EditMenu.Open").IsEnabled);
            return true;
        });
    }

    [Fact]
    public void MainWindow_Png_Evidence_StoppedAndRunning()
    {
        using var ui = new UiSession();
        var p = Open(ui, ThemeNames);
        var dir = EditorE2EKit.EvidenceDir("E31");

        foreach (var (running, name) in new[] { (false, "e31-stopped-menu-window.png"), (true, "e31-running-menu-window.png") })
        {
            SetRunning(ui, p, running);
            if (ui.Invoke(() => Find(p.Window, Menu) is null)) Invoke(ui, p.Window, Trigger);
            AssertMenu(ui, p.Window, true, true);
            var png = EditorE2EKit.CaptureWindowPng(ui, p.Window, Path.Combine(dir, name));
            Assert.True(new FileInfo(png).Length > 0);
        }
    }
}
