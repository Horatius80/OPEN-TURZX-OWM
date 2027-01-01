// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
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

// S25c v2 density contract (docs/specs/S25-sysinfo-page.md, section "S25c v2 per column + smooth fill").
// RED on purpose: SysInfoView still uses the shared L0..L4 levels and reports "density:Lx"; v2 needs one pitch per
// column and reports "density:L<pitch>/R<pitch>".
// v2 contract for the GREEN implementation:
// - Each column fits independently; all cards in one column share one pitch (1 px steps in [22, 32]; 32 is the cap).
// - Derived steps from the column pitch: bar 6 if pitch >= 27 else 4; font 15 if pitch >= 26, 14 if >= 24, else 13;
//   group gap (block-start extra beyond pitch, Storage and Network) 8 if pitch >= 28, 6 if >= 24, else 4.
// - SysInfo.Page (AutomationId "SysInfo.Page") exposes Tag or AutomationProperties.ItemStatus = "density:L<p>/R<p>".
// - Column membership follows SysInfoView.Cards: left CPU, GPU, FANS; right RAM, STORAGE, NETWORK.
// - A column that does not fit at 22 px makes the single page ScrollViewer scroll; no per-card ScrollViewer.
// Measurement conventions (same as S25b): metric value rows = TextBlock Tag "Number"; bars = Border Tag "Bar".
// Row pitch of a card = most frequent delta between consecutive visual lines (distinct Number tops, rounded to 0.5).
// Network block-start gaps are the minority deltas: pitch + one extra gap (residual beyond pitch); font = first Number.
// Storage block gaps (user decision 2027-01-01: half the group gap) are the blank px between two disk row boxes.
// Off-screen 1140x800 MainWindow (UiSession.ShowOffscreen). Pixels/geometry come from the visual tree only.
// No input APIs, no screen capture.
[Collection("Views")]
public class S25cSysInfoDensityTests
{
    private const string PageId = "SysInfo.Page";
    private const string CpuId = "SysInfo.Card.Cpu";
    private const string GpuId = "SysInfo.Card.Gpu";
    private const string RamId = "SysInfo.Card.Ram";
    private const string StorageId = "SysInfo.Card.Storage";
    private const string NetId = "SysInfo.Card.Net";
    private const string FansId = "SysInfo.Card.Fans";
    private const string NumberTag = "Number";
    private const string BarTag = "Bar";
    private const string DensityPrefix = "density:";
    private const double Tol = 0.5;
    private const double PitchCap = 32;
    private const double PitchFloor = 22;

    // Index order matches CardIds. Left column = CPU, GPU, FANS; right column = RAM, STORAGE, NETWORK.
    private static readonly string[] CardIds = { CpuId, GpuId, FansId, RamId, StorageId, NetId };
    private static readonly int[] LeftIdx = { 0, 1, 2 };
    private static readonly int[] RightIdx = { 3, 4, 5 };
    private const int StorageIdx = 4;
    private const int NetIdx = 5;

    private static readonly Regex TagPattern =
        new(@"^density:L(\d+(?:\.\d+)?)/R(\d+(?:\.\d+)?)$", RegexOptions.CultureInvariant);

    // ---- 1. Normal fixture (3 disks, 2 adapters, 6 fans) keeps today's look: both columns 32, no scrollbar ----

    [Fact]
    public void NormalFixture_3Disks_2Adapters_6Fans_BothColumnsPitch32_NoPageScroll()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2));

        var snap = ui.Invoke(() => Snap(window));

        Assert.Equal("density:L32/R32", snap.Level);
        AssertColumn(snap, LeftIdx, 32, "normal left");
        AssertColumn(snap, RightIdx, 32, "normal right");
        Assert.Equal(2, snap.Gaps[StorageIdx].Count);
        AssertNoPageScroll(snap, "normal fixture");
    }

    // ---- 2. Heavy fixture (5 disks, 3 adapters) at 1140x800: left stays 32, right column fits below 32 ----

    [Fact]
    public void HeavyFixture_5Disks_3Adapters_LeftStays32_RightFitsBelow32_DerivedSteps_NoScroll()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 5, adapters: 3));

        var snap = ui.Invoke(() => Snap(window));

        AssertNoPageScroll(snap, "heavy fixture");
        AssertColumn(snap, LeftIdx, 32, "heavy left");
        Assert.True(snap.LeftBottom <= snap.ViewportBottom + Tol,
            $"Left column must fit the viewport at 32 px (bottom {snap.LeftBottom:F1} > viewport bottom {snap.ViewportBottom:F1}).");

        var rightPitch = snap.Pitches[RightIdx[0]];
        Assert.True(rightPitch >= PitchFloor && rightPitch < PitchCap,
            $"Right column pitch must be in [22, 32) for the heavy fixture at 1140x800; was {rightPitch:F1} px.");
        AssertColumn(snap, RightIdx, rightPitch, "heavy right");
        Assert.Equal(4, snap.Gaps[StorageIdx].Count);

        // Largest fitting 1 px step of the pre-2027-01-01 spacing: the height freed by the tighter lists stays empty
        // (it must not raise the pitch). Freed = 4 disk boundaries x (slot + gap/2), minus gap + 2 added under the one RAM line.
        var slot = rightPitch - DerivedLine(rightPitch);
        var freed = 4 * (slot + DerivedGap(rightPitch) / 2) - (DerivedGap(rightPitch) + 2);
        var slack = snap.ViewportBottom - snap.RightBottom - freed;
        Assert.True(slack >= -Tol && slack <= rightPitch + Tol,
            $"Right column bottom must sit the freed {freed:F1} px plus at most one pitch ({rightPitch:F1} px) above the viewport bottom; rest {slack:F1} px.");
        AssertTagMatchesMeasured(snap, "heavy fixture");
    }

    // ---- 3. Extreme fixture (10 disks, 5 adapters): right column hits the floor 22, page scrollbar appears ----

    [Fact]
    public void ExtremeFixture_10Disks_5Adapters_RightPitch22_PageScrollbarVisible_LeftStays32()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 10, adapters: 5));

        var snap = ui.Invoke(() => Snap(window));

        // Left column content is identical to the heavy fixture (only disks and adapters change), so it stays 32.
        Assert.Equal("density:L32/R22", snap.Level);
        AssertColumn(snap, LeftIdx, 32, "extreme left");
        AssertColumn(snap, RightIdx, 22, "extreme right");
        Assert.Equal(9, snap.Gaps[StorageIdx].Count);
        Assert.True(snap.PageScrollVisible,
            $"Extreme fixture must show the single page scrollbar (extent {snap.Extent:F1}, viewport {snap.Viewport:F1}).");
        Assert.True(snap.Extent > snap.Viewport,
            $"Extreme fixture page extent {snap.Extent:F1} must exceed viewport {snap.Viewport:F1}.");
        for (int i = 0; i < CardIds.Length; i++)
        {
            Assert.True(snap.CardScrollers[i] == 0,
                $"{CardIds[i]} must not host its own ScrollViewer (found {snap.CardScrollers[i]}); only the page scrolls.");
        }
    }

    // ---- 4. Resize 1140x800 -> 1140x1000 with the heavy fixture: right pitch increases ----

    [Fact]
    public void ResizeTo1140x1000_HeavyFixture_RightPitchIncreases_LeftStays32()
    {
        using var ui = new UiSession();
        var (window, tick) = ShowPage(ui, Fixture(disks: 5, adapters: 3));
        var before = ui.Invoke(() => Snap(window));
        var rightBefore = before.Pitches[RightIdx[0]];
        Assert.True(rightBefore < PitchCap,
            $"Heavy fixture at 1140x800 must compress the right column below 32 px; was {rightBefore:F1} px.");

        var after = ui.Invoke(() =>
        {
            window.Height = 1000;
            window.UpdateLayout();
            tick.Fire();
            window.UpdateLayout();
            return Snap(window);
        });

        Assert.Equal(1000, Math.Round(after.WindowHeight));
        var rightAfter = after.Pitches[RightIdx[0]];
        Assert.True(rightAfter > rightBefore + Tol,
            $"Right column pitch must increase after resize to 1000 px: {rightBefore:F1} -> {rightAfter:F1} px.");
        AssertColumn(after, LeftIdx, 32, "resized left");
        AssertColumn(after, RightIdx, rightAfter, "resized right");
        Assert.Equal(4, after.Gaps[StorageIdx].Count);
        AssertTagMatchesMeasured(after, "resized heavy fixture");
    }

    // ---- helpers ----

    private sealed record Snapshot(string? Level, double[] Pitches, double[] Bars, double[] Fonts,
        List<double>[] Gaps, bool PageScrollVisible, double Extent, double Viewport, int[] CardScrollers,
        double WindowHeight, double LeftBottom, double RightBottom, double ViewportBottom);

    private static Snapshot Snap(Window window)
    {
        int n = CardIds.Length;
        var pitches = new double[n];
        var bars = new double[n];
        var fonts = new double[n];
        var scrollers = new int[n];
        var gaps = new List<double>[n];
        for (int i = 0; i < n; i++)
        {
            var card = CardOf(window, CardIds[i]);
            pitches[i] = CardPitch(window, card, out var g);
            if (i == StorageIdx) g = DiskBlanks(window, card);
            gaps[i] = g;
            Assert.True(g.All(x => x > Tol),
                $"{CardIds[i]} block-start gap must be positive above the pitch; gaps {string.Join(", ", g.Select(x => x.ToString("F1", CultureInfo.InvariantCulture)))}.");
            var probes = ProbeBarHeights(window, card);
            bars[i] = probes.Count > 0 ? probes[0] : double.NaN;
            var firstNumber = Descendants<TextBlock>(card).FirstOrDefault(t => (t.Tag as string) == NumberTag);
            fonts[i] = firstNumber is null ? double.NaN : firstNumber.FontSize;
            scrollers[i] = Descendants<ScrollViewer>(card).Count();
        }

        var pageRoot = FindVisual(window, PageId) as FrameworkElement;
        Assert.True(pageRoot is not null, $"{PageId} must exist on the MainWindow SysInfo page.");
        var level = DensityOf(pageRoot!);

        var sv = AncestorScrollViewer(CardOf(window, CpuId));
        Assert.True(sv is not null, "SysInfo cards must sit inside the page ScrollViewer.");
        bool pageScroll = sv!.ComputedVerticalScrollBarVisibility == Visibility.Visible;
        double viewportBottom = RectIn(window, sv).Top + sv.ViewportHeight;
        double leftBottom = LeftIdx.Max(i => RectIn(window, CardOf(window, CardIds[i])).Bottom);
        double rightBottom = RightIdx.Max(i => RectIn(window, CardOf(window, CardIds[i])).Bottom);

        return new Snapshot(level, pitches, bars, fonts, gaps, pageScroll, sv.ExtentHeight, sv.ViewportHeight,
            scrollers, window.ActualHeight, leftBottom, rightBottom, viewportBottom);
    }

    // Asserts every card of one column shares the column pitch and the derived bar, font and group gap.
    private static void AssertColumn(Snapshot snap, int[] idx, double pitch, string label)
    {
        Assert.True(pitch >= PitchFloor - Tol && pitch <= PitchCap + Tol && Math.Abs(pitch - Round05(pitch)) < 1e-6,
            $"[{label}] column pitch must be a 0.5 step in [22, 32]; was {pitch:F1} px.");
        var bar = DerivedBar(pitch);
        var font = DerivedFont(pitch);
        var gap = DerivedGap(pitch);
        foreach (var i in idx)
        {
            Assert.True(Math.Abs(snap.Pitches[i] - pitch) <= Tol,
                $"[{label}] {CardIds[i]} pitch must be {pitch:F1} px (column-uniform); was {snap.Pitches[i]:F1} px.");
            Assert.True(Math.Abs(snap.Bars[i] - bar) <= Tol,
                $"[{label}] {CardIds[i]} bar height must be {bar:F1} px at pitch {pitch:F1}; was {snap.Bars[i]:F1} px.");
            Assert.True(Math.Abs(snap.Fonts[i] - font) <= Tol,
                $"[{label}] {CardIds[i]} metric font must be {font:F1} px at pitch {pitch:F1}; was {snap.Fonts[i]:F1} px.");
            if (i == StorageIdx || i == NetIdx)
            {
                Assert.NotEmpty(snap.Gaps[i]);
                var expected = i == StorageIdx ? gap / 2 : gap;
                foreach (var g in snap.Gaps[i])
                {
                    Assert.True(Math.Abs(g - expected) <= Tol,
                        $"[{label}] {CardIds[i]} block-start group gap must be {expected:F1} px at pitch {pitch:F1}; gap {g:F1} px.");
                }
            }
        }
    }

    // Blank px above every disk block but the first: top of its "X: model" row box minus bottom of the row box before it.
    private static List<double> DiskBlanks(Window window, DependencyObject card)
    {
        var rows = Descendants<TextBlock>(card)
            .Where(t => (t.Tag as string) == NumberTag)
            .Select(t => (Grid)VisualTreeHelper.GetParent(t))
            .Select(g => (Rect: RectIn(window, g), Starts: Descendants<TextBlock>(g).Any(t => Regex.IsMatch(t.Text, "^[A-Z]: "))))
            .OrderBy(r => r.Rect.Top)
            .ToList();
        return Enumerable.Range(1, rows.Count - 1)
            .Where(i => rows[i].Starts)
            .Select(i => Round05(rows[i].Rect.Top - rows[i - 1].Rect.Bottom))
            .ToList();
    }

    private static void AssertNoPageScroll(Snapshot snap, string label)
    {
        Assert.False(snap.PageScrollVisible,
            $"[{label}] must not show a page scrollbar at 1140x800 (extent {snap.Extent:F1}, viewport {snap.Viewport:F1}).");
        Assert.True(snap.Extent <= snap.Viewport + Tol,
            $"[{label}] content must fit the viewport (extent {snap.Extent:F1} > viewport {snap.Viewport:F1}).");
        for (int i = 0; i < CardIds.Length; i++)
        {
            Assert.True(snap.CardScrollers[i] == 0,
                $"[{label}] {CardIds[i]} must not host its own ScrollViewer (found {snap.CardScrollers[i]}).");
        }
    }

    // Parses "density:L<p>/R<p>" and checks both values against the measured column pitches.
    private static void AssertTagMatchesMeasured(Snapshot snap, string label)
    {
        Assert.True(snap.Level is not null && TagPattern.IsMatch(snap.Level),
            $"[{label}] SysInfo.Page must report \"density:L<pitch>/R<pitch>\" (Tag or ItemStatus); got '{snap.Level}'.");
        var m = TagPattern.Match(snap.Level!);
        var left = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var right = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        Assert.True(Math.Abs(left - snap.Pitches[LeftIdx[0]]) <= Tol,
            $"[{label}] tag left pitch {left:F1} must match measured left pitch {snap.Pitches[LeftIdx[0]]:F1}.");
        Assert.True(Math.Abs(right - snap.Pitches[RightIdx[0]]) <= Tol,
            $"[{label}] tag right pitch {right:F1} must match measured right pitch {snap.Pitches[RightIdx[0]]:F1}.");
    }

    private static double DerivedBar(double pitch) => pitch >= 27 ? 6 : 4;

    private static double DerivedFont(double pitch) => pitch >= 26 ? 15 : pitch >= 24 ? 14 : 13;

    private static double DerivedLine(double pitch) =>
        Math.Min(DerivedFont(pitch) == 15 ? 22 : DerivedFont(pitch) == 14 ? 20 : 18, pitch - DerivedBar(pitch));

    private static double DerivedGap(double pitch) => pitch >= 28 ? 8 : pitch >= 24 ? 6 : 4;

    private static string? DensityOf(FrameworkElement root)
    {
        if (root.Tag is string tag && tag.StartsWith(DensityPrefix, StringComparison.Ordinal)) return tag;
        var status = AutomationProperties.GetItemStatus(root);
        return status.StartsWith(DensityPrefix, StringComparison.Ordinal) ? status : null;
    }

    // Pitch = most frequent delta between consecutive distinct Number tops of one card (rounded to 0.5 px).
    // Deltas that differ from the pitch by more than Tol are block-start group gaps; they are returned in gaps.
    private static double CardPitch(Window window, DependencyObject card, out List<double> gaps)
    {
        var tops = Descendants<TextBlock>(card)
            .Where(t => (t.Tag as string) == NumberTag)
            .Select(t => Round05(RectIn(window, t).Top))
            .Distinct()
            .OrderBy(x => x)
            .ToArray();
        var deltas = new List<double>();
        for (int i = 1; i < tops.Length; i++) deltas.Add(Round05(tops[i] - tops[i - 1]));

        gaps = new List<double>();
        if (deltas.Count == 0) return double.NaN;
        var pitch = deltas.GroupBy(d => d).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        foreach (var d in deltas)
        {
            // Network adapter blocks carry a header row with no Number TextBlock, so the block-start delta can span one
            // or more hidden rows: strip whole pitches and keep the residual group gap.
            if (Math.Abs(d - pitch) > Tol) gaps.Add(Round05(d - pitch * (Math.Round((d - pitch) / pitch) + 1)));
        }
        return pitch;
    }

    private static double Round05(double v) => Math.Round(v * 2, MidpointRounding.AwayFromZero) / 2;

    private static List<double> ProbeBarHeights(Window window, DependencyObject card) =>
        Descendants<Border>(card).Where(b => (b.Tag as string) == BarTag)
            .Select(b => RectIn(window, b).Height).ToList();

    private static Rect RectIn(Window window, DependencyObject d)
    {
        var fe = (FrameworkElement)d;
        return fe.TransformToAncestor(window).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
    }

    private static DependencyObject CardOf(Window window, string id) =>
        FindVisual(window, id) ?? throw new InvalidOperationException($"Card {id} not found on SysInfo page.");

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

    private static ScrollViewer? AncestorScrollViewer(DependencyObject from)
    {
        for (var d = VisualTreeHelper.GetParent(from); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ScrollViewer sv) return sv;
        }
        return null;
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

    // Base telemetry shared by all fixtures (CPU, GPU, RAM, 6 fans); disks and adapters are injected by Fixture().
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
