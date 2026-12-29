// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 sec 4 Set page ids (4.1-4.7) and A07/A08 view-level binding, driven through UIA patterns
// on the tier-1 STA harness (R1/R2). No input emulation, no screen capture.
[Collection("Views")]
public class SettingsViewTests
{
    // sec 4.1-4.7 control ids still present after S32 removals.
    private static readonly string[] SetControlIds =
    {
        "Set.General.Autostart", "Set.General.AutostartDelay", "Set.Update.Enabled",
        "Set.General.MsgOnBoot",
        "Set.Display.Units", 
        "Set.Sensors.Netcard", "Set.Sensors.CpuTemp", "Set.Sensors.CpuUsage",
        "Set.Sensors.HideDisks",
    };

    // S33 item 11: the General/Update section cards are gone (language -> Language & Weather window, update -> Update window).
    private static readonly string[] SectionIds = Array.Empty<string>();

    // S32 sec D REMOVE batch 1: these Settings options are gone (fixed behaviour). RED until GREEN removes them.
    private static readonly string[] S32RemovedBatch1Ids =
    {
        "Set.Weather.Status", "Set.Weather.Open", "Set.General.OpenFolder", "Set.Logging.Level",
        "Set.Logging.OpenFolder", "Set.Display.CustomColors", "Set.Display.CustomColors.Error", "Set.General.ImportOld",
    };

    [Fact]
    public void S32_RemovedBatch1Ids_AbsentFromSettingsView()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui, NewSettings(new FakeAppSettingsStore(), new FakeDialogService()), new FakeDialogService());
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");

        var ids = Walk(ui, window).Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);
        // Guard against a vacuous pass: the Settings page must be populated with kept controls.
        Assert.Contains("Set.General.Autostart", ids);
        Assert.Contains("Set.Sensors.Netcard", ids);

        var uiaPresent = S32RemovedBatch1Ids.Where(ids.Contains).ToList();
        Assert.Empty(uiaPresent);

        var visualPresent = ui.Invoke(() => S32RemovedBatch1Ids.Where(id => DeviceViewTests.FindElement(window, id) is not null).ToList());
        Assert.Empty(visualPresent);
    }

    // S32 sec D REMOVE batch 2: FPS section (automatic when a theme/view uses FPS), Safe mode + sensors status,
    // Library radios/folder/Browse/Import again (fixed AppData theme folder). RED until GREEN removes them.
    private static readonly string[] S32RemovedBatch2Ids =
    {
        "Set.Fps.Mode", "Set.Fps.PinExe", "Set.Fps.PinExe.Error", "Set.Fps.IgnoreBrowsers", "Set.Fps.IgnoreList",
        "Set.Fps.IgnoreList.Error", "Set.Fps.Status", "Set.Fps.Enable", "Set.Fps.Retry",
        "Set.Sensors.SafeMode", "Set.Sensors.Status",
        "Set.Library.Mode.App", "Set.Library.Mode.Appdata", "Set.Library.Mode.Custom", "Set.Library.LibraryDir",
        "Set.Library.LibraryDir.Error", "Set.Library.Browse", "Set.Library.ImportAgain", "Set.Library.ImportAgain.Result",
    };

    [Fact]
    public void S32_RemovedBatch2Ids_AbsentFromSettingsView()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui, NewSettings(new FakeAppSettingsStore(), new FakeDialogService()), new FakeDialogService());
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");

        var ids = Walk(ui, window).Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);
        // Guard against a vacuous pass: the Settings page must be populated with kept controls.
        Assert.Contains("Set.General.Autostart", ids);
        Assert.Contains("Set.Sensors.Netcard", ids);

        var uiaPresent = S32RemovedBatch2Ids.Where(ids.Contains).ToList();
        Assert.Empty(uiaPresent);

        var visualPresent = ui.Invoke(() => S32RemovedBatch2Ids.Where(id => DeviceViewTests.FindElement(window, id) is not null).ToList());
        Assert.Empty(visualPresent);
    }

    [Fact]
    public void Sec4_SetIdsAbsentOnDevPage_ThenPresentAndRegisteredAfterNav()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui, NewSettings(new FakeAppSettingsStore(), new FakeDialogService()), new FakeDialogService());

        var devNodes = Walk(ui, window);
        var leaked = devNodes
            .Select(n => n.AutomationId)
            .Where(id => id.StartsWith("Set.", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.Empty(leaked);

        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        var nodes = Walk(ui, window);
        var ids = nodes.Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);

        // Section cards are Borders (no UIA peer): anchors are checked in the visual tree.
        var sectionsMissing = ui.Invoke(() => SectionIds.Where(id => DeviceViewTests.FindElement(window, id) is null).ToList());
        Assert.Empty(sectionsMissing);

        var required = SectionIds.Concat(SetControlIds).ToList();
        var missing = SetControlIds.Where(id => !ids.Contains(id)).ToList();
        Assert.Empty(missing);

        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        var unregistered = required.Where(id => !registry.Contains(id)).ToList();
        Assert.Empty(unregistered);
    }

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id)
            {
                return fe;
            }

            if (FindById(child, id) is { } hit)
            {
                return hit;
            }
        }

        return null;
    }

    private static SettingsViewModel NewSettingsWithShell(IAppSettingsStore store, FakeDialogService dialogs, IShellActions shell) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), dialogs, null, shell);

    private static bool EnabledOf(UiSession ui, Window window, string id)
    {
        var node = Walk(ui, window).SingleOrDefault(n => string.Equals(n.AutomationId, id, StringComparison.Ordinal));
        Assert.NotNull(node);
        return node!.IsEnabled;
    }

    private static IInvokeProvider InvokeOf(Window window, string id)
    {
        var invoke = FindPeerOrFail(window, id).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.True(invoke is not null, $"{id} must expose the UIA Invoke pattern (S09 R1).");
        return invoke!;
    }

    private sealed class FakeShell : IShellActions
    {
        public List<string> Calls { get; } = new();

        public void ImportOld() => Calls.Add(nameof(ImportOld));
        public void OpenSettingsFolder() => Calls.Add(nameof(OpenSettingsFolder));
        public void RetryFpsHelper() => Calls.Add(nameof(RetryFpsHelper));
        public void CheckUpdateNow() => Calls.Add(nameof(CheckUpdateNow));
        public void OpenLogFolder() => Calls.Add(nameof(OpenLogFolder));
        public void OpenWeather() => Calls.Add(nameof(OpenWeather));
        public void OpenProjectPage() { }
    }

    // S09 TH2: Set.General.Theme is a registered, named control placed right after Set.General.Language.
    [Fact]
    public void TH2_SetGeneralTheme_RegisteredNamedAndPlacedAfterLanguage()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService();
        var vm = NewSettings(new FakeAppSettingsStore(), dialogs);
        var window = ShowMain(ui, vm, dialogs);
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        FlushUi(ui, window);

        var ids = Walk(ui, window)
            .Where(n => !string.IsNullOrEmpty(n.AutomationId))
            .ToList();
        // S21: theme choice is three radios (Light, Dark, Auto/System) in that order.
        var radioIds = new[] { "Set.General.Theme.Light", "Set.General.Theme.Dark", "Set.General.Theme.System" };
        var order = ids.Select(n => n.AutomationId).ToList();
        foreach (var id in radioIds)
        {
            var node = Assert.Single(ids, n => n.AutomationId == id);
            Assert.False(string.IsNullOrWhiteSpace(node.Name));
            Assert.Contains(id, UiIdRegistry.LoadAll());
        }

        var idx = radioIds.Select(id => order.IndexOf(id)).ToList();
        Assert.True(idx[0] < idx[1] && idx[1] < idx[2], "Theme radios must be ordered Light, Dark, Auto.");
    }

    // S32 D: General page has no Start-minimized / Close-exits controls (start always in tray, X hides).
    [Fact]
    public void S32_GeneralSection_HasNoStartMinimizedOrCloseExitsControls()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui, NewSettings(new FakeAppSettingsStore(), new FakeDialogService()), new FakeDialogService());

        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        var ids = Walk(ui, window).Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("Set.General.Autostart", ids); // non-vacuous: General page is populated

        var removed = new[] { "Set.General.StartMinimized", "Set.General.CloseExits" };
        var present = removed
            .Where(id => ids.Contains(id) || ui.Invoke(() => DeviceViewTests.FindElement(window, id) is not null))
            .ToList();
        Assert.Empty(present);
    }

    // S32 D: X hides the main window to tray; it never closes it (process keeps running until tray Exit).
    [Fact]
    public void S32_WindowClose_HidesToTray_DoesNotCloseWindow()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui, NewSettings(new FakeAppSettingsStore(), new FakeDialogService()), new FakeDialogService());
        bool closedRaised = false;
        ui.Invoke(() => { window.Closed += (_, _) => closedRaised = true; return true; });

        ui.Invoke(() => { window.Close(); return true; });
        bool visible = ui.Invoke(() => window.IsVisible);

        Assert.False(closedRaised, "X must hide the window to tray, not close it.");
        Assert.False(visible, "X must leave the window hidden (tray keeps the process).");
    }

    private static SettingsViewModel NewSettings(IAppSettingsStore store, FakeDialogService dialogs) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), dialogs);

    private static Window ShowMain(UiSession ui, SettingsViewModel settings, FakeDialogService dialogs)
    {
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var devices = new DeviceListViewModel(none, dialogs);
        var themes = new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        return ui.ShowOffscreen(() => new MainWindow(devices, themes, settings, weather, CreateLocalization()));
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

    private static void SetValue(Window window, string id, string value)
    {
        var provider = FindPeerOrFail(window, id).GetPattern(PatternInterface.Value) as IValueProvider;
        Assert.True(provider is not null, $"{id} must expose the UIA Value pattern (S09 R1).");
        provider!.SetValue(value);
    }

    private static IToggleProvider ToggleOf(Window window, string id)
    {
        var toggle = FindPeerOrFail(window, id).GetPattern(PatternInterface.Toggle) as IToggleProvider;
        Assert.True(toggle is not null, $"{id} must expose the UIA Toggle pattern (S09 R1).");
        return toggle!;
    }

    // Must run on the STA thread.
    private static AutomationPeer FindPeerOrFail(Window window, string id)
    {
        var peer = FindPeer(window, id);
        Assert.True(peer is not null, $"{id} must be present on the Set page (S09 sec 4).");
        return peer!;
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

    private static void FlushUi(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });

    private static IReadOnlyList<UiNode> Walk(UiSession ui, Window window) =>
        ui.Invoke(() => UiTree.Walk(window));
}
