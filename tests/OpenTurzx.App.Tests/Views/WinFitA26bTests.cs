// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 A26b WIN-FIT RED: work area < 1140x800 DIP scales the window and its root content uniformly
// by f = min(workW/1140, workH/800); f never exceeds 1. Work area is injected (no real monitor).
[Collection("Views")]
public class WinFitA26bTests
{
    private const double ExpectedF = 0.65; // min(960/1140, 520/800)

    [Fact]
    public void A26b_WorkArea960x520_WindowOuterSize_741x520()
    {
        using var ui = new UiSession();
        var window = ShowWithWorkArea(ui, 960, 520);

        var (w, h) = ui.Invoke(() => { window.UpdateLayout(); return (window.Width, window.Height); });
        Assert.Equal(741, w, 1.0); // 1140f x 0.65; tolerance 1 DIP
        Assert.Equal(520, h, 1.0);
    }

    [Fact]
    public void A26b_WorkArea960x520_RootContent_UniformScaleTransform_0_65()
    {
        using var ui = new UiSession();
        var window = ShowWithWorkArea(ui, 960, 520);

        var (isScale, sx, sy) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var t = (window.Content as FrameworkElement)?.LayoutTransform as ScaleTransform;
            return (t is not null, t?.ScaleX ?? double.NaN, t?.ScaleY ?? double.NaN);
        });
        Assert.True(isScale, "Root content must carry a ScaleTransform in LayoutTransform (S09 WIN-FIT).");
        Assert.Equal(ExpectedF, sx, 4);
        Assert.Equal(ExpectedF, sy, 4);
    }

    [Fact]
    public void A26b_WorkArea960x520_InfoPage_NoScroll_NoClip_WindowFitsWorkArea()
    {
        using var ui = new UiSession();
        var window = ShowWithWorkArea(ui, 960, 520);
        UiNavigation.InvokeControl(ui, window, "Nav.Info");

        var (w, h, page, scrollH, violations, checkedCount) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var infoPage = LayoutChecker.Descendants(window).FirstOrDefault(d => LayoutChecker.IdOf(d) == "Info.Page") as FrameworkElement;
            var sv = infoPage is null ? null : Ancestor<ScrollViewer>(infoPage);
            var report = LayoutChecker.Check(window, checkTargets: false);
            return (window.Width, window.Height, infoPage is not null, sv?.ScrollableHeight ?? -1d,
                report.Violations.Select(v => $"{v.Kind} {v.Id}: {v.Detail}").ToList(), report.Checked);
        });

        Assert.True(w <= 960 && h <= 520, $"Window {w:0}x{h:0} exceeds work area 960x520 (S09 WIN-FIT).");
        Assert.True(page, "Info.Page missing.");
        Assert.True(scrollH == 0, $"Info must not scroll under scale-down; ScrollableHeight={scrollH:0.##}.");
        Assert.True(checkedCount > 0, "LayoutChecker checked no registered elements (vacuous run).");
        Assert.True(violations.Count == 0, string.Join("; ", violations));
    }

    [Fact]
    public void A26b_WorkArea1920x1040_NoTransform_Window1140x800()
    {
        using var ui = new UiSession();
        var window = ShowWithWorkArea(ui, 1920, 1040);

        var (w, h, identity) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var t = (window.Content as FrameworkElement)?.LayoutTransform;
            return (window.Width, window.Height, t is null || t.Value.IsIdentity);
        });
        Assert.Equal(1140, w, 1);
        Assert.Equal(800, h, 1);
        Assert.True(identity, "No LayoutTransform may be applied when the work area fits 1140x800 (f = 1).");
    }

    private static Window ShowWithWorkArea(UiSession ui, double workW, double workH) =>
        ui.ShowOffscreen(() =>
        {
            var none = Array.Empty<DeviceInfo>();
            var window = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(none), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(none), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()));
            window.WorkAreaProvider = new FixedWorkArea(new Rect(0, 0, workW, workH));
            return window;
        });

    private static T? Ancestor<T>(DependencyObject d) where T : DependencyObject
    {
        var p = VisualTreeHelper.GetParent(d);
        while (p is not null && p is not T) p = VisualTreeHelper.GetParent(p);
        return p as T;
    }

    private sealed record FixedWorkArea(Rect WorkArea) : IWorkAreaProvider;
}
