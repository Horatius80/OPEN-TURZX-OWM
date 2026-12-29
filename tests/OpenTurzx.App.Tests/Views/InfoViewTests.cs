// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S14 sec 2.4 / U7 RED: Info dashboard view (Views\InfoView.xaml bound to InfoViewModel).
// Off-screen non-activating STA windows (UiSession), UIA walk via UiTree, fixed sample telemetry.
[Collection("Views")]
public class InfoViewTests
{
    private const string Em = "—";

    private static readonly string[] S14InfoIds =
    {
        "Info.Page",
        "Info.Cpu.Card", "Info.Cpu.Model", "Info.Cpu.Load", "Info.Cpu.Temp", "Info.Cpu.Clock", "Info.Cpu.Fan",
        "Info.Gpu.Card", "Info.Gpu.Model", "Info.Gpu.Load", "Info.Gpu.Temp", "Info.Gpu.Clock", "Info.Gpu.Fan",
        "Info.Ram.Card", "Info.Ram.Total", "Info.Ram.Load", "Info.Ram.Free", "Info.Ram.Used",
        "Info.Net.Card", "Info.Net.Up", "Info.Net.Down", "Info.Net.Graph",
        "Info.Sys.Card", "Info.Sys.Disk1", "Info.Sys.Disk2", "Info.Sys.Disk3", "Info.Sys.Disk4",
        "Info.Sys.DiskTemp", "Info.Sys.DiskActivity",
        "Info.Data.Card", "Info.Data.CpuPower", "Info.Data.CpuVoltage", "Info.Data.GpuPower", "Info.Data.GpuVoltage",
        "Info.Data.Note",
    };

    // Value fields that must show the em dash when S06 returns null for everything.
    private static readonly string[] ValueIds =
    {
        "Info.Cpu.Load", "Info.Cpu.Temp", "Info.Cpu.Clock", "Info.Cpu.Fan",
        "Info.Gpu.Load", "Info.Gpu.Temp", "Info.Gpu.Clock", "Info.Gpu.Fan",
        "Info.Ram.Load", "Info.Ram.Free", "Info.Ram.Used",
        "Info.Net.Up", "Info.Net.Down",
        "Info.Sys.DiskTemp", "Info.Sys.DiskActivity",
        "Info.Data.CpuPower", "Info.Data.CpuVoltage", "Info.Data.GpuPower", "Info.Data.GpuVoltage",
    };

    [Fact]
    public void Page_HostsThreeByTwoGrid_AtAnyWidth_NoResponsiveBreakpoint()
    {
        using var ui = new UiSession();
        var (found, wideCols, wideRows, narrowCols) = ui.Invoke(() =>
        {
            var w = ui.ShowOffscreen(() => Build(1200, SampleA()));
            var view = (InfoView)w.Content;
            view.Width = 900;
            w.UpdateLayout();
            var page = Find(w, "Info.Page") as Grid;
            int wc = page?.ColumnDefinitions.Count ?? 0;
            int wr = page?.RowDefinitions.Count ?? 0;
            view.Width = 700;
            w.UpdateLayout();
            int nc = (Find(w, "Info.Page") as Grid)?.ColumnDefinitions.Count ?? 0;
            return (page is not null, wc, wr, nc);
        });

        Assert.True(found, "Info.Page must exist and host a Grid (S14 2.4).");
        Assert.Equal(3, wideCols);
        Assert.Equal(2, wideRows);
        // S14 sec 2.3 / S09 WIN-FIX: no breakpoints, Info stays 3 columns (replaces old 1-column below 760 rule).
        Assert.Equal(3, narrowCols);
    }

    [Fact]
    public void AllS14InfoIds_ArePresentInUiaTree()
    {
        using var ui = new UiSession();
        var ids = ui.Invoke(() =>
        {
            var w = ui.ShowOffscreen(() => Build(1200, SampleA()));
            return UiTree.Walk(w).Select(n => n.AutomationId ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        });

        var missing = S14InfoIds.Where(id => !ids.Contains(id)).ToArray();
        Assert.Empty(missing);
    }

    [Fact]
    public void HeroNumbers_ShowSampleValues_AndUseHueBrushes()
    {
        using var ui = new UiSession();
        var result = ui.Invoke(() =>
        {
            var w = ui.ShowOffscreen(() => Build(1200, SampleA()));
            var names = UiTree.Walk(w)
                .Where(n => !string.IsNullOrEmpty(n.AutomationId))
                .GroupBy(n => n.AutomationId!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Name ?? string.Empty, StringComparer.Ordinal);
            var cpu = w.TryFindResource("Info.HdrCpu") as SolidColorBrush;
            var gpu = w.TryFindResource("Info.HdrGpu") as SolidColorBrush;
            var ram = w.TryFindResource("Info.HdrRam") as SolidColorBrush;
            var cpuCard = Find(w, "Info.Cpu.Card");
            var gpuCard = Find(w, "Info.Gpu.Card");
            var ramCard = Find(w, "Info.Ram.Card");
            return (
                names,
                cpu?.Color, gpu?.Color, ram?.Color,
                cpuCard is not null && cpu is not null && PaintsColor(cpuCard, cpu.Color),
                gpuCard is not null && gpu is not null && PaintsColor(gpuCard, gpu.Color),
                ramCard is not null && ram is not null && PaintsColor(ramCard, ram.Color));
        });

        Assert.Equal("42%", result.names.GetValueOrDefault("Info.Cpu.Load"));
        Assert.Equal("37%", result.names.GetValueOrDefault("Info.Gpu.Load"));
        Assert.Equal("61%", result.names.GetValueOrDefault("Info.Ram.Load"));
        Assert.True(result.Item2.HasValue, "Info.HdrCpu must resolve (S28).");
        Assert.True(result.Item3.HasValue, "Info.HdrGpu must resolve (S28).");
        Assert.True(result.Item4.HasValue, "Info.HdrRam must resolve (S28).");
        Assert.True(result.Item5, "Info.Cpu.Card must paint Info.HdrCpu (S28 19f6547).");
        Assert.True(result.Item6, "Info.Gpu.Card must paint Info.HdrGpu (S28 19f6547).");
        Assert.True(result.Item7, "Info.Ram.Card must paint Info.HdrRam (S28 19f6547).");
    }

    [Fact]
    public void AllNullSet_ShowsEmDash_InEveryValueField_NeverZero()
    {
        using var ui = new UiSession();
        var names = ui.Invoke(() =>
        {
            var w = ui.ShowOffscreen(() => Build(1200, new FakeInfo()));
            return UiTree.Walk(w)
                .Where(n => !string.IsNullOrEmpty(n.AutomationId))
                .GroupBy(n => n.AutomationId!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Name ?? string.Empty, StringComparer.Ordinal);
        });

        foreach (var id in ValueIds)
        {
            Assert.True(names.TryGetValue(id, out var text), $"{id} must be present in the all-null set.");
            Assert.Equal(Em, text);
        }
    }

    [Fact]
    public void Sparkline_HasOnePointPerHistorySample()
    {
        using var ui = new UiSession();
        var (graph, counts) = ui.Invoke(() =>
        {
            var w = ui.ShowOffscreen(() => Build(1200, SampleA().WithHistory(60)));
            var g = Find(w, "Info.Net.Graph");
            var c = g is null ? Array.Empty<int>() : Descendants<Polyline>(g).Select(p => p.Points.Count).ToArray();
            return (g is not null, c);
        });

        Assert.True(graph, "Info.Net.Graph must exist (S14 2.4 sparkline).");
        Assert.Equal(2, counts.Length);
        Assert.All(counts, n => Assert.Equal(60, n));
    }

    [Fact]
    public void DiskRings_OnePerFixedDrive()
    {
        using var ui = new UiSession();
        var found = ui.Invoke(() =>
        {
            var src = SampleA();
            src.Drives.Clear();
            src.Drives.AddRange(new[] { "C", "D" });
            var w = ui.ShowOffscreen(() => Build(1200, src));
            return UiTree.Walk(w)
                .Select(n => n.AutomationId ?? string.Empty)
                .Where(id => id.StartsWith("Info.Sys.Disk", StringComparison.Ordinal) && id.Length == "Info.Sys.Disk1".Length)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
        });

        Assert.Equal(new[] { "Info.Sys.Disk1", "Info.Sys.Disk2" }, found);
    }

    // T238 / S35 sec 1 (UD:127 Q8): metric row pitch 67.5 +-1, section label ~x0.81, bottom-row text ~13/16.
    [Theory]
    [InlineData("Cpu", "Temp", "Clock", "Fan")]
    [InlineData("Gpu", "Temp", "Clock", "Fan")]
    [InlineData("Ram", "Free", "Used", "")]
    public void MetricRows_PitchIs67p5(string card, string a, string b, string c)
    {
        using var ui = new UiSession();
        var ys = ui.Invoke(() =>
        {
            var w = ui.ShowOffscreen(() => Build(1200, SampleA()));
            w.UpdateLayout();
            var ids = new[] { a, b, c }.Where(x => x.Length > 0).ToArray();
            return ids.Select(id =>
            {
                var fe = Find(w, "Info." + card + "." + id)!;
                return fe.TransformToAncestor(w).Transform(new Point(0, 0)).Y;
            }).ToArray();
        });
        for (int i = 1; i < ys.Length; i++)
            Assert.InRange(ys[i] - ys[i - 1], 66.5, 68.5);
    }

    [Fact]
    public void SectionLabel_AndBottomRowText_UseS35Sizes()
    {
        using var ui = new UiSession();
        var (strip, bottom) = ui.Invoke(() =>
        {
            var w = ui.ShowOffscreen(() => Build(1200, SampleA()));
            w.UpdateLayout();
            var hero = Descendants<TextBlock>(w).First(t => Equals(t.Tag, "Hero")).FontSize; // scales with s; strip title is code-sized (ApplyS17Metrics)
            var st = Descendants<TextBlock>(w).Where(t => Equals(t.Tag, "StripTitle")).Select(t => t.FontSize / hero).ToArray();
            var bt = new[] { "Info.Net.Up", "Info.Net.Down", "Info.Data.CpuPower", "Info.Data.GpuVoltage", "Info.Sys.DiskRow.Label", "Info.Sys.DiskRow.Value" }
                .Select(id => ((TextBlock)Find(w, id)!).FontSize).ToArray();
            return (st, bt);
        });
        Assert.Equal(3, strip.Length);
        Assert.All(strip, f => Assert.InRange(f, 0.24, 0.27)); // old 19/0.7 vs 60/0.689 = 0.31; new 15.4 -> 0.253
        Assert.All(bottom, f => Assert.InRange(f, 15.0, 16.2));
    }

    [Fact]
    public void ProductionComposition_MainWindowHost_ExposesTelemetryFedInfoSource()
    {
        // Seam probe: MainWindowHost must expose the IInfoTelemetrySource it wires into InfoViewModel.
        // Tick-level check (fake engine value in Info.Cpu.Load after a tick) runs once the seam exists.
        var host = MainWindowHost.Compose(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ares-info-compose"), "en",
            noActivate: true, autostart: null, devices: null, useRealLibrary: false);
        var prop = typeof(MainWindowHost).GetProperty("InfoTelemetrySource",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.NotNull(prop);
        var source = prop!.GetValue(host);
        Assert.NotNull(source);
        Assert.IsAssignableFrom<IInfoTelemetrySource>(source);
    }

    // ---- helpers ----

    private static Window Build(double width, IInfoTelemetrySource src)
    {
        var vm = new InfoViewModel(src, new NoTick());
        vm.Refresh();
        var w = new Window
        {
            Width = width,
            Height = 900,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            Left = -32000,
            Top = -32000,
            Content = new InfoView(vm),
        };
        OpenTurzx.App.Shell.ThemeManager.Apply(ThemeMode.Dark, w.Resources);
        return w;
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = Find(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T self) yield return self;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var d in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return d;
        }
    }

    private static bool PaintsColor(DependencyObject root, Color color) =>
        Descendants<Shape>(root).Any(s => s.Fill is SolidColorBrush f && f.Color == color)
        || Descendants<Border>(root).Any(b =>
            (b.Background is SolidColorBrush bg && bg.Color == color)
            || (b.BorderBrush is SolidColorBrush bd && bd.Color == color));

    private static FakeInfo SampleA()
    {
        var f = new FakeInfo();
        f.Drives.AddRange(new[] { "C", "D", "E", "F" });
        f.Set("cpu.model", "Test CPU").Set("cpu.load", 42).Set("cpu.temp", 55).Set("cpu.clock", 4200).Set("cpu.fan", 1200)
            .Set("gpu.model", "Test GPU").Set("gpu.load", 37).Set("gpu.temp", 60).Set("gpu.clock", 1800).Set("gpu.fan", 900)
            .Set("ram.total.gb", 32).Set("ram.load", 61).Set("ram.free", 8192).Set("ram.used", 24576)
            .Set("net.up", 150).Set("net.down", 2048)
            .Set("disk.volume.used", 45, "C").Set("disk.volume.used", 30, "D")
            .Set("disk.volume.used", 10, "E").Set("disk.volume.used", 5, "F")
            .Set("disk.temp", 38, "1").Set("disk.activity", 12, "1")
            .Set("cpu.power", 65).Set("cpu.voltage", 1.12).Set("gpu.power", 150).Set("gpu.voltage", 0.95);
        return f;
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    private sealed class FakeInfo : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();
        private readonly Dictionary<string, IReadOnlyList<object?>> _histories = new();

        public List<string> Drives { get; } = new();
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }

        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public FakeInfo Set(string key, object? value, string sub = "")
        {
            _values[key + "|" + sub] = value;
            return this;
        }

        public FakeInfo WithHistory(int n)
        {
            var samples = Enumerable.Range(0, n).Select(i => (object?)(double)i).ToArray();
            _histories["net.down|"] = samples;
            _histories["net.up|"] = samples;
            return this;
        }

        public object? Get(string key, string sub = "") => _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) =>
            _histories.TryGetValue(key + "|" + sub, out var h) ? h : Array.Empty<object?>();
    }
}
