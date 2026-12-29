// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// S33 item 11 (docs/specs/S33-settings-right-column.md) + USER 2026-11-20 "Remove Obecné, split to Gallery/update/language&weather".
// RED: legacy CardsPanel still in SettingsView; language controls still on the Settings page.
// Off-screen, non-activating windows only. (T034: the update window is gone; its checkbox is inline on the page.)
[Collection("Views")]
public class S33CardsRemovedRedTests
{
    private const string LanguageKey = "language";
    private const string UpdateEnabledKey = "update.checkEnabled";

    [Fact]
    public void S33_11_SettingsPage_HasNoCardsPanel_NoSectionCards_NoLanguageOrUpdateControls()
    {
        WithPage(p =>
        {
            Assert.True(Logical(p.Window).OfType<FrameworkElement>().All(e => e.Name != "CardsPanel"),
                "S33 item 11: legacy CardsPanel must be removed from SettingsView.xaml");
            foreach (var id in new[]
            {
                "Set.Section.General", "Set.Section.Update", // user decision 2026-12-26: Set.General.Language is on Settings (K2)
                "Set.Update.CheckNow", "Set.Update.Result",
            })
            {
                Assert.True(LogicalById(p.Window, id) is null,
                    $"S33 item 11: {id} must not remain on the Settings page (moved to J&P / update window)");
            }
        });
    }

    [Fact]
    public void S33_11_SettingsPage_NoScrollAreaBelowCanvas_At1140x800()
    {
        WithPage(p =>
        {
            var sv = Logical(p.Window).OfType<ScrollViewer>().First(s => s.Name == "PageScroll");
            Assert.True(sv.ExtentHeight <= sv.ViewportHeight + 0.5,
                $"S33 item 11: Settings must fit 1140x800 without scroll; extent {sv.ExtentHeight:0.##} viewport {sv.ViewportHeight:0.##}");
        });
    }

    // user decision 2026-12-26: the language is chosen on Settings only (K2); the weather window has none (weatherK-B).
    [Fact]
    public void S33_11_SettingsLanguageCombo_PersistsLanguage_WeatherWindowHasNone()
    {
        var store = new FakeAppSettingsStore();
        WithPage(p =>
        {
            var combo = (ComboBox?)LogicalById(p.Window, "Set.General.Language");
            Assert.True(combo is not null, "S33 item 11: Settings must contain Set.General.Language combo");
            var de = combo!.Items.Cast<ComboBoxItem>().SingleOrDefault(i => Equals(i.Tag, "de"));
            Assert.True(de is not null, "Language combo must offer the 'de' entry (same list as today)");
            combo.SelectedItem = de;
            p.Settings.SaveCommand.Execute(null);
            Assert.Equal("de", store.Read(LanguageKey));
        }, store);

        using var ui = new UiSession();
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        var loc = CreateLocalization();
        var window = ui.ShowOffscreen(() => new WeatherWindow(vm, loc));
        var languageControls = ui.Invoke(() => Logical(window).OfType<FrameworkElement>()
            .Count(e => AutomationProperties.GetAutomationId(e) is "Set.General.Language" or "Wx.Language"));
        Assert.Equal(0, languageControls);
    }

    // ---------- helpers (same pattern as S33SettingsRightColumnTests) ----------

    private sealed class NoFans : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => Array.Empty<string>();
    }

    private sealed record Page(UiSession Ui, Window Window, SettingsViewModel Settings);

    private static void WithPage(Action<Page> body, FakeAppSettingsStore? store = null)
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(store ?? new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, new NoFans());
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return 0; });
        ui.Invoke(() => { body(new Page(ui, window, settings)); return 0; });
    }

    private static LocalizationService CreateLocalization()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
            {
                return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(dir.FullName, "lang"), Setting = "cs" });
            }
        }
        throw new InvalidOperationException("lang/en.json not found above test output directory");
    }

    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Logical(c)) yield return x;
    }

    private static FrameworkElement? LogicalById(DependencyObject root, string id) =>
        Logical(root).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static bool WaitFor(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(25);
        }
        return condition();
    }
}
