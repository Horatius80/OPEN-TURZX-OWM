// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S27 items 4 and 5 (RED). Spec docs/specs/S27-look-picks.md items 4 and 5.
// Item 4: Settings Model CPU/GPU/RAM TextBoxes vertically centred (|dy| <= 1.5) against their Auto checkbox+caption stack.
//         Stack layout unchanged: checkbox glyph above its caption.
// Item 5 (T1615): the restart note is removed; no lang pack may show it.
// Light theme, Settings page 1140x800. Tier-1 per R1: UiSession.ShowOffscreen, read through the WPF visual tree.
// Navigation via UIA Invoke (UiNavigation). No OS input emulation.
[Collection("Views")]
public class S27SettingsLayoutTests
{
    private const double CentreToleranceDp = 1.5;

    public static IEnumerable<object[]> LangPacks() =>
        Directory.GetFiles(LangDir(), "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .OrderBy(t => t, StringComparer.Ordinal)
            .Select(t => new object[] { t! });

    // S27_Item4_ModelTextBox_VerticallyCentredAgainstAutoStack removed: its layout-centre assert is superseded by the
    // ink-centre rule (docs/specs/S27 item 4, fb62f35); replacement = S27ReviewTests.S27_ModelAutoInk_CentredOnTextBox_*.

    [Theory]
    [MemberData(nameof(LangPacks))]
    public void S27_Item5_NoRestartNote_EveryLangPack(string lang)
    {
        using var ui = new UiSession();
        var window = ShowSettings(ui, lang);
        var text = CreateLocalization(lang).Get("set.restartnote");

        ui.Invoke(() =>
        {
            var page = FindFirst<SettingsView>(window);
            Assert.True(page is not null, "SettingsView must be present after Nav.Settings.");
            Assert.True(FindById<FrameworkElement>(page!, "Set.RestartNote") is null, $"[{lang}] Set.RestartNote must not exist.");
            Assert.DoesNotContain(Descendants(page!).OfType<TextBlock>(),
                t => t.Text == text || t.Text.Contains("set.restartnote", StringComparison.Ordinal));
        });
    }

    // ---- helpers ----

    private static Window ShowSettings(UiSession ui, string lang)
    {
        var dialogs = new FakeDialogService();
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var devices = new DeviceListViewModel(none, dialogs);
        var themes = new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var main = new MainWindow(devices, themes, settings, weather, CreateLocalization(lang));
            main.Width = 1140;
            main.Height = 800;
            ThemeManager.Apply(ThemeMode.Light, main.Resources);
            return main;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        return window;
    }

    private static LocalizationService CreateLocalization(string lang) =>
        new(new LocalizationOptions { ShippedDir = LangDir(), Setting = lang });

    private static string LangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "lang");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "en.json"))) return candidate;
        }
        throw new DirectoryNotFoundException("lang/en.json not found above " + AppContext.BaseDirectory);
    }

    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject =>
        Descendants(root).OfType<T>().FirstOrDefault();

    private static T? FirstDescendant<T>(DependencyObject root) where T : DependencyObject =>
        Descendants(root).OfType<T>().FirstOrDefault();

    private static T? FindById<T>(DependencyObject root, string id) where T : FrameworkElement =>
        Descendants(root).OfType<T>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private static Rect BoundsIn(FrameworkElement el, UIElement ancestor) =>
        el.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
}
