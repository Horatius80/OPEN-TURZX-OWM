// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Telemetry;
using Xunit;
namespace OpenTurzx.App.Tests.Views;

// Info and Settings keep the feat/main-redesign geometry (rail 246 wide, content right of it) after the S18 layout work.
[Collection("Views")]
public class PageBoundsRegressionTests
{
    private const double Rail = 246, W = 1000, H = 640;

    private static Rect BoundsOf<T>(UiSession ui, string nav) where T : FrameworkElement
    {
        var window = Open(ui, W, H);
        UiNavigation.InvokeControl(ui, window, nav);
        return ui.Invoke(() =>
        {
            window.UpdateLayout();
            var page = Find<T>((DependencyObject)window.Content)!;
            Assert.NotNull(page);
            var root = (FrameworkElement)window.Content;
            return page.TransformToAncestor(root).TransformBounds(new Rect(0, 0, page.ActualWidth, page.ActualHeight));
        });
    }

    private static MainWindow Open(UiSession ui, double? width = null, double? height = null)
    {
        var dialogs = new FakeDialogService();
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var devices = new DeviceListViewModel(none, dialogs);
        var themes = new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });
        return (MainWindow)ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(devices, themes, settings, weather, loc);
            if (width is { } x) w.Width = x;
            if (height is { } y) w.Height = y;
            return w;
        });
    }

    private static T? Find<T>(DependencyObject d) where T : class
    {
        if (d is T t) return t;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (Find<T>(VisualTreeHelper.GetChild(d, i)) is { } r) return r;
        return null;
    }

    private static string LangDir()
    {
        for (var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "lang", "en.json"))) return System.IO.Path.Combine(d.FullName, "lang");
        throw new System.IO.FileNotFoundException("lang/en.json");
    }

    [Fact]
    public void InfoPage_LeftIsRailEdge_Top48_WidthIsWindowMinusRail()
    {
        using var ui = new UiSession();
        var r = BoundsOf<InfoView>(ui, "Nav.Info");
        Assert.InRange(r.Left, Rail - 1, Rail + 1);
        Assert.InRange(r.Top, 47, 49); // same as feat/main-redesign (no S18 change to the Info/Settings host)
        Assert.InRange(r.Width, W - Rail - 20, W - Rail + 1);
    }

    [Fact]
    public void SettingsPage_LeftIsRailEdge_WidthIsWindowMinusRail()
    {
        using var ui = new UiSession();
        var r = BoundsOf<SettingsView>(ui, "Nav.Settings");
        Assert.InRange(r.Left, Rail - 1, Rail + 1);
        Assert.InRange(r.Width, W - Rail - 20, W - Rail + 1);
        Assert.True(r.Top >= 0 && r.Top < H / 2, $"top {r.Top}");
    }

    [Fact]
    public void MainWindow_IsFixed1140x800_AndNotResizable()
    {
        using var ui = new UiSession();
        var window = Open(ui);
        ui.Invoke(() =>
        {
            Assert.Equal(1140, window.Width);
            Assert.Equal(800, window.Height);
            Assert.Equal(ResizeMode.CanMinimize, window.ResizeMode);
            return true;
        });
    }

    [Theory]
    [InlineData(false, "NVIDIA GeForce\nRTX 4080 SUPER")]
    [InlineData(true, "NVIDIA RTX 4080 SUPER")]
    public void GpuName_KeepsVendor(bool shortNames, string expected)
    {
        var vm = Info("gpu.model", "NVIDIA GeForce RTX 4080 SUPER", shortNames);
        Assert.Equal(expected, vm.GpuModelLines);
    }

    [Fact]
    public void CpuName_ShortNamesOn_UsesShortenedSingleLine()
    {
        var vm = Info("cpu.model", "12th Gen Intel(R) Core(TM) i5-12400", true);
        Assert.Equal("Intel i5 12400", vm.CpuModelLines);
    }

    [Theory]
    [InlineData("Nav.Info")]
    [InlineData("Nav.Settings")]
    public void Page_HasNoPillOrBadgeControl(string nav)
    {
        using var ui = new UiSession();
        var window = Open(ui);
        UiNavigation.InvokeControl(ui, window, nav);
        var ids = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var page = nav == "Nav.Info"
                ? (DependencyObject?)Find<InfoView>((DependencyObject)window.Content)
                : Find<SettingsView>((DependencyObject)window.Content);
            Assert.NotNull(page);
            var found = new List<string>();
            CollectIds(page!, found);
            return found;
        });
        Assert.NotEmpty(ids);
        Assert.DoesNotContain(ids, id => id.Contains("Badge", StringComparison.OrdinalIgnoreCase) || id.Contains("Pill", StringComparison.OrdinalIgnoreCase));
    }

    private static void CollectIds(DependencyObject d, List<string> ids)
    {
        var id = AutomationProperties.GetAutomationId(d);
        if (id.Length > 0) ids.Add(id);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            CollectIds(VisualTreeHelper.GetChild(d, i), ids);
    }

    // Name goes through the same resolver the app adapter uses, then into the view model.
    private static InfoViewModel Info(string key, string detected, bool shortNames)
    {
        var source = new NameSource(key, ModelNameResolver.Resolve(detected, null, shortNames));
        var vm = new InfoViewModel(source, new ManualTick()) { ShortNames = shortNames };
        vm.Refresh();
        return vm;
    }

    private sealed class NameSource(string key, string? name) : IInfoTelemetrySource
    {
        public object? Get(string k, string sub = "") => k == key ? name : null;
        public IReadOnlyList<object?> GetHistory(string k, string sub, int n) => Array.Empty<object?>();
        public IReadOnlyList<string> FixedDrives => Array.Empty<string>();
        public bool SafeMode => false;
        public bool Fahrenheit => false;
    }

    private sealed class ManualTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }
}
