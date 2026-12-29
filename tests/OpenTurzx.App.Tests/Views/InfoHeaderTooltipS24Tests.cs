// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S24 Brief C RED: Info header name TextBlocks (CPU model, GPU model, RAM total) must expose the raw
// VM tip (CpuTipText / GpuTipText / RamTipText) as ToolTip and AutomationProperties.HelpText.
// Off-screen non-activating STA windows (UiSession), no input APIs, fixed sample telemetry.
[Collection("Views")]
public class InfoHeaderTooltipS24Tests
{
    private const string CpuId = "Info.Cpu.Model";
    private const string GpuId = "Info.Gpu.Model";
    private const string RamId = "Info.Ram.Total";

    private const string CpuFull = "AMD Ryzen 9 9950X 16-Core Processor";
    private const string CpuShort = "Ryzen 9 9950X";
    private const string GpuFull = "NVIDIA GeForce RTX 4080 SUPER";
    private const string GpuShort = "RTX 4080 SUPER";
    private const string RamModules = "DIMM A1: 16 GB DDR5 6000 MT/s\nDIMM B1: 16 GB DDR5 6000 MT/s";
    private const string RamTip = RamModules + "\nTotal 32 GiB";

    [Fact]
    public void CpuHeader_ToolTip_EqualsVmTip_WhenShownNameIsShort()
    {
        using var ui = new UiSession();
        var p = ui.Invoke(() => Probe(ui, CpuId, SampleTips(), vm => vm.CpuTipText));

        Assert.True(p.Found, "Info.Cpu.Model must exist (S14 2.4).");
        Assert.Equal(CpuFull, p.Vm);
        Assert.NotEqual(p.Vm, p.Shown);
        Assert.Equal(CpuFull, p.ToolTip);
    }

    [Fact]
    public void CpuHeader_HelpText_EqualsVmTip_WhenShownNameIsShort()
    {
        using var ui = new UiSession();
        var p = ui.Invoke(() => Probe(ui, CpuId, SampleTips(), vm => vm.CpuTipText));

        Assert.True(p.Found, "Info.Cpu.Model must exist (S14 2.4).");
        Assert.Equal(CpuFull, p.Vm);
        Assert.NotEqual(p.Vm, p.Shown);
        Assert.Equal(CpuFull, p.HelpText);
    }

    [Fact]
    public void GpuHeader_ToolTip_AndHelpText_EqualVmTip()
    {
        using var ui = new UiSession();
        var p = ui.Invoke(() => Probe(ui, GpuId, SampleTips(), vm => vm.GpuTipText));

        Assert.True(p.Found, "Info.Gpu.Model must exist (S14 2.4).");
        Assert.Equal(GpuFull, p.Vm);
        Assert.NotEqual(p.Vm, p.Shown);
        Assert.Equal(GpuFull, p.ToolTip);
        Assert.Equal(GpuFull, p.HelpText);
    }

    [Fact]
    public void RamHeader_ToolTip_AndHelpText_EqualMultiLineVmTip()
    {
        using var ui = new UiSession();
        var p = ui.Invoke(() => Probe(ui, RamId, SampleTips(), vm => vm.RamTipText));

        Assert.True(p.Found, "Info.Ram.Total must exist (S14 2.4).");
        Assert.Equal(RamTip, p.Vm);
        Assert.Contains("\n", p.ToolTip ?? string.Empty);
        Assert.Equal(RamTip, p.ToolTip);
        Assert.Equal(RamTip, p.HelpText);
    }

    [Fact]
    public void NullTips_LeaveNoToolTip_AndEmptyHelpText_OnAllThreeHeaders()
    {
        using var ui = new UiSession();
        var probes = ui.Invoke(() => new[]
        {
            Probe(ui, CpuId, new FakeInfo(), vm => vm.CpuTipText),
            Probe(ui, GpuId, new FakeInfo(), vm => vm.GpuTipText),
            Probe(ui, RamId, new FakeInfo(), vm => vm.RamTipText),
        });

        foreach (var p in probes)
        {
            Assert.True(p.Found, "Header TextBlock must exist in the all-null set.");
            Assert.Null(p.Vm);
            Assert.Null(p.ToolTip);
            Assert.Equal(string.Empty, p.HelpText);
        }
    }

    [Fact]
    public void CpuHeader_ToolTipAndHelpText_FollowVmChange_AfterTick()
    {
        using var ui = new UiSession();
        var (cpuTip, toolTip, help, expectedBefore) = ui.Invoke(() =>
        {
            var src = SampleTips();
            var tick = new FakeTick();
            var (w, vm) = BuildWithVm(ui, src, tick);
            var before = Find(w, CpuId) as TextBlock;
            var beforeTip = before?.ToolTip as string;

            src.Set("cpu.model.full", "Intel Core Ultra 9 285K");
            tick.Raise();

            var after = Find(w, CpuId) as TextBlock;
            return (vm.CpuTipText, after?.ToolTip as string,
                after is null ? null : AutomationProperties.GetHelpText(after), beforeTip);
        });

        Assert.Equal(CpuFull, expectedBefore);
        Assert.Equal("Intel Core Ultra 9 285K", cpuTip);
        Assert.Equal("Intel Core Ultra 9 285K", toolTip);
        Assert.Equal("Intel Core Ultra 9 285K", help);
    }

    // ---- helpers ----

    private readonly record struct Probe_(bool Found, string Shown, string? Vm, string? ToolTip, string? HelpText);

    private static Probe_ Probe(UiSession ui, string id, FakeInfo src, Func<InfoViewModel, string?> tip)
    {
        var (w, vm) = BuildWithVm(ui, src, new FakeTick());
        var el = Find(w, id) as TextBlock;
        return new Probe_(
            el is not null,
            el?.Text ?? string.Empty,
            tip(vm),
            el?.ToolTip as string,
            el is null ? null : AutomationProperties.GetHelpText(el));
    }

    private static (Window Window, InfoViewModel Vm) BuildWithVm(UiSession ui, IInfoTelemetrySource src, IUiTick tick)
    {
        var vm = new InfoViewModel(src, tick);
        vm.Refresh();
        var w = ui.ShowOffscreen(() => MakeWindow(vm));
        w.UpdateLayout();
        return (w, vm);
    }

    private static Window MakeWindow(InfoViewModel vm)
    {
        var w = new Window
        {
            Width = 1200,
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

    private static FakeInfo SampleTips()
    {
        var f = new FakeInfo();
        f.Set("cpu.model", CpuShort).Set("cpu.model.full", CpuFull)
            .Set("gpu.model", GpuShort).Set("gpu.model.full", GpuFull)
            .Set("ram.total.gb", 32).Set("ram.modules", RamModules);
        return f;
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Raise() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeInfo : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new();
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }

        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public FakeInfo Set(string key, object? value, string sub = "")
        {
            _values[key + "|" + sub] = value;
            return this;
        }

        public object? Get(string key, string sub = "") => _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }
}
