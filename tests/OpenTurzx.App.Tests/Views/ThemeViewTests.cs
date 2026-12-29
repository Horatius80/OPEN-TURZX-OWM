// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 sec 6.1 Thm page and acceptance A04/A06/A11 (RED). Tier-1 per R1: off-screen non-activating window on an STA
// dispatcher, read through WPF AutomationPeers. Fakes come from ViewModels per R2. Page switch only via UIA Invoke
// on Nav.Theme. No input emulation, no screen capture.
[Collection("Views")]
public class ThemeViewTests
{
    // S09 sec 6.1 controls on the Thm page. Thm.TargetDevice is conditional (more than one device) and covered by A06.
    private static readonly string[] ThemePageIds =
    {
        "Thm.List",
        "Thm.Search",
        "Thm.Filter.Likes",
        "Thm.Item.0",
        "Thm.Item.0.Select",
        "Thm.Item.0.Like",
        "Thm.Item.0.Broken",
        "Thm.Apply",
        "Thm.Edit",
        "Thm.Duplicate",
        "Thm.Export",
        "Thm.Delete",
        "Thm.Import",
        "Thm.Preview",
    };

    [Fact]
    public void Sec61_ThmIdsAbsentWhileDevPageShown()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowTheme(ui, OneConnectedDevice(), new FakeThemeLibrary("Alpha"), new FakeDialogService());
        // S14 ruling: Info is the default page; navigate to Device explicitly before asserting the Dev page is shown.
        UiNavigation.InvokeControl(ui, window, "Nav.Device");

        var nodes = Walk(ui, window);
        // Non-vacuous guard: the Dev page must be the one in the tree before asserting Thm.* absence.
        Assert.Single(nodes, n => n.AutomationId == "Dev.Refresh");

        var leaked = nodes
            .Select(n => n.AutomationId)
            .Where(id => id.StartsWith("Thm.", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.Empty(leaked);
    }

    private static DeviceInfo[] Unused() => Array.Empty<DeviceInfo>();

    private static FakeDeviceSource OneConnectedDevice() =>
        new(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));

    private static (Window Window, ThemeLibraryViewModel Themes, FakeDialogService Dialogs) ShowTheme(
        UiSession ui,
        FakeDeviceSource devices,
        FakeThemeLibrary library,
        FakeDialogService dialogs)
    {
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, library, dialogs);
        // Selection happens before the window is built so bindings evaluate the real Apply gate.
        themes.SelectTheme(0);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, CreateLocalization()));
        return (window, themes, dialogs);
    }

    private static LocalizationService CreateLocalization() =>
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

    // Polls on the test thread (no UI access) until the predicate holds or the timeout elapses.
    private static bool WaitUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            if (predicate())
            {
                return true;
            }

            Thread.Sleep(20);
        }

        return predicate();
    }
}

// Shared UIA navigation for S09 view tests: finds an automation id via the peer tree and fires its Invoke pattern.
// Used by ThemeViewTests and ShellViewTests. Never sends OS input.
internal static class UiNavigation
{
    public static void InvokeControl(UiSession ui, Window window, string id)
    {
        // OWM look: the Device page has no nav button; it is reached by selecting the first rail device row.
        if (id == "Nav.Device")
        {
            var sel = FindDeviceRow(ui, window);
            if (sel is null)
            {
                // OWM rail has no Nav.Device item (9e6a7f5) and Ctrl+2 is Settings: seed a FAKE device row (S09 A04), never fall back silently.
                SeedFakeDevice(ui, window);
                sel = FindDeviceRow(ui, window)
                    ?? throw new InvalidOperationException("Nav.Device is unreachable: no Rail.DeviceList row even after seeding a fake device (G4/T20c).");
            }

            ui.Invoke(() => { sel.Select(); window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); return true; });
            return;
        }

        var invoke = ui.Invoke(() => FindPeer(window, id)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider);
        Assert.True(invoke is not null, $"{id} must expose the UIA Invoke pattern (S09 R1).");
        ui.Invoke(() =>
        {
            invoke!.Invoke();
            return true;
        });

        // Flush queued Input-priority work (stock ButtonAutomationPeer.Invoke) before the next walk, like a UIA client observing later.
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static ISelectionItemProvider? FindDeviceRow(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var list = FindPeer(window, "Rail.DeviceList");
            list?.ResetChildrenCache();
            return list?.GetChildren()?.FirstOrDefault()?.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
        });

    // Adds one fake device to the window's FakeDeviceSource and raises its Changed event (the fake has no Add API).
    public static void SeedFakeDevice(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            var (list, source) = FakeSource(window);
            list.Add(new DeviceInfo("seed-1", "Seed Panel", DeviceConnectionState.Connected, 0));
            RaiseChanged(source);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return true;
        });

    // Removes every fake device (selected row included) and raises Changed: the DeviceListViewModel rebuild empties rows/detail.
    public static void RemoveFakeDevices(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            var (list, source) = FakeSource(window);
            list.Clear();
            RaiseChanged(source);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return true;
        });

    private static (List<DeviceInfo> List, object Source) FakeSource(Window window)
    {
        const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var shell = window.DataContext ?? throw new InvalidOperationException("MainWindow has no DataContext.");
        var devices = shell.GetType().GetProperty("Devices", F)!.GetValue(shell)!;
        var source = devices.GetType().GetField("_devices", F)!.GetValue(devices)!;
        return ((List<DeviceInfo>)source.GetType().GetField("_devices", F)!.GetValue(source)!, source);
    }

    private static void RaiseChanged(object source) =>
        ((EventHandler?)source.GetType().GetField("Changed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(source))?.Invoke(source, EventArgs.Empty);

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
