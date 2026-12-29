// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

[Collection("Views")]
public class SysInfoPopupAndThemeRegressionTests
{
    [Fact]
    public void ThemeManager_Apply_NeverClearsWindowBgDuringSwap()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var rd = new ResourceDictionary();
            ThemeManager.Apply(OpenTurzx.App.Shell.ThemeMode.Light, rd);
            Assert.NotNull(rd["Brush.Window.Bg"]);
            ThemeManager.Apply(OpenTurzx.App.Shell.ThemeMode.Dark, rd);
            Assert.NotNull(rd["Brush.Window.Bg"]);
            ThemeManager.Apply(OpenTurzx.App.Shell.ThemeMode.Light, rd);
            Assert.NotNull(rd["Brush.Window.Bg"]);
            return true;
        });
    }

    [Fact]
    public void SysInfoView_Rebuild_ClosesOrphanedPopups_LeavesOnlyOneOpen()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var view = new SysInfoView { Width = 900, Height = 500 };
            var vis = new DeviceVisibilityModel(new DeviceVisibilityStore(new MemoryStore()));
            var tick = new FakeTick();
            var vm = new SysInfoViewModel(new FakeTelemetrySource(), tick, k => k, vis);
            view.Attach(vm);
            tick.Fire();
            view.Measure(new Size(900, 500));
            view.Arrange(new Rect(0, 0, 900, 500));
            view.UpdateLayout();

            var popups = Walk(view).OfType<Popup>().ToList();
            if (popups.Count > 0)
            {
                popups[0].IsOpen = true;
                // Trigger a height-change Rebuild (simulating resize / density refit)
                view.Height = 420;
                view.Measure(new Size(900, 420));
                view.Arrange(new Rect(0, 0, 900, 420));
                view.UpdateLayout();

                Assert.All(popups, p => Assert.False(p.IsOpen));
                var after = Walk(view).OfType<Popup>().Count(p => p.IsOpen);
                Assert.True(after <= 1, $"Expected <= 1 open popup after rebuild, found {after}");
            }
            return true;
        });
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;
        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private sealed class MemoryStore : IAppSettingsStore
    {
        private readonly Dictionary<string, string> _d = new();
        public int WriteCount { get; private set; }
        public string? Read(string key) => _d.TryGetValue(key, out var v) ? v : null;
        public void Write(string key, string value) { _d[key] = value; WriteCount++; }
    }

    private sealed class FakeTelemetrySource : IInfoTelemetrySource
    {
        public IReadOnlyList<string> FixedDrives => Array.Empty<string>();
        public bool SafeMode => false;
        public bool Fahrenheit => false;
        public object? Get(string key, string sub = "") => key switch
        {
            "cpu.fan" => 1119d,
            "fan.case1" => 497d,
            "net.adapters" => "Ethernet|1000|1000|mac1|desc1\nTailscale|100000|100000|mac2|desc2",
            _ => null,
        };
        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var c in Walk(VisualTreeHelper.GetChild(root, i))) yield return c;
        }
    }
}

