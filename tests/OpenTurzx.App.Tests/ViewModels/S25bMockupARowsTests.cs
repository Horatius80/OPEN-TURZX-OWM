// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.Linq;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S25b USER CORRECTION 2026-11-19 (docs/specs/S25-sysinfo-page.md, section "S25b USER CORRECTION").
// Single source of truth = mockup option A (tests/OpenTurzx.App.Tests/Mockups/OwmS25bSysInfoMockupShotTests.cs, Mock.Build).
// RED: the current VM does not yet emit the mockup A row sequence / bar placement.
// Shape per card is asserted as (LabelKey, Value, has-bar). Value = Number + " " + Unit (NBSP normalised to space).
public class S25bMockupARowsTests
{
    private static readonly CultureInfo Cs = CultureInfo.GetCultureInfo("cs-CZ");

    [Fact]
    public void CpuCard_NameThenLoadClockTemp_AllThreeRowsCarryBar()
    {
        using var culture = new CultureScope();
        var vm = Vm(FullSet(), out _);

        var cpu = Group(vm, "sysinfo.group.cpu");
        Assert.Equal(
            new (string? Label, string Value, bool Bar)[]
            {
                (null, "AMD Ryzen 9 9950X 16-Core Processor", false),
                ("sysinfo.label.load", "3 %", true),
                ("sysinfo.label.clock", "4136 MHz", true),
                ("sysinfo.label.temp", "47 °C", true),
            },
            Shape(cpu));
    }

    [Fact]
    public void GpuCard_NameWithTotalThenLoadClockTempPowerMemUsed_AllCarryBar()
    {
        using var culture = new CultureScope();
        var vm = Vm(FullSet(), out _);

        var gpu = Group(vm, "sysinfo.group.gpu");
        Assert.Equal(
            new (string? Label, string Value, bool Bar)[]
            {
                (null, "NVIDIA GeForce RTX 4080 SUPER · 8 GiB", false),
                ("sysinfo.label.load", "0 %", true),
                ("sysinfo.label.clock", "2595 MHz", true),
                ("sysinfo.label.temp", "31 °C", true),
                ("sysinfo.label.power", "58 W", true),
                ("sysinfo.label.mem.used", "2 GiB", true),
            },
            Shape(gpu));
    }

    [Fact]
    public void RamCard_NameLineFirst_ThenUsedAndFreeWithBar_ThenTotalWithoutBar()
    {
        using var culture = new CultureScope();
        var src = FullSet();
        src.Set("ram.used.gb", 6.4);
        var vm = Vm(src, out _);

        var ram = Group(vm, "sysinfo.group.ram");
        Assert.Equal(
            new (string? Label, string Value, bool Bar)[]
            {
                (null, "4× G.SKILL 16 GB DDR5 3600 (jmenovitě 6000)", false),
                ("sysinfo.ram.usedFree", "6,4 / 9,6 GiB", true),
                ("sysinfo.ram.total", "16 GiB", false),
            },
            Shape(ram));
        Assert.Equal(0.4, Row(ram, "sysinfo.ram.usedFree").Fraction!.Value, 6);
    }

    [Fact]
    public void StorageCard_PerDisk_NameWithUsedBar_ThenFreeAndTempWithoutBar()
    {
        using var culture = new CultureScope();
        var vm = Vm(FullSet(), out _);

        var st = Group(vm, "sysinfo.group.storage").Rows;
        // Two fixed drives x (name+used bar, free+temp) = 4 rows; no separate VYUZITO / TEPLOTA rows.
        Assert.Equal(4, st.Count);
        Assert.Equal(new[] { null, "sysinfo.disk.free", null, "sysinfo.disk.free" }, st.Select(r => r.LabelKey).ToArray());
        Assert.Equal(new[] { true, false, true, false }, st.Select(r => r.Fraction is not null).ToArray());

        Assert.Equal("C: Samsung SSD 990 PRO 2TB", N(st[0].Text!));
        Assert.Equal(0.61, st[0].Fraction!.Value, 6);
        Assert.Equal("61 %", N(st[0].Value));
        Assert.Equal("41 °C", N(st[1].Value));
        Assert.Equal("727 GiB zbývá", N(st[1].Text!));

        Assert.Equal("D: WD_BLACK SN850X 4000GB", N(st[2].Text!));
        Assert.Equal(0.38, st[2].Fraction!.Value, 6);
        Assert.Equal("39 °C", N(st[3].Value));
        Assert.Equal("2,26 TiB zbývá", N(st[3].Text!));
    }

    [Fact]
    public void NetworkCard_PerAdapter_LineWithSpeedThenDownAndUpBars()
    {
        using var culture = new CultureScope();
        var src = FullSet();
        src.Set("net.down", 1500, "Ethernet");
        src.Set("net.up", 250, "Ethernet");
        src.Set("net.down", 750, "Wi-Fi");
        src.Set("net.up", 125, "Wi-Fi");
        var vm = Vm(src, out _);

        var net = Group(vm, "sysinfo.group.network");
        Assert.Equal(1, net.Column);
        Assert.Equal(
            new (string? Label, string Value, bool Bar)[]
            {
                (null, "Ethernet · Intel(R) Ethernet Controller I225-V · 2,5 Gb/s", false),
                ("sysinfo.net.down", "1,5 MiB/s", true),
                ("sysinfo.net.up", "250 KiB/s", true),
                (null, "Wi-Fi · Intel(R) Wi-Fi 6E AX211 160MHz · 1,2 Gb/s", false),
                ("sysinfo.net.down", "750 KiB/s", true),
                ("sysinfo.net.up", "125 KiB/s", true),
            },
            Shape(net));
    }

    [Fact]
    public void PeakRows_ClockPowerNet_FractionIsValueOverSessionPeak()
    {
        using var culture = new CultureScope();
        var src = FullSet();
        src.Set("net.down", 1500, "Ethernet");
        src.Set("net.up", 250, "Ethernet");
        var vm = Vm(src, out var tick);

        // First sample sets the session peak: fraction 1.0.
        Assert.Equal(1.0, Row(Group(vm, "sysinfo.group.cpu"), "sysinfo.label.clock").Fraction!.Value, 6);
        Assert.Equal(1.0, Row(Group(vm, "sysinfo.group.gpu"), "sysinfo.label.power").Fraction!.Value, 6);
        Assert.Equal(1.0, Row(Group(vm, "sysinfo.group.network"), "sysinfo.net.down").Fraction!.Value, 6);
        Assert.Equal(1.0, Row(Group(vm, "sysinfo.group.network"), "sysinfo.net.up").Fraction!.Value, 6);

        // Lower second sample: fraction = value / peak (< 1), peak stays at the first sample.
        src.Set("cpu.clock", 2068);
        src.Set("gpu.power", 29);
        src.Set("net.down", 750, "Ethernet");
        src.Set("net.up", 125, "Ethernet");
        tick.Fire();

        Assert.Equal(0.5, Row(Group(vm, "sysinfo.group.cpu"), "sysinfo.label.clock").Fraction!.Value, 6);
        Assert.Equal(0.5, Row(Group(vm, "sysinfo.group.gpu"), "sysinfo.label.power").Fraction!.Value, 6);
        Assert.Equal(0.5, Row(Group(vm, "sysinfo.group.network"), "sysinfo.net.down").Fraction!.Value, 6);
        Assert.Equal(0.5, Row(Group(vm, "sysinfo.group.network"), "sysinfo.net.up").Fraction!.Value, 6);
    }

    // S25b USER 2026-11-19 (docs/specs/S25-sysinfo-page.md, "review of f254af5 shot"): FANS card ALWAYS shown, left column after GPU.
    // No fan sensor at all: a row at 0 RPM for the CPU fan, CPU OPT, the pump and CASE 1-8. With sensors: only the reported ones.
    // The GPU fan is a row of the GPU card.
    private static readonly string[] FanLabelKeys =
    {
        "sysinfo.fan.cpu", "sysinfo.fan.cpuopt", "sysinfo.fan.pump",
        "sysinfo.fan.case1", "sysinfo.fan.case2", "sysinfo.fan.case3", "sysinfo.fan.case4",
        "sysinfo.fan.case5", "sysinfo.fan.case6", "sysinfo.fan.case7", "sysinfo.fan.case8",
    };

    [Fact]
    public void FansCard_AlwaysPresent_LeftColumnAfterGpu_RowsInOrder()
    {
        using var culture = new CultureScope();
        var vm = Vm(new FakeInfoSource(), out _);

        var fans = Group(vm, "sysinfo.group.fans");
        var order = vm.Groups.Select(g => g.TitleKey).ToList();
        Assert.Equal(0, fans.Column);
        Assert.True(order.IndexOf("sysinfo.group.fans") > order.IndexOf("sysinfo.group.gpu"),
            $"FANS must come after GPU in the left column; order: {string.Join(", ", order)}.");
        Assert.Equal(FanLabelKeys, fans.Rows.Select(r => r.LabelKey).ToArray());
    }

    [Fact]
    public void FansRow_CpuOpt_ReadsFanCpuOptSource_ShowsRpm()
    {
        using var culture = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("fan.cpuopt", 1250);
        var vm = Vm(src, out _);

        var fans = Group(vm, "sysinfo.group.fans");
        Assert.Equal("1250 RPM", N(Row(fans, "sysinfo.fan.cpuopt").Value));
    }

    [Fact]
    public void FansRows_WithoutSource_ShowZeroRpm_EmptyBarAtZero()
    {
        using var culture = new CultureScope();
        var vm = Vm(new FakeInfoSource(), out _);

        var fans = Group(vm, "sysinfo.group.fans");
        foreach (var key in FanLabelKeys)
        {
            var r = Row(fans, key);
            Assert.Equal("0", N(r.Number));
            Assert.Equal("RPM", N(r.Unit));
            Assert.Equal("0 RPM", N(r.Value));
            Assert.Equal(0.0, FractionOf(r), 6);
        }
    }

    [Fact]
    public void FansRows_RpmFromSources_FractionIsValueOverSessionPeak()
    {
        using var culture = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("cpu.fan", 900);
        src.Set("gpu.fan", 1800);
        src.Set("fan.pump", 720);
        src.Set("fan.case1", 480);
        src.Set("fan.case2", 360);
        var vm = Vm(src, out var tick);

        var fans = Group(vm, "sysinfo.group.fans");
        Assert.Equal("900 RPM", N(Row(fans, "sysinfo.fan.cpu").Value));
        Assert.Equal("1800 RPM", N(Row(Group(vm, "sysinfo.group.gpu"), "sysinfo.label.fanpct").Value));
        Assert.Equal("720 RPM", N(Row(fans, "sysinfo.fan.pump").Value));
        Assert.Equal("480 RPM", N(Row(fans, "sysinfo.fan.case1").Value));
        Assert.Equal("360 RPM", N(Row(fans, "sysinfo.fan.case2").Value));
        Assert.Equal(new[] { "sysinfo.fan.cpu", "sysinfo.fan.pump", "sysinfo.fan.case1", "sysinfo.fan.case2" }, fans.Rows.Select(r => r.LabelKey).ToArray());
        Assert.Equal(1.0, FractionOf(Row(fans, "sysinfo.fan.cpu")), 6);

        src.Set("cpu.fan", 450);
        tick.Fire();
        Assert.Equal("450 RPM", N(Row(Group(vm, "sysinfo.group.fans"), "sysinfo.fan.cpu").Value));
        Assert.Equal(0.5, FractionOf(Row(Group(vm, "sysinfo.group.fans"), "sysinfo.fan.cpu")), 6);
    }

    private static double FractionOf(SysInfoRow r)
    {
        Assert.NotNull(r.Fraction);
        return r.Fraction!.Value;
    }

    private static SysInfoViewModel Vm(FakeInfoSource src, out FakeTick tick)
    {
        tick = new FakeTick();
        var vm = new SysInfoViewModel(src, tick, Text);
        tick.Fire();
        return vm;
    }

    private static string Text(string key) => key switch
    {
        "info.ram.rated" => "(jmenovitě {mts})",
        "sysinfo.disk.free" => "{size} zbývá",
        _ => key,
    };

    private static SysInfoGroup Group(SysInfoViewModel vm, string titleKey) =>
        vm.Groups.Single(g => g.TitleKey == titleKey);

    private static SysInfoRow Row(SysInfoGroup g, string labelKey) =>
        g.Rows.Single(r => r.LabelKey == labelKey);

    private static (string? Label, string Value, bool Bar)[] Shape(SysInfoGroup g) =>
        g.Rows.Select(r => (r.LabelKey, N(r.Value), r.Fraction is not null)).ToArray();

    private static string N(string s) => s.Replace(' ', ' ').Replace(' ', ' ');

    private static double FreeGb(SysInfoRow r) =>
        double.Parse(N(r.Number), NumberStyles.Float, Cs) * (N(r.Unit) == "TiB" ? 1024.0 : 1.0);

    // Full hardware set, mockup A values: two fixed drives, two NICs, one DIMM-group line.
    private static FakeInfoSource FullSet()
    {
        var s = new FakeInfoSource();
        s.Set("cpu.model.full", "AMD Ryzen 9 9950X 16-Core Processor");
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
        s.Set("ram.used.gb", 6.4);
        s.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");

        s.Drives.AddRange(new[] { "D", "C" }); // unsorted on purpose; VM sorts by letter
        s.Set("disk.info", "Samsung SSD 990 PRO 2TB|NVMe|2000398934016|1", "C");
        s.Set("disk.info", "WD_BLACK SN850X 4000GB|NVMe|4000787030016|2", "D");
        s.Set("disk.volume.used", 61, "C");
        s.Set("disk.volume.used", 38, "D");
        s.Set("disk.temp", 41, "1");
        s.Set("disk.temp", 39, "2");

        s.Set("net.adapters",
            "Ethernet|Intel(R) Ethernet Controller I225-V|2500000000\n" +
            "Wi-Fi|Intel(R) Wi-Fi 6E AX211 160MHz|1200000000");
        return s;
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _previous = CultureInfo.CurrentCulture;

        public CultureScope()
        {
            CultureInfo.CurrentCulture = new CultureInfo("cs-CZ");
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _previous;
        }
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeInfoSource : IInfoTelemetrySource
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
}
