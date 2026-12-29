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
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S14 U13 (RED). Spec docs/specs/S14-visual-design.md sec 2.3 and U13 (Settings: in-page section index + one card per section).
// Tier-1 per R1: off-screen non-activating 1000x640 window on an STA dispatcher, read through the WPF visual tree.
// Index entries are activated through the UIA Invoke pattern (UiNavigation). No input emulation.
[Collection("Views")]
public class S14SettingsStyleTests
{
    // sec 4 control ids. S32 removed the FPS/safe-mode/library ids.
    private static readonly string[] SetControlIds =
    {
        "Set.General.Autostart", "Set.General.AutostartDelay",
        "Set.General.MsgOnBoot",
        "Set.Display.Units", 
        "Set.Sensors.Netcard", "Set.Sensors.CpuTemp", "Set.Sensors.CpuUsage",
        "Set.Sensors.HideDisks",
    };

    [Fact]
    public void S14_U13_Page_ScrollsVerticallyWithoutHorizontalScroll()
    {
        using var ui = new UiSession();
        var window = ShowSettings(ui);

        var metrics = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var scroll = FindFirst<ScrollViewer>(FindFirst<SettingsView>(window)!);
            Assert.True(scroll is not null, "Settings page must host a ScrollViewer.");
            return (
                ScrollableHeight: scroll!.ScrollableHeight,
                ExtentWidth: scroll.ExtentWidth,
                ViewportWidth: scroll.ViewportWidth,
                HorizontalMode: scroll.HorizontalScrollBarVisibility);
        });

        Assert.True(metrics.ScrollableHeight > 0, $"Settings page must scroll vertically at 1000x640; ScrollableHeight={metrics.ScrollableHeight:0.##}.");
        Assert.True(metrics.ExtentWidth <= metrics.ViewportWidth + 0.5,
            $"Settings page must not scroll horizontally at 1000x640; extent {metrics.ExtentWidth:0.##} > viewport {metrics.ViewportWidth:0.##}.");
        Assert.True(metrics.HorizontalMode is ScrollBarVisibility.Disabled or ScrollBarVisibility.Hidden,
            $"Settings page horizontal scrollbar must be Disabled or Hidden; was {metrics.HorizontalMode}.");
    }

    [Fact]
    public void S14_U13_AllSet_IdsPresentRegisteredAndNamed()
    {
        using var ui = new UiSession();
        var window = ShowSettings(ui);

        var nodes = ui.Invoke(() => UiTree.Walk(window));
        var missing = SetControlIds.Where(id => !nodes.Any(n => n.AutomationId == id)).ToList();
        Assert.Empty(missing);

        var unnamed = SetControlIds
            .Where(id => string.IsNullOrWhiteSpace(nodes.First(n => n.AutomationId == id).Name))
            .ToList();
        Assert.Empty(unnamed);
    }

    // --- helpers -------------------------------------------------------------------------------------------

    private static Window ShowSettings(UiSession ui)
    {
        var dialogs = new FakeDialogService();
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var devices = new DeviceListViewModel(none, dialogs);
        var themes = new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var main = new MainWindow(devices, themes, settings, weather, CreateLocalization());
            main.Width = 1000;
            main.Height = 640;
            return main;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        return window;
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

    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject =>
        Descendants(root).OfType<T>().FirstOrDefault();

    private static IEnumerable<DependencyObject> Children(DependencyObject d) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(d)).Select(i => VisualTreeHelper.GetChild(d, i));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root) =>
        Children(root).SelectMany(c => new[] { c }.Concat(Descendants(c)));
}
