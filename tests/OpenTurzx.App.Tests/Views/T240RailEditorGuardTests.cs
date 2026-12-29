// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Editor;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T240 / S35 rows 34, 119: guards (no defect found). Rail device row is shown on every page when a device exists;
// the editor opens at Fit zoom (not 100/172 %).
[Collection("Views")]
public class T240RailEditorGuardTests
{
    [Fact]
    public void Rail_DeviceRow_VisibleOnEveryPage()
    {
        var devices = new[] { new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0) };
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService())));
        foreach (var nav in new[] { "Info", "Device", "Settings", "SysInfo" })
        {
            UiNavigation.InvokeControl(ui, w, "Nav." + nav);
            var (items, visible, height) = ui.Invoke(() =>
            {
                w.UpdateLayout();
                var list = (ListBox)Find(w, "DeviceList")!;
                return (list.Items.Count, list.IsVisible, list.ActualHeight);
            });
            Assert.True(items == 1 && visible && height > 0, $"{nav}: device row hidden (items={items}, visible={visible}, h={height}).");
        }

        ui.Invoke(() => { w.Close(); return true; });
    }

    [Fact]
    public void Editor_OpensAtFitZoom()
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "T240", Canvas = new OpenCanvas { Width = 1920, Height = 480 } }, new SystemEditorClock());
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Single();
        var (zoom, expected) = ui.Invoke(() =>
        {
            w.Width = 1440;
            w.Height = 900;
            w.UpdateLayout();
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
            var vp = Find(w, "Viewport")!;
            var fit = (int)Math.Floor(Math.Min((vp.ActualWidth - 4) / 1920, (vp.ActualHeight - 4) / 480) * 100);
            return (((Slider)Find(w, "ZoomSlider")!).Value, fit);
        });
        ui.Invoke(() => { w.Close(); return true; });
        Assert.Equal(expected, (int)zoom);
        Assert.True(zoom < 100, $"initial zoom {zoom} must be Fit, not 100 %+.");
    }

    [Fact]
    public void CanvasHostGrid_VerticalAlignmentIsCenter()
    {
        // T398: user decision 2026-12-20 — centre the editor canvas vertically.
        var doc = new EditorDocument(new OpenThemeDocument { Name = "T398", Canvas = new OpenCanvas { Width = 1920, Height = 480 } }, new SystemEditorClock());
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Single();
        var va = ui.Invoke(() =>
        {
            w.Width = 1440;
            w.Height = 900;
            w.UpdateLayout();
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
            var grid = Find(w, "CanvasHostGrid")!;
            return grid.VerticalAlignment;
        });
        ui.Invoke(() => { w.Close(); return true; });
        Assert.Equal(VerticalAlignment.Center, va);
    }

    private static FrameworkElement? Find(DependencyObject root, string name)
    {
        if (root is FrameworkElement fe && fe.Name == name) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var h = Find(c, name);
            if (h is not null) return h;
        }

        return null;
    }
}
