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
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 sec 5 Weather dialog (Wx; F08, F25) on the tier-1 STA harness. The window type is resolved by name
// so the suite compiles before the dev creates OpenTurzx.App.Views.WeatherWindow (RED). No input emulation,
// no screen capture, no ShowDialog. Off-screen non-activating window only.
[Collection("Views")]
public class WeatherViewTests
{
    private const string WindowTypeName = "OpenTurzx.App.Views.WeatherWindow";
    private const string StoredKeyName = "weather.apiKey";
    private const string StoredKey = "wxsecret0123456789";

    // T081 (CEO 2026-12-03): the 4 Wx.City ids are retired (city lives in Settings); the window follows the old card.
    // sec 5 control ids (sec 1.1 Wx row, sec 5 controls list).
    private static readonly string[] WxIds =
    {
        "Wx.Key", "Wx.Key.Reveal", "Wx.Key.Test", "Wx.Key.Clear",
        "Wx.Refresh",
        "Wx.Status", "Wx.Save", "Wx.Cancel",
    };

    // Interactive subset (A25: no unnamed interactive element). Wx.Status (label) excluded.
    private static readonly string[] WxInteractiveIds =
    {
        "Wx.Key", "Wx.Key.Reveal", "Wx.Key.Test", "Wx.Key.Clear",
        "Wx.Refresh",
        "Wx.Save", "Wx.Cancel",
    };

    [Fact]
    public void AllWxIds_RegisteredInUiIdRegistry()
    {
        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(registry);

        foreach (var id in WxIds)
        {
            Assert.True(registry.Contains(id), $"{id} must be registered in ui-ids.json (S09 sec 1.1 / sec 5).");
        }
    }

    [Fact]
    public void Window_HasEveryWxIdInVisualTree_WithTitle()
    {
        using var ui = new UiSession();
        var window = ShowWeather(ui, NewViewModel(new FakeAppSettingsStore(), new FakeDialogService()), CreateLocalization());

        var title = ui.Invoke(() => window.Title);
        Assert.False(string.IsNullOrWhiteSpace(title), "Wx window must have a non-empty title (A25).");

        var nodes = Walk(ui, window);
        foreach (var id in WxIds)
        {
            Assert.Contains(nodes, n => n.AutomationId == id);
        }
    }

    [Fact]
    public void Window_InteractiveWxElements_AreNamed()
    {
        using var ui = new UiSession();
        var window = ShowWeather(ui, NewViewModel(new FakeAppSettingsStore(), new FakeDialogService()), CreateLocalization());
        var nodes = Walk(ui, window);

        foreach (var id in WxInteractiveIds)
        {
            var node = nodes.FirstOrDefault(n => n.AutomationId == id);
            Assert.True(node is not null, $"{id} must exist in the Wx tree.");
            Assert.False(string.IsNullOrWhiteSpace(node!.Name), $"{id} must expose a non-empty accessible Name (A25).");
        }
    }

    [Fact]
    public void ApiKeyField_IsMaskedPasswordControl_StoredKeyNeverShownBack()
    {
        using var ui = new UiSession();
        var store = new FakeAppSettingsStore();
        store.Write(StoredKeyName, StoredKey);
        var window = ShowWeather(ui, NewViewModel(store, new FakeDialogService()), CreateLocalization());

        var state = ui.Invoke(() =>
        {
            var key = FindVisual(window, "Wx.Key");
            var textValues = AllTextValues(window);
            var passwordValue = key as PasswordBox;
            return new
            {
                IsPassword = key is PasswordBox,
                PasswordValue = passwordValue?.Password,
                LeaksIntoTextControl = textValues.Any(t => t.Contains(StoredKey, StringComparison.Ordinal)),
            };
        });

        Assert.True(state.IsPassword, "Wx.Key must be a PasswordBox (masked entry, sec 5).");
        Assert.Equal(string.Empty, state.PasswordValue);
        Assert.False(state.LeaksIntoTextControl, "The stored key must never appear in any control value (A10).");
    }

    [Fact]
    public void ClearKey_RaisesDlgConfirmWithCancelDefault_CancelKeepsKey()
    {
        using var ui = new UiSession();
        var store = new FakeAppSettingsStore();
        store.Write(StoredKeyName, StoredKey);
        var writesBefore = store.WriteCount;
        var dialogs = new FakeDialogService { Answer = false };
        var window = ShowWeather(ui, NewViewModel(store, dialogs), CreateLocalization());

        InvokeById(ui, window, "Wx.Key.Clear");
        FlushUi(ui, window);

        Assert.Single(dialogs.Requests);
        var request = dialogs.Requests[0];
        Assert.Equal("Dlg.Confirm", request.DialogId);
        Assert.Equal(DialogButton.Cancel, request.DefaultButton);
        Assert.Equal(StoredKey, store.Read(StoredKeyName));
        Assert.Equal(writesBefore, store.WriteCount);
    }

    [Fact]
    public void Status_ShowsLocalizedWxStateText_NotRawKey()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var weatherState = new FakeWeatherStateSource(WeatherState.NoKey);
        var vm = new WeatherViewModel(weatherState, new FakeAppSettingsStore(), new FakeDialogService());
        var window = ShowWeather(ui, vm, loc);

        var nodes = Walk(ui, window);
        var status = nodes.FirstOrDefault(n => n.AutomationId == "Wx.Status");

        Assert.True(status is not null, "Wx.Status must exist in the Wx tree.");
        var expected = loc.Get(vm.StatusKey);
        Assert.False(string.IsNullOrWhiteSpace(expected));
        Assert.NotEqual(vm.StatusKey, expected);
        Assert.Equal(expected, status!.Name);
        Assert.DoesNotContain("wx.state.", status.Name, StringComparison.Ordinal);
    }

    private static WeatherViewModel NewViewModel(IAppSettingsStore store, FakeDialogService dialogs) =>
        new(new FakeWeatherStateSource(WeatherState.NoKey), store, dialogs);

    // S08 SCOPE11 / S09 SC2 RED: units follow the global display.units; the Wx window exposes no unit control.
    [Fact]
    public void Window_HasNoUnitsControl_OffScreenUiaWalk()
    {
        using var ui = new UiSession();
        var window = ShowWeather(ui, NewViewModel(new FakeAppSettingsStore(), new FakeDialogService()), CreateLocalization());
        var nodes = Walk(ui, window);

        Assert.DoesNotContain(nodes, n => n.AutomationId == "Wx.Units");
        Assert.Null(ui.Invoke(() => FindVisual(window, "Wx.Units")));
    }

    // T027 RED: dialog flags. IsCancel/ShowInTaskbar are lock-ins; CenterOwner fails until the xaml sets it.
    [Fact]
    public void Window_DialogFlags_CancelButtonCenterOwnerNoTaskbar()
    {
        using var ui = new UiSession();
        var type = typeof(MainWindow).Assembly.GetType(WindowTypeName);
        Assert.True(type is not null, $"{WindowTypeName} must exist.");
        var vm = NewViewModel(new FakeAppSettingsStore(), new FakeDialogService());
        var loc = CreateLocalization();
        var window = ui.Invoke(() => (Window)Activator.CreateInstance(type!, vm, loc)!);
        var flags = ui.Invoke(() => (
            Cancel: (window.FindName("CancelButton") as Button)?.IsCancel,
            Taskbar: window.ShowInTaskbar,
            Startup: window.WindowStartupLocation));

        Assert.True(flags.Cancel, "Wx.Cancel must be a Button with IsCancel=True.");
        Assert.False(flags.Taskbar);
        Assert.Equal(WindowStartupLocation.CenterOwner, flags.Startup);
    }

    private static Window ShowWeather(UiSession ui, WeatherViewModel vm, LocalizationService loc)
    {
        var type = typeof(MainWindow).Assembly.GetType(WindowTypeName);
        Assert.True(type is not null, $"S09 sec 5: {WindowTypeName} must exist (Wx dialog).");
        return ui.ShowOffscreen(() => (Window)Activator.CreateInstance(type!, vm, loc)!);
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

    private static List<string> AllTextValues(DependencyObject root)
    {
        var values = new List<string>();
        if (root is TextBox text)
        {
            values.Add(text.Text ?? string.Empty);
        }

        if (root is PasswordBox password)
        {
            values.Add(password.Password ?? string.Empty);
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            values.AddRange(AllTextValues(VisualTreeHelper.GetChild(root, i)));
        }

        return values;
    }

    private static void InvokeById(UiSession ui, Window window, string id) =>
        ui.Invoke(() =>
        {
            var element = FindVisual(window, id) as UIElement;
            Assert.True(element is not null, $"{id} must exist in the Wx visual tree.");
            var invoke = UIElementAutomationPeer.CreatePeerForElement(element!)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Assert.True(invoke is not null, $"{id} must expose the UIA Invoke pattern (S09 R1).");
            invoke!.Invoke();
            return true;
        });

    private static void FlushUi(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
}
