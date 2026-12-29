// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 A15 keyboard (tier 1). Keys are delivered as routed KeyDown events and KeyBinding commands on the
// off-screen, non-activating STA harness. No SendKeys, keybd_event or other OS input emulation.
[Collection("Views")]
public class KeyboardA15Tests
{
    private const int MaxTabSteps = 64;
    private const string ConfirmTitleKey = "dlg.confirm.delete.btn";
    private const string ConfirmMessageKey = "dlg.confirm.delete.msg";

    [Fact]
    [Trait("Category", "Activation")]
    public void Tab_FromFirstNav_VisitsEveryDevicePageStopOnceAndReturnsToStart()
    {
        using var ui = new UiSession();
        var window = ShowDeviceWindow(ui);
        // S14 ruling: Info is the default page; navigate to Device explicitly before the Device-page Tab walk.
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        InvokeControl(ui, window, "Dev.Row.0.Select");

        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        var (expected, start) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var ids = new List<string>();
            CollectTabStops(window, registry, ids);
            return (ids.Distinct(StringComparer.Ordinal).ToList(), FindVisual(window, "Nav.Info") as UIElement);
        });

        Assert.NotNull(start);
        Assert.True(expected.Count >= 5, $"Tab-stop set must not be vacuous; found: {string.Join(", ", expected)}");
        Assert.Contains("Nav.Info", expected);
        Assert.Contains("Dev.Refresh", expected);

        var visits = new List<string>();
        var returned = ui.Invoke(() =>
        {
            // Rail footer hyperlinks are ContentElements (Tab cannot leave them via MoveFocus); this walk covers the Nav/Dev/DevDetail stops only.
            foreach (var link in LogicalDescendants(window).OfType<System.Windows.Documents.Hyperlink>())
            {
                link.Focusable = false;
            }

            start!.Focus();
            var current = (DependencyObject?)Keyboard.FocusedElement;
            visits.Add(AutomationProperties.GetAutomationId(start!) ?? string.Empty);
            for (var step = 0; step < MaxTabSteps; step++)
            {
                if (current is not UIElement from)
                {
                    return false;
                }

                from.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                current = Keyboard.FocusedElement as DependencyObject;
                if (current is null)
                {
                    return false;
                }

                if (ReferenceEquals(current, start))
                {
                    return true;
                }

                visits.Add(AutomationProperties.GetAutomationId(current) ?? string.Empty);
            }

            return false;
        });

        Assert.True(returned, $"Tab must return to Nav.Info within {MaxTabSteps} steps (no focus trap). Visited: {string.Join(", ", visits)}");

        var identified = visits.Where(id => id.Length > 0).ToList();
        var missing = expected.Where(id => !identified.Contains(id, StringComparer.Ordinal)).ToList();
        Assert.Empty(missing);

        var duplicates = identified.GroupBy(id => id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(duplicates);
    }

    [Fact]
    public void Esc_ClosesDlgConfirmWithCancelResult()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = ui.ShowOffscreen(() => DialogWindow.Create(
            new ConfirmRequest("Dlg.Confirm", ConfirmTitleKey, ConfirmMessageKey, DialogButton.Cancel), loc));

        RaiseEscape(ui, window);

        var (visible, result) = ui.Invoke(() => (window.IsVisible, ((DialogWindow)window).Result));
        Assert.False(visible, "Esc must close Dlg.Confirm (A15).");
        Assert.Equal(DialogButton.Cancel, result);
    }

    [Fact]
    public void Esc_ClosesDlgError()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = ui.ShowOffscreen(() => DialogWindow.Create(
            new ConfirmRequest("Dlg.Error", ConfirmTitleKey, ConfirmMessageKey, DialogButton.Ok), loc));

        RaiseEscape(ui, window);

        var visible = ui.Invoke(() => window.IsVisible);
        Assert.False(visible, "Esc must close Dlg.Error (A15).");
    }

    [Theory]
    [InlineData("Nav.Info", "Ctrl+1")]
    [InlineData("Nav.Settings", "Ctrl+2")]
    public void NavButton_ExposesAcceleratorKeyForUia(string id, string expected)
    {
        using var ui = new UiSession();
        var window = ShowDeviceWindow(ui);

        var accelerator = ui.Invoke(() =>
        {
            var element = FindVisual(window, id);
            Assert.True(element is not null, $"{id} must exist in the MainWindow visual tree.");
            return AutomationProperties.GetAcceleratorKey(element!);
        });

        Assert.Equal(expected, accelerator);
    }

    [Theory]
    [InlineData(Key.D1, "Nav.Info", "Info.Page")]
    [InlineData(Key.D2, "Nav.Settings", "Set.Display.Units")]
    [InlineData(Key.D3, "Nav.SysInfo", "SysInfo.Page")]
    public void CtrlDigit_SwitchesVisiblePage(Key key, string navId, string sentinelId)
    {
        using var ui = new UiSession();
        var window = ShowDeviceWindow(ui);
        // Start on a different page so a switch is observable for every digit.
        InvokeControl(ui, window, key == Key.D1 ? "Nav.Settings" : "Nav.Info");

        var binding = ui.Invoke(() => window.InputBindings
            .OfType<KeyBinding>()
            .FirstOrDefault(b => b.Key == key && b.Modifiers == ModifierKeys.Control));
        Assert.True(binding is not null, $"MainWindow must bind Ctrl+{(int)key - (int)Key.D0} to {navId} (A15).");

        ui.Invoke(() =>
        {
            Assert.True(binding!.Command is not null && binding.Command.CanExecute(binding.CommandParameter));
            binding.Command!.Execute(binding.CommandParameter);
            return true;
        });

        var sentinelVisible = ui.Invoke(() => FindVisual(window, sentinelId) is UIElement e && e.IsVisible);
        Assert.True(sentinelVisible, $"Ctrl+{(int)key - (int)Key.D0} must make {navId}'s page visible ({sentinelId}).");
    }

    private static Window ShowDeviceWindow(UiSession ui)
    {
        var devices = new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) };
        return ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService())));
    }

    // Collects automation ids of visible, enabled, tab-stop elements on the Nav/Dev/DevDetail (Device page) set. Must run on the STA thread.
    private static void CollectTabStops(DependencyObject root, HashSet<string> registry, List<string> ids)
    {
        if (root is UIElement element
            && element.IsVisible
            && element.IsEnabled
            && element.Focusable
            && KeyboardNavigation.GetIsTabStop(element))
        {
            var id = AutomationProperties.GetAutomationId(element);
            if (!string.IsNullOrEmpty(id)
                && registry.Contains(id)
                && (id.StartsWith("Nav.", StringComparison.Ordinal)
                    || id.StartsWith("Dev.", StringComparison.Ordinal)
                    || id.StartsWith("DevDetail.", StringComparison.Ordinal)))
            {
                ids.Add(id);
            }
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            CollectTabStops(VisualTreeHelper.GetChild(root, i), registry, ids);
        }
    }

    private static IEnumerable<object> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            yield return child;
            if (child is DependencyObject d)
            {
                foreach (var g in LogicalDescendants(d)) yield return g;
            }
        }
    }

    // Raises a KeyDown(Escape) routed event on the window itself (no OS input).
    private static void RaiseEscape(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            var source = PresentationSource.FromVisual(window);
            Assert.True(source is not null, "Dialog must have a PresentationSource after Show.");
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, Key.Escape)
            {
                RoutedEvent = Keyboard.KeyDownEvent,
            };
            window.RaiseEvent(args);
            return true;
        });

    private static void InvokeControl(UiSession ui, Window window, string id)
    {
        var invoke = ui.Invoke(() =>
        {
            var element = FindVisual(window, id) as UIElement;
            Assert.True(element is not null, $"{id} must exist in the MainWindow visual tree.");
            return UIElementAutomationPeer.CreatePeerForElement(element!)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        });
        Assert.True(invoke is not null, $"{id} must expose the UIA Invoke pattern (S09 R1).");
        ui.Invoke(() =>
        {
            invoke!.Invoke();
            return true;
        });
    }

    private static DependencyObject? FindVisual(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id)
        {
            return root;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var hit = FindVisual(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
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

        throw new InvalidOperationException("lang/en.json not found above the test binary directory.");
    }
}
