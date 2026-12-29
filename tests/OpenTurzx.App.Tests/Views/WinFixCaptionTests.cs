// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 WIN-FIX RED: Device preview caption at 1000x640 shows the full device name and the
// resolution on one line. Today the name is trimmed ("TU...") and the resolution wraps ("480 ×").
// Tier-1 harness: off-screen non-activating window, WPF visual tree read. No input emulation.
[Collection("Views")]
public class WinFixCaptionTests
{
    private const string DeviceName = "TURZX 88inch";

    [Fact]
    public void WinFix_DevicePreviewCaption_NameNotTrimmed_At1000x640()
    {
        using var ui = new UiSession();
        var window = ShowDeviceNamed(ui, DeviceName);

        var (found, trimming, fullWidth, actualWidth) = ui.Invoke(() =>
        {
            window.Width = 1000;
            window.Height = 640;
            window.UpdateLayout();
            var name = FindCaptionTextBlock(window, t => t.Text == DeviceName);
            if (name is null) return (false, TextTrimming.None, double.NaN, double.NaN);
            return (true, name.TextTrimming, UnconstrainedWidth(name), name.ActualWidth);
        });

        Assert.True(found, $"Preview caption TextBlock with text '{DeviceName}' not found in Device page.");
        Assert.True(
            trimming == TextTrimming.None || fullWidth <= actualWidth + 0.5,
            $"Preview caption name is trimmed at 1000x640: full width {fullWidth:0.#} DIP, box {actualWidth:0.#} DIP, trimming {trimming} (S09 WIN-FIX).");
    }

    [Fact]
    public void WinFix_DevicePreviewCaption_ResolutionSingleLine_At1000x640()
    {
        using var ui = new UiSession();
        var window = ShowDeviceNamed(ui, DeviceName);

        var (found, wrapping, fullWidth, actualWidth) = ui.Invoke(() =>
        {
            window.Width = 1000;
            window.Height = 640;
            window.UpdateLayout();
            var res = FindCaptionTextBlock(window, t => t.Text.Contains('×'));
            if (res is null) return (false, TextWrapping.Wrap, double.NaN, double.NaN);
            return (true, res.TextWrapping, UnconstrainedWidth(res), res.ActualWidth);
        });

        Assert.True(found, "Preview caption resolution TextBlock (contains '×') not found in Device page.");
        Assert.Equal(TextWrapping.NoWrap, wrapping);
        Assert.True(
            fullWidth <= actualWidth + 0.5,
            $"Preview caption resolution wraps at 1000x640: single-line width {fullWidth:0.#} DIP, box {actualWidth:0.#} DIP (S09 WIN-FIX).");
    }

    [Fact]
    public void WinFix_DevicePreviewCaption_FullyVisibleInClient_At1000x640()
    {
        using var ui = new UiSession();
        var window = ShowDeviceNamed(ui, DeviceName);

        var (found, problems, clientH) = ui.Invoke(() =>
        {
            window.Width = 1000;
            window.Height = 640;
            window.UpdateLayout();
            var client = (FrameworkElement)window.Content;
            var live = DeviceViewTests.FindElement(window, "Preview.Live") as FrameworkElement;
            var split = live is null ? null : Ancestor<Grid>(live, g => g.Name == "DeviceSplit");
            var card = split is null
                ? null
                : Descendants<Border>(split).FirstOrDefault(b => ReferenceEquals(System.Windows.Media.VisualTreeHelper.GetParent(b), split));
            var name = FindCaptionTextBlock(window, t => t.Text == DeviceName);
            var res = FindCaptionTextBlock(window, t => t.Text.Contains('×'));
            var stateText = DeviceViewTests.FindElement(window, "Preview.Live.State") as FrameworkElement;
            var chip = stateText is null ? null : Ancestor<Border>(stateText, _ => true);
            if (card is null || name is null || res is null || chip is null)
                return (false, Array.Empty<string>(), client.ActualHeight);

            var clientRect = new Rect(0, 0, client.ActualWidth, client.ActualHeight);
            var cardRect = BoundsIn(card, client);
            var list = new System.Collections.Generic.List<string>();
            Within("name", BoundsIn(name, client), clientRect, "client", list);
            Within("name", BoundsIn(name, client), cardRect, "card", list);
            Within("resolution", BoundsIn(res, client), clientRect, "client", list);
            Within("resolution", BoundsIn(res, client), cardRect, "card", list);
            Within("state chip", BoundsIn(chip, client), clientRect, "client", list);
            Within("state chip", BoundsIn(chip, client), cardRect, "card", list);
            return (true, list.ToArray(), client.ActualHeight);
        });

        Assert.True(found, "Preview card caption elements (name, resolution, state chip) not found in Device page.");
        Assert.True(
            problems.Length == 0,
            $"Preview caption not fully visible at 1000x640 (client height {clientH:0.#} DIP): {string.Join("; ", problems)} (S09 WIN-FIX).");
    }

    // Rendered-space bounds of an element within the given ancestor (transform-aware).
    private static Rect BoundsIn(FrameworkElement el, FrameworkElement space) =>
        el.TransformToAncestor(space).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));

    private static void Within(string label, Rect inner, Rect outer, string space, System.Collections.Generic.List<string> problems)
    {
        if (inner.Left < outer.Left - 0.5 || inner.Top < outer.Top - 0.5
            || inner.Right > outer.Right + 0.5 || inner.Bottom > outer.Bottom + 0.5)
        {
            problems.Add($"{label} bounds {inner} outside {space} {outer}");
        }
    }

    // Single-line width of the text, measured on a detached TextBlock with the same font so the
    // live element's trimming/wrapping does not constrain the result.
    private static double UnconstrainedWidth(TextBlock source)
    {
        var probe = new TextBlock
        {
            Text = source.Text,
            FontFamily = source.FontFamily,
            FontSize = source.FontSize,
            FontWeight = source.FontWeight,
            TextWrapping = TextWrapping.NoWrap,
        };
        probe.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    // Caption lives in the DeviceSplit column (right of the device list), not in the list rows.
    private static TextBlock? FindCaptionTextBlock(Window window, Func<TextBlock, bool> match)
    {
        var split = DeviceViewTests.FindElement(window, "Preview.Live") is null
            ? null
            : Ancestor<Grid>(DeviceViewTests.FindElement(window, "Preview.Live")!, g => g.Name == "DeviceSplit");
        if (split is null) return null;
        return Descendants<TextBlock>(split).FirstOrDefault(match);
    }

    private static Window ShowDeviceNamed(UiSession ui, string name)
    {
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", name, DeviceConnectionState.Connected, 0));
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DeviceViewTests.BoundSettings(sleep: true));
        var sink = new FakeLiveDeviceSink();
        var clock = new FakeDebounceClock();
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs, store, sink, clock);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Alpha"), dialogs);
        var settingsVm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() => new MainWindow(list, themes, settingsVm, weather));
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(0); return true; });
        return window;
    }

    private static T? Ancestor<T>(DependencyObject d, Func<T, bool> match) where T : DependencyObject
    {
        var p = System.Windows.Media.VisualTreeHelper.GetParent(d);
        while (p is not null)
        {
            if (p is T t && match(t)) return t;
            p = System.Windows.Media.VisualTreeHelper.GetParent(p);
        }
        return null;
    }

    private static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }
}
