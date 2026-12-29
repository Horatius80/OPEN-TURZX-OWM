// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T038 RED: VM command, Settings-page button, ui-id + lang keys. Seams looked up at runtime (no compile-RED).
[Collection("Views")]
public class ClearCacheViewTests
{
    private static readonly string[] Keys = { "set.cache.clear.label", "set.cache.cleared", "set.cache.error" };

    public class RecProxy : DispatchProxy
    {
        public List<string> Calls { get; } = new();
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            Calls.Add(m!.Name);
            return null;
        }
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "OpenTurzx.sln"))) d = d.Parent;
        return d!.FullName;
    }

    [Fact]
    public void ClearCacheCommand_InvokesShell()
    {
        var shell = DispatchProxy.Create<IShellActions, RecProxy>();
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, shell, null, null);
        PropertyInfo? p = typeof(SettingsViewModel).GetProperty("ClearCacheCommand");
        Assert.True(p != null, "seam missing: SettingsViewModel.ClearCacheCommand");
        var cmd = (System.Windows.Input.ICommand)p!.GetValue(vm)!;
        cmd.Execute(null);
        Assert.Contains("ClearCache", ((RecProxy)(object)shell).Calls);

        var none = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());
        ((System.Windows.Input.ICommand)p.GetValue(none)!).Execute(null); // null shell = no-op
    }

    [Fact]
    public void ClearCache_ShellActionsInterface_HasMethod()
    {
        Assert.True(typeof(IShellActions).GetMethod("ClearCache", Type.EmptyTypes) != null, "seam missing: IShellActions.ClearCache()");
    }

    [Fact]
    public void ClearCache_Key_InAllTenLangPacksAndUiIds()
    {
        string root = RepoRoot();
        var ids = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src", "OpenTurzx.App.ViewModels", "ui-ids.json")))
            .RootElement.EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("Set.ClearCache", ids);
        var packs = Directory.GetFiles(Path.Combine(root, "lang"), "*.json");
        Assert.Equal(10, packs.Length);
        foreach (string pack in packs)
        {
            var obj = JsonDocument.Parse(File.ReadAllText(pack)).RootElement;
            foreach (string k in Keys)
            {
                Assert.True(obj.TryGetProperty(k, out var v) && !string.IsNullOrWhiteSpace(v.GetString()), $"{Path.GetFileName(pack)} lacks '{k}'");
            }
        }
    }

    [Fact]
    public void ClearCacheButton_ExistsWithAutomationId_NoOverlap_Within1140x800()
    {
        using var ui = new UiSession();
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions
        { ShippedDir = Path.Combine(RepoRoot(), "lang"), Setting = "de" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var window = ui.ShowOffscreen(() => new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
        { Width = 1140, Height = 800 });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return 0; });
        ui.Invoke(() =>
        {
            FrameworkElement? Find(string id) => Walk(window).OfType<FrameworkElement>()
                .FirstOrDefault(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == id);
            var btn = Find("Set.ClearCache");
            Assert.True(btn != null, "button with AutomationId Set.ClearCache missing on Settings page");
            Rect r = Bounds(btn!, window);
            Assert.True(r.Left >= 0 && r.Top >= 0 && r.Right <= 1140 && r.Bottom <= 800, $"outside window: {r}");
            foreach (string other in new[] { "Set.DownloadLog", "Set.Save" })
            {
                var o = Find(other);
                if (o == null) continue;
                Assert.False(r.IntersectsWith(Bounds(o, window)), $"overlaps {other}");
            }
            return 0;
        });
    }

    private static Rect Bounds(FrameworkElement e, Window w) =>
        new(e.TransformToAncestor(w).Transform(new Point(0, 0)), new Size(e.ActualWidth, e.ActualHeight));

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var c in Walk(VisualTreeHelper.GetChild(root, i))) yield return c;
    }
}
