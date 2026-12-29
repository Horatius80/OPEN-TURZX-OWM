// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 A03/A04 and sec 2.1 window props, against MainWindow built with VMs and existing fakes (R2).
[Collection("Views")]
public class ShellViewTests
{
    private static readonly Regex IdLint = new(@"^[A-Z][A-Za-z0-9]*(\.[A-Za-z0-9]+)+$", RegexOptions.CultureInvariant);

    [Fact]
    public void NoDevice_DevEmptyVisibleAndRefreshEnabled()
    {
        using var ui = new UiSession();
        var nodes = Walk(ui, ShowNoDevicePage(ui));

        var empty = Assert.Single(nodes, n => n.AutomationId == "Dev.Empty");
        Assert.False(empty.IsOffscreen, "Dev.Empty must be visible when no device is connected (S09 3.1).");

        var refresh = Assert.Single(nodes, n => n.AutomationId == "Dev.Refresh");
        Assert.True(refresh.IsEnabled, "Dev.Refresh must be enabled in the no-device state (S09 3.1).");
    }

    [Fact]
    public void NoDevice_HasNoDevDetailControls()
    {
        using var ui = new UiSession();
        var nodes = Walk(ui, ShowNoDeviceWindow(ui));

        var detailIds = nodes
            .Select(n => n.AutomationId)
            .Where(id => id.StartsWith("DevDetail.", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(detailIds);
    }

    [Fact]
    public void NoDevice_PreviewLiveShowsStateLabel()
    {
        using var ui = new UiSession();
        var nodes = Walk(ui, ShowNoDevicePage(ui));

        Assert.Single(nodes, n => n.AutomationId == "Preview.Live");
        var stateLabels = nodes
            .Where(n => n.AutomationId.StartsWith("Preview.Live.", StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(n.Name))
            .ToList();
        Assert.NotEmpty(stateLabels);
    }

    [Fact]
    public void NoDevice_RailDeviceListEmpty_InfoSettingsSysInfoNavUsable()
    {
        using var ui = new UiSession();
        var window = ShowNoDeviceWindow(ui);
        var nodes = Walk(ui, window);

        Assert.DoesNotContain(nodes, n => n.AutomationId.StartsWith("Rail.Device.", StringComparison.Ordinal));
        foreach (var nav in new[] { "Nav.Info", "Nav.Settings", "Nav.SysInfo" })
        {
            var item = Assert.Single(nodes, n => n.AutomationId == nav);
            Assert.True(item.IsEnabled, $"{nav} must be usable with no device (S09 A04).");
            UiNavigation.InvokeControl(ui, window, nav);
        }
    }

    [Fact]
    public void NoDevice_ThmApplyDisabledWithReason()
    {
        using var ui = new UiSession();
        // OWM look has no Thm.Apply UIA element (MainWindow.xaml); the disabled state and reason live on the bound ThemeLibraryViewModel.
        var window = ShowNoDevicePage(ui);
        var (enabled, reason) = ui.Invoke(() => { var m = (ShellModel)window.DataContext; return (m.Themes.ApplyEnabled, m.Themes.ApplyDisabledReason); });

        Assert.False(enabled, "Thm.Apply must be disabled with no device (S09 A04).");
        Assert.False(string.IsNullOrWhiteSpace(reason), "Thm.Apply must expose the disabled reason.");
    }

    [Fact]
    public void WindowIds_MatchLintAndRegistry()
    {
        using var ui = new UiSession();
        var nodes = Walk(ui, ShowNoDevicePage(ui));

        var ids = nodes
            .Select(n => n.AutomationId)
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(ids);

        var lintFailures = ids.Where(id => !IdLint.IsMatch(id)).ToList();
        Assert.Empty(lintFailures);

        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(registry);
        var unknown = ids.Where(id => !registry.Contains(id)).ToList();
        Assert.Empty(unknown);
    }

    [Fact]
    public void Window_FixedSize1140x800_CanMinimize_TitleNonEmpty()
    {
        using var ui = new UiSession();
        var window = ShowNoDeviceWindow(ui);

        // S09 WIN-FIX (user 2026-11-15): one fixed size 1140x800 DIP (OWM look step 1), ResizeMode CanMinimize (replaces old 960x600 min-size rule).
        var (width, height, mode, title) = ui.Invoke(() => (window.Width, window.Height, window.ResizeMode, window.Title));
        Assert.Equal(1140d, width);
        Assert.Equal(800d, height);
        Assert.Equal(ResizeMode.CanMinimize, mode);
        Assert.False(string.IsNullOrWhiteSpace(title), "Window title must be non-empty (S09 2.1).");
    }

    // S09 WIN-FIX RED: no maximize box, no maximize glyph, WM_SYSCOMMAND SC_MAXIMIZE must not maximize.
    [Fact]
    public void WinFix_MainWindow_NoMaximizeBoxOrGlyph_SysCommandMaximizeIgnored()
    {
        using var ui = new UiSession();
        var (style, state, hasMaxGlyph) = ui.Invoke(() =>
        {
            var window = ShowNoDeviceWindow(ui);
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            SendMessage(hwnd, WmSysCommand, new IntPtr(ScMaximize), IntPtr.Zero);
            window.UpdateLayout();
            var result = (GetWindowLong(hwnd, GwlStyle) & WsMaximizeBox, window.WindowState, FindById(window, "Win.Maximize") is not null);
            if (window.WindowState == WindowState.Maximized) window.WindowState = WindowState.Normal;
            return result;
        });
        Assert.Equal(0, style);
        Assert.NotEqual(WindowState.Maximized, state);
        Assert.False(hasMaxGlyph, "Win.Maximize must not exist in the chrome (S09 WIN-FIX).");
    }

    // S09 WIN-FIX / S14 sec 2.3 RED: Info is always 3 columns x 2 rows, no scroll, cards inside viewport, captions >= 12.
    [Fact]
    public void WinFix_InfoPage_ThreeByTwo_NoScroll_CardsInside_FontAtLeast12_At1140x800()
    {
        using var ui = new UiSession();
        var window = ShowNoDeviceWindow(ui);
        ui.Invoke(() => { window.Width = 1140; window.Height = 800; window.UpdateLayout(); return 0; });

        var (cols, rows, scrollH, placements, outside, smallFonts) = ui.Invoke(() => MeasureInfo(window));
        Assert.Equal(3, cols);
        Assert.Equal(2, rows);
        Assert.True(scrollH == 0, $"Info must not scroll at 1140x800; ScrollableHeight={scrollH}.");
        Assert.Equal("Info.Cpu.Card@0,0 Info.Gpu.Card@0,1 Info.Ram.Card@0,2 Info.Net.Card@1,0 Info.Sys.Card@1,1 Info.Data.Card@1,2", placements);
        Assert.True(outside.Length == 0, $"Cards outside viewport or missing: {outside}");
        Assert.Equal(0, smallFonts);
    }

    // S09 WIN-FIX RED: no page may need horizontal scroll at 1140x800.
    [Theory]
    [InlineData("Nav.Info")]
    [InlineData("Nav.Device")]
    [InlineData("Nav.Settings")]
    public void WinFix_EveryPage_NoHorizontalOverflow_At1140x800(string nav)
    {
        using var ui = new UiSession();
        var window = ShowNoDeviceWindow(ui);
        UiNavigation.InvokeControl(ui, window, nav);

        var (actualWidth, overflow) = ui.Invoke(() =>
        {
            window.Width = 1140;
            window.Height = 800;
            window.UpdateLayout();
            return (window.ActualWidth, OverflowPastWindow(window));
        });
        Assert.True(actualWidth > 0, "Window must be laid out before measuring.");
        Assert.True(overflow <= 0.5, $"{nav}: content runs {overflow:0.0} DIP past the 1140 px window (no horizontal scroll, S09 WIN-FIX).");
    }

    private static (int cols, int rows, double scrollH, string placements, string outside, int smallFonts) MeasureInfo(Window window)
    {
        var page = FindById(window, "Info.Page") as Grid;
        if (page is null) return (0, 0, -1, "", "Info.Page missing", -1);
        var sv = AncestorOf<ScrollViewer>(page);
        double scrollH = sv?.ScrollableHeight ?? -1;
        var placed = new List<string>();
        var outside = new List<string>();
        foreach (var id in new[] { "Info.Cpu.Card", "Info.Gpu.Card", "Info.Ram.Card", "Info.Net.Card", "Info.Sys.Card", "Info.Data.Card" })
        {
            var card = FindById(window, id);
            if (card is null) { outside.Add(id + " missing"); continue; }
            FrameworkElement? cell = card;
            while (cell is not null && VisualTreeHelper.GetParent(cell) != page)
                cell = VisualTreeHelper.GetParent(cell) as FrameworkElement;
            if (cell is null) { outside.Add(id + " not a direct Info.Page cell"); continue; }
            placed.Add($"{id}@{Grid.GetRow(cell)},{Grid.GetColumn(cell)}");
            if (sv is null) { outside.Add(id + " has no ScrollViewer"); continue; }
            var b = card.TransformToAncestor(sv).TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight));
            if (b.Left < -0.5 || b.Top < -0.5 || b.Right > sv.ActualWidth + 0.5 || b.Bottom > sv.ActualHeight + 0.5)
                outside.Add($"{id} ends at {b.Right:0}x{b.Bottom:0} in {sv.ActualWidth:0}x{sv.ActualHeight:0}");
        }
        int small = DescendantsOf<TextBlock>(page).Count(t => t.FontSize < 12 && AutomationProperties.GetAutomationId(t) != "Info.Data.Note"); // OWM look step2: Info.Data.Note is an 11px reference-look caption
        return (page.ColumnDefinitions.Count, page.RowDefinitions.Count, scrollH, string.Join(" ", placed), string.Join("; ", outside), small);
    }

    private static double OverflowPastWindow(Window window)
    {
        double max = 0;
        foreach (var sv in DescendantsOf<ScrollViewer>(window)) max = Math.Max(max, sv.ScrollableWidth);
        foreach (var fe in DescendantsOf<FrameworkElement>(window))
        {
            if (fe.Visibility != Visibility.Visible || fe.ActualWidth <= 0) continue;
            var b = fe.TransformToAncestor(window).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
            max = Math.Max(max, b.Right - window.ActualWidth);
        }
        return max;
    }

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = FindById(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static T? AncestorOf<T>(DependencyObject node) where T : DependencyObject
    {
        var p = VisualTreeHelper.GetParent(node);
        while (p is not null && p is not T) p = VisualTreeHelper.GetParent(p);
        return p as T;
    }

    private static IEnumerable<T> DescendantsOf<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in DescendantsOf<T>(child)) yield return d;
        }
    }

    private const uint WmSysCommand = 0x0112;
    private const int ScMaximize = 0xF030;
    private const int GwlStyle = -16;
    private const int WsMaximizeBox = 0x00010000;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    // S09 A04: the Device page is reachable only through a rail device row. Select a fake row on page 1, then remove the device:
    // the page stays shown and Dev.Empty/Dev.Refresh/Thm.Apply reflect the no-device state.
    private static Window ShowNoDevicePage(UiSession ui)
    {
        var window = ShowNoDeviceWindow(ui);
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        UiNavigation.RemoveFakeDevices(ui, window);
        return window;
    }

    private static Window ShowNoDeviceWindow(UiSession ui)
    {
        var none = Array.Empty<DeviceInfo>();
        return ui.ShowOffscreen(() => CreateMainWindow(
            new DeviceListViewModel(new FakeDeviceSource(none), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(none), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService())));
    }

    private static Window CreateMainWindow(
        DeviceListViewModel devices,
        ThemeLibraryViewModel themes,
        SettingsViewModel settings,
        WeatherViewModel weather) =>
        new MainWindow(devices, themes, settings, weather);

    private static IReadOnlyList<UiNode> Walk(UiSession ui, Window window) =>
        ui.Invoke(() => UiTree.Walk(window));
}
