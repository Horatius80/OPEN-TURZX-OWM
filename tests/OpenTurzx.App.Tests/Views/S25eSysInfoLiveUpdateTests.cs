// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S25e live update in place contract (docs/specs/S25-sysinfo-page.md, section "S25e live update in place").
// RED on purpose: SysInfoView.Rebuild() recreates every card on every 1 Hz tick, so the Number TextBlock and the
// BarFill Border of a value-only tick are new instances. Visuals must be rebuilt only on structural change.
// Fixture pattern reused from S25b/S25c (off-screen 1140x800 MainWindow, UiSession, visual-tree probes only).
// Conventions: metric value rows = TextBlock Tag "Number"; bars = Border Tag "Bar" (track) with Border Tag
// "BarFill" (fill inside the track); density level = SysInfo.Page Tag or ItemStatus "density:Lx".
// No input APIs, no screen capture.
[Collection("Views")]
public class S25eSysInfoLiveUpdateTests
{
    private const string PageId = "SysInfo.Page";
    private const string CpuId = "SysInfo.Card.Cpu";
    private const string StorageId = "SysInfo.Card.Storage";
    private const string NumberTag = "Number";
    private const string BarTag = "Bar";
    private const string BarFillTag = "BarFill";
    private const string DensityPrefix = "density:";
    private const double Tol = 0.5;
    private const double RatioTol = 0.02;

    // ---- 1. Value-only tick keeps the same Number and BarFill instances and updates them in place ----

    [Fact]
    public void ValueOnlyTick_KeepsSameNumberAndBarFillInstances_ShowsNewValues_AndFillWidthFollows()
    {
        using var ui = new UiSession();
        var src = Fixture(disks: 3, adapters: 2);
        src.Set("disk.volume.used", 61, "C");
        var (window, tick) = ShowPage(ui, src);

        var before = ui.Invoke(() =>
        {
            var cpuNum = FindNumber(window, CpuId, "3");
            var diskNum = FindNumber(window, StorageId, "61");
            return (cpuNum, diskNum, cpuFill: RowFill(cpuNum), diskFill: RowFill(diskNum));
        });

        ui.Invoke(() =>
        {
            src.Set("cpu.load", 50);
            src.Set("disk.volume.used", 62, "C");
            tick.Fire();
            window.UpdateLayout();
            return true;
        });

        var after = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var cpuNum = FindNumber(window, CpuId, "50");
            var diskNum = FindNumber(window, StorageId, "62");
            return (cpuNum, diskNum, cpuFill: RowFill(cpuNum), diskFill: RowFill(diskNum),
                cpuTrack: TrackOf(RowFill(cpuNum)), diskTrack: TrackOf(RowFill(diskNum)));
        });

        Assert.Same(before.cpuNum, after.cpuNum);
        Assert.Equal("50", ui.Invoke(() => after.cpuNum.Text));
        Assert.Same(before.diskNum, after.diskNum);
        Assert.Equal("62", ui.Invoke(() => after.diskNum.Text));

        Assert.Same(before.cpuFill, after.cpuFill);
        Assert.Same(before.diskFill, after.diskFill);

        var cpuRatio = ui.Invoke(() => after.cpuFill.ActualWidth / after.cpuTrack.ActualWidth);
        var diskRatio = ui.Invoke(() => after.diskFill.ActualWidth / after.diskTrack.ActualWidth);
        Assert.True(Math.Abs(cpuRatio - 0.50) <= RatioTol,
            $"CPU load bar fill must follow 50 % after value-only tick; fill/track ratio {cpuRatio:F3}.");
        Assert.True(Math.Abs(diskRatio - 0.62) <= RatioTol,
            $"Disk used bar fill must follow 62 % after value-only tick; fill/track ratio {diskRatio:F3}.");
    }

    // ---- 2. Structural change (disk added) rebuilds the cards and the new disk block appears ----

    [Fact]
    public void StructuralChange_DiskAdded_RebuildsStorageCard_NewDiskBlockAppears()
    {
        using var ui = new UiSession();
        var src = Fixture(disks: 3, adapters: 2);
        var (window, tick) = ShowPage(ui, src);

        var before = ui.Invoke(() => new
        {
            Bars = Descendants<Border>(CardOf(window, StorageId)).Count(b => (b.Tag as string) == BarTag),
            HasNewDisk = Numbers(window, StorageId).Contains("90"),
        });
        Assert.Equal(3, before.Bars);
        Assert.False(before.HasNewDisk, "Fixture must not already contain the injected disk value 90.");

        src.Drives.Add("F");
        src.Set("disk.info", "Test SSD F 1TB|NVMe|1000204886016|4", "F");
        src.Set("disk.temp", 38, "4");
        src.Set("disk.volume.used", 90, "F");

        var after = ui.Invoke(() =>
        {
            tick.Fire();
            window.UpdateLayout();
            return new
            {
                Bars = Descendants<Border>(CardOf(window, StorageId)).Count(b => (b.Tag as string) == BarTag),
                Numbers = Numbers(window, StorageId),
            };
        });

        Assert.Equal(before.Bars + 1, after.Bars);
        Assert.Contains("90", after.Numbers);
    }

    // ---- 3. Value-only tick does not change the density level ----

    [Fact]
    public void ValueOnlyTick_DoesNotChangeDensityLevel()
    {
        using var ui = new UiSession();
        var src = Fixture(disks: 5, adapters: 3);
        src.Set("disk.volume.used", 61, "C");
        var (window, tick) = ShowPage(ui, src);

        var levelBefore = ui.Invoke(() => DensityOf(FindVisual(window, PageId) as FrameworkElement));
        Assert.True(levelBefore is not null && levelBefore.StartsWith(DensityPrefix, StringComparison.Ordinal),
            $"SysInfo.Page must report its density level before the tick; got '{levelBefore}'.");

        var result = ui.Invoke(() =>
        {
            src.Set("cpu.load", 50);
            src.Set("disk.volume.used", 62, "C");
            tick.Fire();
            window.UpdateLayout();
            return (
                Level: DensityOf(FindVisual(window, PageId) as FrameworkElement),
                CpuShowsNew: FindNumber(window, CpuId, "50") is not null);
        });

        Assert.True(result.CpuShowsNew, "Value-only tick must actually update the CPU load value (50) on the page.");
        Assert.True(result.Level is not null && result.Level.StartsWith(DensityPrefix, StringComparison.Ordinal),
            $"SysInfo.Page must report its density level after the tick; got '{result.Level}'.");
        Assert.Equal(levelBefore, result.Level);
    }

    // ---- helpers ----

    private static TextBlock FindNumber(Window window, string cardId, string text)
    {
        var found = Descendants<TextBlock>(CardOf(window, cardId))
            .FirstOrDefault(t => (t.Tag as string) == NumberTag && t.Text == text);
        Assert.True(found is not null, $"{cardId} must show a Number TextBlock with text '{text}'.");
        return found!;
    }

    private static List<string> Numbers(Window window, string cardId) =>
        Descendants<TextBlock>(CardOf(window, cardId))
            .Where(t => (t.Tag as string) == NumberTag).Select(t => t.Text).ToList();

    // Walks up from the Number to the nearest ancestor that holds a BarFill: that is the metric row's own bar.
    private static Border RowFill(TextBlock number)
    {
        for (DependencyObject? d = VisualTreeHelper.GetParent(number); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            var fill = Descendants<Border>(d).FirstOrDefault(b => (b.Tag as string) == BarFillTag);
            if (fill is not null) return fill;
        }
        throw new InvalidOperationException($"No BarFill found for Number '{number.Text}'.");
    }

    private static Border TrackOf(Border fill)
    {
        for (DependencyObject? d = VisualTreeHelper.GetParent(fill); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is Border b && (b.Tag as string) == BarTag) return b;
        }
        throw new InvalidOperationException("BarFill is not inside a Bar track.");
    }

    private static (Window Window, FakeTick Tick) ShowPage(UiSession ui, FakeSysInfoSource src)
    {
        var devices = new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) };
        var tick = new FakeTick();
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()))
            { Width = 1140, Height = 800 };
            OpenTurzx.App.Shell.ThemeManager.Apply(ThemeMode.Light, w.Resources);
            w.AttachInfo(src, tick);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.SysInfo");
        ui.Invoke(() =>
        {
            tick.Fire();
            window.UpdateLayout();
            return true;
        });
        return (window, tick);
    }

    // Base telemetry shared by all fixtures; disks and adapters are injected by Fixture().
    private static FakeSysInfoSource Fixture(int disks, int adapters)
    {
        var s = new FakeSysInfoSource();
        s.Set("cpu.model.full", "AMD Ryzen 9 9950X 16-Core Processor");
        s.Set("cpu.model", "Ryzen 9 9950X");
        s.Set("cpu.load", 3);
        s.Set("cpu.clock", 4136);
        s.Set("cpu.temp", 47);

        s.Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
        s.Set("gpu.load", 0);
        s.Set("gpu.clock", 2595);
        s.Set("gpu.temp", 31);
        s.Set("gpu.power", 58);
        s.Set("gpu.mem.used", 2048);
        s.Set("gpu.mem.free", 6144);

        s.Set("ram.total.gb", 16);
        s.Set("ram.used.gb", 24.8);
        s.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");

        s.Set("cpu.fan", 1180);
        s.Set("gpu.fan", 1100);
        s.Set("fan.cpuopt", 1250);
        s.Set("fan.pump", 2650);
        s.Set("fan.case1", 820);
        s.Set("fan.case2", 815);

        for (int i = 0; i < disks; i++)
        {
            var letter = ((char)('C' + i)).ToString();
            s.Drives.Add(letter);
            s.Set("disk.info", $"Test SSD {letter} 1TB|NVMe|1000204886016|{i + 1}", letter);
            s.Set("disk.temp", 35 + i, (i + 1).ToString());
            s.Set("disk.volume.used", 40 + i, letter);
        }

        var names = Enumerable.Range(1, adapters).Select(n => $"Adapter {n}").ToArray();
        s.Set("net.adapters", string.Join("\n", names.Select(n => $"{n}|Ethernet|2500000000")));
        for (int i = 0; i < names.Length; i++)
        {
            s.Set("net.down", 100 + i * 10, names[i]);
            s.Set("net.up", 10 + i, names[i]);
        }
        return s;
    }

    private static DependencyObject CardOf(Window window, string id) =>
        FindVisual(window, id) ?? throw new InvalidOperationException($"Card {id} not found on SysInfo page.");

    private static string? DensityOf(FrameworkElement? root)
    {
        if (root is null) return null;
        if (root.Tag is string tag && tag.StartsWith(DensityPrefix, StringComparison.Ordinal)) return tag;
        var status = AutomationProperties.GetItemStatus(root);
        return status.StartsWith(DensityPrefix, StringComparison.Ordinal) ? status : null;
    }

    private static DependencyObject? FindVisual(DependencyObject root, string automationId)
    {
        if (AutomationProperties.GetAutomationId(root) == automationId) return root;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindVisual(VisualTreeHelper.GetChild(root, i), automationId);
            if (found is not null) return found;
        }
        return null;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private sealed class FakeSysInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new();
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }
}
