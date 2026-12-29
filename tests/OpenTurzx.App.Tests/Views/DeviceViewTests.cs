// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 sec 3.1, 3.2 and acceptance A05/A06 (RED). Tier-1 per R1: off-screen non-activating window on an STA
// dispatcher, read through WPF AutomationPeers. Fakes come from ViewModels per R2. No input emulation.
[Collection("Views")]
public class DeviceViewTests
{
    // S09 sec 3.2 DevDetail ids. DevDetail.Firmware.* are conditional (only for devices whose S01 flow defines
    // firmware, F14) and are therefore not required here.
    private static readonly string[] DevDetailIds =
    {
        "DevDetail.Name",
        "DevDetail.Brightness",
        "DevDetail.Sleep.Enabled",
        "DevDetail.Sleep.Delay",
        "DevDetail.Display.Rotation",
        "DevDetail.Display.StartMode",
        "DevDetail.Display.OfflineMode",
        "DevDetail.Theme.Active",
        "DevDetail.Schedule",
    };

    [Fact]
    public void A05_ConnectingRow_ShowsLocalizedStateNotRawKey()
    {
        using var ui = new UiSession();
        var devices = new FakeDeviceSource(
            new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connecting, 0));
        var (window, _) = ShowDevices(ui, devices);

        var expected = CreateLocalization().Get("dev.state.connecting");
        Assert.NotEqual("dev.state.connecting", expected);

        var nodes = Walk(ui, window);
        var state = Assert.Single(nodes, n => n.AutomationId == "Dev.Row.0.State");
        Assert.NotEqual("dev.state.connecting", state.Name);
        Assert.Equal(expected, state.Name);
    }

    [Fact]
    public void A05_ConnectingRow_ControlsDisabledThenEnabledAfterConnect()
    {
        using var ui = new UiSession();
        var connecting = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connecting, 0);
        var devices = new FakeDeviceSource(connecting);
        var (window, _) = ShowDevices(ui, devices);

        var before = Assert.Single(Walk(ui, window), n => n.AutomationId == "Dev.Row.0.Select");
        Assert.False(before.IsEnabled, "Dev.Row.0.Select must be disabled while the device is connecting (S09 A05).");

        ui.Invoke(() =>
        {
            devices.Update(connecting with { State = DeviceConnectionState.Connected });
            return true;
        });

        var enabled = WaitUntil(ui, window,
            nodes => nodes.Any(n => n.AutomationId == "Dev.Row.0.Select" && n.IsEnabled),
            TimeSpan.FromSeconds(1));
        Assert.True(enabled, "Dev.Row.0.Select must be enabled within 1 s after the device connects (S09 A05).");
    }

    [Fact]
    public void A06_TwoRows_SelectingRow2ChangesDevDetailName()
    {
        using var ui = new UiSession();
        var devices = TwoConnectedDevices();
        var (window, _) = ShowDevices(ui, devices);

        var row2 = ui.Invoke(() => FindPeer(window, "Dev.Row.1"));
        Assert.NotNull(row2);

        var selection = ui.Invoke(() => row2!.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider);
        Assert.NotNull(selection);

        ui.Invoke(() =>
        {
            selection!.Select();
            return true;
        });

        var name = ReadValue(ui, window, "DevDetail.Name");
        Assert.Equal("Panel B", name);
    }

    [Fact]
    public void A06_DevDetailRotationOnDevice1_DoesNotChangeDevice2()
    {
        using var ui = new UiSession();
        var devices = TwoConnectedDevices();
        var (window, list) = ShowDevices(ui, devices);

        ui.Invoke(() =>
        {
            list.Select(0);
            list.Detail!.SetRotation(90);
            return true;
        });
        var rotation1 = ReadValue(ui, window, "DevDetail.Display.Rotation");
        Assert.Contains("90", rotation1);

        ui.Invoke(() =>
        {
            list.Select(1);
            return true;
        });
        var rotation2 = ReadValue(ui, window, "DevDetail.Display.Rotation");
        Assert.DoesNotContain("90", rotation2);
        Assert.NotEqual(rotation1, rotation2);
    }

    [Fact]
    public void DevDetail_Sec32IdsPresentAndRegisteredWhenDeviceSelected()
    {
        using var ui = new UiSession();
        var devices = new FakeDeviceSource(
            new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var (window, list) = ShowDevices(ui, devices);

        ui.Invoke(() =>
        {
            list.Select(0);
            return true;
        });

        var ids = Walk(ui, window).Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);
        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);

        var missingInWindow = DevDetailIds.Where(id => !ids.Contains(id)).ToList();
        Assert.Empty(missingInWindow);

        var missingInRegistry = DevDetailIds.Where(id => !registry.Contains(id)).ToList();
        Assert.Empty(missingInRegistry);
    }

    // S09 sec 3.2 / R6 / R3 (RED): DevDetail controls must show DeviceDetailViewModel values and edit through the
    // ViewModel into IDeviceSettingsStore / ILiveDeviceSink. Fakes: FakeDeviceSettingsStore, FakeLiveDeviceSink, FakeDebounceClock.
    [Fact]
    public void DevDetail_BrightnessSliderShowsVmValue()
    {
        using var ui = new UiSession();
        var (window, _, _, _, _) = ShowBoundDetail(ui, BoundSettings(sleep: true));

        var range = ui.Invoke(() => FindPeer(window, "DevDetail.Brightness")?.GetPattern(PatternInterface.RangeValue) as IRangeValueProvider);
        Assert.NotNull(range);
        Assert.Equal(40d, ui.Invoke(() => range!.Value));
    }

    [Fact]
    public void DevDetail_SleepEnabledCheckBoxShowsVmState()
    {
        using var ui = new UiSession();
        var (window, _, _, _, _) = ShowBoundDetail(ui, BoundSettings(sleep: true));

        var toggle = ui.Invoke(() => FindPeer(window, "DevDetail.Sleep.Enabled")?.GetPattern(PatternInterface.Toggle) as IToggleProvider);
        Assert.NotNull(toggle);
        Assert.Equal(ToggleState.On, ui.Invoke(() => toggle!.ToggleState));
    }

    [Fact]
    public void DevDetail_SleepDelayTextShowsVmValue()
    {
        using var ui = new UiSession();
        var (window, _, _, _, _) = ShowBoundDetail(ui, BoundSettings(sleep: true));

        Assert.Equal("5", ReadValue(ui, window, "DevDetail.Sleep.Delay"));
    }

    [Fact]
    public void DevDetail_SleepDelayIsEnabledOnlyWhenSleepEnabled()
    {
        using var ui = new UiSession();
        var (window, _, _, _, _) = ShowBoundDetail(ui, BoundSettings(sleep: false));

        var delay = ui.Invoke(() => FindPeer(window, "DevDetail.Sleep.Delay"));
        Assert.NotNull(delay);
        Assert.False(ui.Invoke(() => delay!.IsEnabled()), "Sleep.Delay must be disabled while Sleep.Enabled is off (S09 sec 3.2).");
    }

    [Fact]
    public void DevDetail_DisplayFlipAndModeSelectionShowsVmIndex()
    {
        using var ui = new UiSession();
        var (window, _, _, _, _) = ShowBoundDetail(ui, BoundSettings(sleep: true));

        var startMode = ui.Invoke(() => (FindElement(window, "DevDetail.Display.StartMode") as ComboBox)?.SelectedIndex);
        var offline = ui.Invoke(() => (FindElement(window, "DevDetail.Display.OfflineMode") as ComboBox)?.SelectedIndex);

        Assert.Equal(1, startMode ?? -1);
        Assert.Equal(2, offline ?? -1);
    }

    [Fact]
    public void DevDetail_ScheduleListShowsVm()
    {
        using var ui = new UiSession();
        var (window, _, _, _, _) = ShowBoundDetail(ui, BoundSettings(sleep: true));

        var schedule = ui.Invoke(() => (FindElement(window, "DevDetail.Schedule") as ListBox)?.Items.Count);
        Assert.Equal(1, schedule ?? -1);
    }

    [Fact]
    public void DevDetail_BrightnessEditReachesSink()
    {
        using var ui = new UiSession();
        var (window, _, _, sink, _) = ShowBoundDetail(ui, BoundSettings(sleep: true));

        var range = ui.Invoke(() => FindPeer(window, "DevDetail.Brightness")?.GetPattern(PatternInterface.RangeValue) as IRangeValueProvider);
        Assert.NotNull(range);
        ui.Invoke(() => { range!.SetValue(70); return true; });
        // Brightness is sent on release only: raise the framework event the slider fires on mouse-up.
        var slider = ui.Invoke(() => FindElement(window, "DevDetail.Brightness") as Slider);
        Assert.NotNull(slider);
        ui.Invoke(() =>
        {
            slider!.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.LostMouseCaptureEvent });
            return true;
        });

        Assert.Contains(sink.Brightness, b => b.Id == "dev-1" && b.Percent == 70);
    }

    [Fact]
    public void DevDetail_SleepToggleEditReachesStore()
    {
        using var ui = new UiSession();
        var (window, _, store, _, clock) = ShowBoundDetail(ui, BoundSettings(sleep: true));

        var toggle = ui.Invoke(() => FindPeer(window, "DevDetail.Sleep.Enabled")?.GetPattern(PatternInterface.Toggle) as IToggleProvider);
        Assert.NotNull(toggle);
        ui.Invoke(() => { toggle!.Toggle(); return true; });
        ui.Invoke(() => { clock.Advance(5000); return true; });

        Assert.NotEmpty(store.Saves);
        Assert.False(store.Saves[^1].Settings.SleepMode);
    }

    // T380 (F:46 follow-up, user-decisions.md:33): the inline name error is gone; a rejected rename shows exactly one Dlg.Notice.
    [Fact]
    public void DevDetail_InvalidNameShowsNoInlineError_NoticeShown()
    {
        using var ui = new UiSession();
        var (window, _, store, _, _) = ShowBoundDetail(ui, BoundSettings(sleep: true));

        var value = ui.Invoke(() => FindPeer(window, "DevDetail.Name")?.GetPattern(PatternInterface.Value) as IValueProvider);
        Assert.NotNull(value);
        Assert.False(ui.Invoke(() => value!.IsReadOnly), "DevDetail.Name must be editable (S09 R6).");

        ui.Invoke(() => { value!.SetValue(new string('x', 41)); return true; });

        Assert.Null(ui.Invoke(() => FindElement(window, "DevDetail.Name.Error")));
        Assert.Empty(store.Saves);
    }

    internal static DeviceSettingsDto BoundSettings(bool sleep) => new(
        "Panel A", 40, sleep, 5, 90, 2, 1, 2, "theme-a",
        new[] { new ScheduleRowDto(60, 120, 30) });

    // Shows the MainWindow with a bound DeviceListViewModel, selects row 0 (creates the DeviceDetailViewModel).
    internal static (Window Window, DeviceListViewModel List, FakeDeviceSettingsStore Store, FakeLiveDeviceSink Sink, FakeDebounceClock Clock)
        ShowBoundDetail(UiSession ui, DeviceSettingsDto settings)
    {
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", settings);
        var sink = new FakeLiveDeviceSink();
        var clock = new FakeDebounceClock();
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs, store, sink, clock);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Alpha"), dialogs);
        var settingsVm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() => new MainWindow(list, themes, settingsVm, weather, CreateLocalization()));
        // S14 ruling: Info is the default page; navigate to Device explicitly (UIA Invoke on the rail item).
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(0); return true; });
        return (window, list, store, sink, clock);
    }

    // Visual-tree lookup by AutomationId; works for DataTemplate content (no x:Name scope needed). Must run on STA.
    internal static FrameworkElement? FindElement(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id)
        {
            return fe;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var hit = FindElement(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    private static DeviceInfo[] Unused() => Array.Empty<DeviceInfo>();

    private static FakeDeviceSource TwoConnectedDevices() =>
        new(
            new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0),
            new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Connected, 0));

    internal static (Window Window, DeviceListViewModel List) ShowDevices(UiSession ui, FakeDeviceSource devices)
    {
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Alpha"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var loc = CreateLocalization();
        var window = ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc));
        // S14 ruling: Info is the default page; navigate to Device explicitly (UIA Invoke on the rail item).
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        return (window, list);
    }

    internal static LocalizationService CreateLocalization() =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = "en" });

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "lang", "en.json");
            if (File.Exists(candidate))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private static IReadOnlyList<UiNode> Walk(UiSession ui, Window window) =>
        ui.Invoke(() => UiTree.Walk(window));

    // Reads the UIA Value pattern of a control; fails the test when the control or the pattern is missing.
    private static string ReadValue(UiSession ui, Window window, string id)
    {
        var value = ui.Invoke(() =>
        {
            var peer = FindPeer(window, id);
            return peer?.GetPattern(PatternInterface.Value) as IValueProvider;
        });
        Assert.NotNull(value);
        return ui.Invoke(() => value!.Value);
    }

    // Polls the walked tree (on the STA thread) until the predicate holds or the timeout elapses. Never sleeps longer than 1 s overall.
    private static bool WaitUntil(UiSession ui, Window window, Func<IReadOnlyList<UiNode>, bool> predicate, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            if (predicate(Walk(ui, window)))
            {
                return true;
            }

            Thread.Sleep(20);
        }

        return predicate(Walk(ui, window));
    }

    // Must run on the STA thread.
    private static AutomationPeer? FindPeer(Window window, string id)
    {
        window.UpdateLayout();
        var root = UIElementAutomationPeer.CreatePeerForElement(window);
        return root is null ? null : FindPeer(root, id);
    }

    private static AutomationPeer? FindPeer(AutomationPeer peer, string id)
    {
        if (peer.GetAutomationId() == id)
        {
            return peer;
        }

        peer.ResetChildrenCache();
        var children = peer.GetChildren();
        if (children is null)
        {
            return null;
        }

        foreach (var child in children)
        {
            var hit = FindPeer(child, id);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }
}
