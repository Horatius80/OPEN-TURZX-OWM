// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.Linq;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S25 SysInfo page (spec docs/specs/S25-sysinfo-page.md, Layout v3, mockup work/owm-look/s25-sysinfo-mockup-v3.png).
// RED: SysInfoViewModel / SysInfoGroup / SysInfoRow do not exist yet.
// Pure VM: fake telemetry source + fake 1 Hz tick. Culture pinned to cs-CZ (decimal comma, NBSP before units).
// Number-unit pairs use NBSP (U+00A0) so "1,82 TiB" never wraps; degree sign has no space.
public class SysInfoViewModelTests
{
    private const string Nbsp = " ";

    [Fact]
    public void CpuGroup_NameRowFromFullModel_ThenLoadClockTemp()
    {
        using var _ = new CultureScope();
        var src = FullSet();
        src.Set("cpu.model", "Ryzen 9 9950X"); // shortened key must NOT be used
        var vm = Load(src);

        var cpu = Group(vm, "sysinfo.group.cpu");
        Assert.Equal(0, cpu.Column);
        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "AMD Ryzen 9 9950X 16-Core Processor"),
                ("sysinfo.label.load", "3" + Nbsp + "%"),
                ("sysinfo.label.clock", "4136" + Nbsp + "MHz"),
                ("sysinfo.label.temp", "47 °C"),
            },
            Rows(cpu));
    }

    [Fact]
    public void GpuGroup_ShowsMemoryAndPower_WhenPresent()
    {
        using var _ = new CultureScope();
        var vm = Load(FullSet());

        var gpu = Group(vm, "sysinfo.group.gpu");
        Assert.Equal(0, gpu.Column); // S25b final order: left CPU/GPU/FANS
        // VRAM total = gpu.mem.used + gpu.mem.free = 8192 MB = 8 GB
        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "NVIDIA GeForce RTX 4080 SUPER · 8" + Nbsp + "GiB"),
                ("sysinfo.label.load", "0" + Nbsp + "%"),
                ("sysinfo.label.clock", "2595" + Nbsp + "MHz"),
                ("sysinfo.label.temp", "31 °C"),
                ("sysinfo.label.power", "58" + Nbsp + "W"),
                ("sysinfo.label.mem.used", "2" + Nbsp + "GiB"),
            },
            Rows(gpu));
    }

    [Fact]
    public void GpuGroup_HidesMemoryAndPower_WhenAbsent()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
        src.Set("gpu.load", 12);
        var vm = Load(src);

        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "NVIDIA GeForce RTX 4080 SUPER"),
                ("sysinfo.label.load", "12" + Nbsp + "%"),
            },
            Rows(Group(vm, "sysinfo.group.gpu")));
    }

    [Fact]
    public void RamGroup_TotalUsedOneDecimalAndModuleLines_WithRatedExpanded()
    {
        using var _ = new CultureScope();
        var src = FullSet();
        src.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}\n2× Kingston 8 GB DDR4 2666");
        var vm = Load(src);

        var ram = Group(vm, "sysinfo.group.ram");
        Assert.Equal(1, ram.Column); // S25b final order: right RAM/STORAGE/NETWORK
        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "4× G.SKILL 16 GB DDR5 3600 (jmenovitě 6000)"),
                (null, "2× Kingston 8 GB DDR4 2666"),
                ("sysinfo.ram.usedFree", "24,8 / 0,0" + Nbsp + "GiB"),
                ("sysinfo.ram.total", "16" + Nbsp + "GiB"),
            },
            Rows(ram));
    }

    [Fact]
    public void RamGroup_PartNumberRowHidden_WhenNotProvided()
    {
        using var _ = new CultureScope();
        var vm = Load(FullSet());

        var ram = Group(vm, "sysinfo.group.ram");
        Assert.Equal(3, ram.Rows.Count); // non-empty group, so the absence check below is meaningful
        Assert.DoesNotContain(ram.Rows, r => r.LabelKey == "sysinfo.ram.part");
    }

    [Fact]
    public void StorageGroup_NameUsedRowAndFreeTempRowPerFixedDrive_SortedByLetter()
    {
        using var _ = new CultureScope();
        var vm = Load(FullSet());

        var storage = Group(vm, "sysinfo.group.storage");
        Assert.Equal(1, storage.Column); // S25b final order: right column
        // S25b mockup A: row 1 = literal "<letter>: <model>" + used %, row 2 = free text + temp.
        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "C: Samsung SSD 990 PRO 2TB|61" + Nbsp + "%"),
                ("sysinfo.disk.free", "727" + Nbsp + "GiB zbývá|41 °C"),
                (null, "D: WD_BLACK SN850X 4000GB|38" + Nbsp + "%"),
                ("sysinfo.disk.free", "2,26" + Nbsp + "TiB zbývá|39 °C"),
            },
            Rows(storage));
    }

    [Fact]
    public void StorageGroup_SizeBelowOneTb_ShowsWholeGb_AndFreeTempHiddenWhenAbsent()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Drives.Add("E");
        src.Set("disk.info", "Crucial MX500 500GB|SATA|536870912000|3", "E"); // exactly 500 GiB
        var vm = Load(src);

        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "E: Crucial MX500 500GB|"),
            },
            Rows(Group(vm, "sysinfo.group.storage")));
    }

    [Fact]
    public void StorageGroup_UsageOnly_ShowsUsedAndFreeWithoutTemp()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Drives.Add("E");
        src.Set("disk.info", "Crucial MX500 500GB|SATA|536870912000|", "E"); // disk number empty: no temp lookup
        src.Set("disk.volume.used", 61, "E");
        var vm = Load(src);

        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "E: Crucial MX500 500GB|61" + Nbsp + "%"),
                ("sysinfo.disk.free", "195" + Nbsp + "GiB zbývá|"),
            },
            Rows(Group(vm, "sysinfo.group.storage")));
    }

    [Fact]
    public void StorageGroup_TempOnly_ShowsTempWithoutUsedOrFree()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Drives.Add("E");
        src.Set("disk.info", "Crucial MX500 500GB|SATA|536870912000|3", "E"); // temp from disk 3
        src.Set("disk.temp", 39, "3");
        var vm = Load(src);

        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "E: Crucial MX500 500GB|"),
                ("sysinfo.disk.free", "|39 °C"),
            },
            Rows(Group(vm, "sysinfo.group.storage")));
    }

    [Fact]
    public void NetworkGroup_AdapterLineWithGbpsSpeedPerAdapter()
    {
        using var _ = new CultureScope();
        var vm = Load(FullSet());

        var net = Group(vm, "sysinfo.group.network");
        Assert.Equal(1, net.Column);
        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "Ethernet · Intel(R) Ethernet Controller I225-V · 2,5" + Nbsp + "Gb/s"),
                (null, "Wi-Fi · Intel(R) Wi-Fi 6E AX211 160MHz · 1,2" + Nbsp + "Gb/s"),
            },
            Rows(net));
    }

    [Fact]
    public void NetworkGroup_SpeedBelowOneGbps_ShowsMbps()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("net.adapters", "Ethernet|Realtek PCIe GbE|100000000");
        var vm = Load(src);

        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "Ethernet · Realtek PCIe GbE · 100" + Nbsp + "Mb/s"),
            },
            Rows(Group(vm, "sysinfo.group.network")));
    }

    [Fact]
    public void NullValue_HidesItsRow()
    {
        using var _ = new CultureScope();
        var src = FullSet();
        src.Set("cpu.load", null);
        src.Set("cpu.temp", null);
        var vm = Load(src);

        Assert.Equal(
            new (string? LabelKey, string Value)[]
            {
                (null, "AMD Ryzen 9 9950X 16-Core Processor"),
                ("sysinfo.label.clock", "4136" + Nbsp + "MHz"),
            },
            Rows(Group(vm, "sysinfo.group.cpu")));
    }

    [Fact]
    public void GroupWithNoRows_IsHidden_AndEmptySourceGivesNoGroups()
    {
        using var _ = new CultureScope();
        var partial = new FakeInfoSource();
        partial.Set("cpu.model.full", "AMD Ryzen 9 9950X 16-Core Processor");
        var vm = Load(partial);

        Assert.Equal(new[] { "sysinfo.group.cpu", "sysinfo.group.fans" }, vm.Groups.Select(g => g.TitleKey).ToArray());

        var empty = Load(new FakeInfoSource());
        Assert.Equal(new[] { "sysinfo.group.fans" }, empty.Groups.Select(g => g.TitleKey).ToArray()); // FANS is always shown
    }

    [Fact]
    public void Groups_AreEmpty_BeforeFirstTick()
    {
        using var _ = new CultureScope();
        var tick = new FakeTick();
        var vm = new SysInfoViewModel(FullSet(), tick, Text);

        Assert.Empty(vm.Groups);
    }

    [Fact]
    public void Groups_FullSet_OrderedCpuGpuFansRamStorageNetwork_WithLeftCpuGpuFansRightRamStorageNet()
    {
        using var _ = new CultureScope();
        var vm = Load(FullSet());

        // S25b USER PICK 2026-11-19 FINAL ORDER: left CPU, GPU, FANS (column 0); right RAM, STORAGE, NETWORK (column 1).
        Assert.Equal(
            new[] { "sysinfo.group.cpu", "sysinfo.group.gpu", "sysinfo.group.fans", "sysinfo.group.ram", "sysinfo.group.storage", "sysinfo.group.network" },
            vm.Groups.Select(g => g.TitleKey).ToArray());
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 1 }, vm.Groups.Select(g => g.Column).ToArray());
    }

    [Fact]
    public void DemandedKeys_ContainsEveryKeyTheGroupsRead()
    {
        var demanded = SysInfoViewModel.DemandedKeys;

        foreach (var key in new[]
                 {
                     "cpu.model.full", "cpu.load", "cpu.clock", "cpu.temp",
                     "gpu.model.full", "gpu.load", "gpu.clock", "gpu.temp", "gpu.power", "gpu.mem.used", "gpu.mem.free",
                     "ram.total.gb", "ram.used.gb", "ram.modules",
                     "disk.info", "disk.volume.used", "disk.temp",
                     "net.adapters",
                 })
        {
            Assert.Contains(key, demanded);
        }
    }

    private static string Text(string key) => key switch
    {
        "info.ram.rated" => "(jmenovitě {mts})",
        "sysinfo.disk.free" => "{size} zbývá",
        _ => key,
    };

    // S25 RED: DIL row (LabelKey sysinfo.ram.part) fed by ram.parts, placed after the module rows.
    [Fact]
    public void RamGroup_PartRow_AfterModuleRows_WhenProvided()
    {
        using var _ = new CultureScope();
        var src = FullSet();
        src.Set("ram.parts", "F5-6000J3636F16G");
        var vm = Load(src);

        var ram = Group(vm, "sysinfo.group.ram");
        Assert.Equal(4, ram.Rows.Count);
        Assert.Null(Rows(ram)[0].LabelKey); // module line comes first (S25b: name line first)
        Assert.Equal(("sysinfo.ram.part", "F5-6000J3636F16G"), Rows(ram)[3]);
    }

    [Fact]
    public void RamGroup_TwoParts_TwoPartRows()
    {
        using var _ = new CultureScope();
        var src = FullSet();
        src.Set("ram.parts", "F5-6000J3636F16G\nCMK32GX5M2");
        var vm = Load(src);

        var ram = Group(vm, "sysinfo.group.ram");
        Assert.Equal(5, ram.Rows.Count);
        Assert.Equal(("sysinfo.ram.part", "F5-6000J3636F16G"), Rows(ram)[3]);
        Assert.Equal(("sysinfo.ram.part", "CMK32GX5M2"), Rows(ram)[4]);
    }

    [Fact]
    public void DemandedKeys_ContainsRamParts()
    {
        Assert.Contains("ram.parts", SysInfoViewModel.DemandedKeys);
    }

    // S25b (2026-11-19 CEO data decisions): CPU/RAM/STORAGE left column (0), GPU/NETWORK right column (1).
    [Fact]
    public void GroupColumns_CpuGpuFansLeft_RamStorageNetworkRight()
    {
        using var _ = new CultureScope();
        var vm = Load(FullSet());

        Assert.Equal(0, Group(vm, "sysinfo.group.cpu").Column);
        Assert.Equal(0, Group(vm, "sysinfo.group.gpu").Column);
        Assert.Equal(0, Group(vm, "sysinfo.group.fans").Column);
        Assert.Equal(1, Group(vm, "sysinfo.group.ram").Column);
        Assert.Equal(1, Group(vm, "sysinfo.group.storage").Column);
        Assert.Equal(1, Group(vm, "sysinfo.group.network").Column);
    }

    // S25b: down/up are read per adapter (sub = adapter name); each adapter gets line, download, upload.
    [Fact]
    public void NetworkGroup_PerAdapter_LineThenDownloadAndUploadRows()
    {
        using var _ = new CultureScope();
        var src = FullSet();
        src.Set("net.down", 12.5, "Ethernet");
        src.Set("net.up", 3.25, "Ethernet");
        src.Set("net.down", 1, "Wi-Fi");
        src.Set("net.up", 2, "Wi-Fi");
        var net = Group(Load(src), "sysinfo.group.network");

        Assert.Equal(
            new[] { null, "sysinfo.net.down", "sysinfo.net.up", null, "sysinfo.net.down", "sysinfo.net.up" },
            net.Rows.Select(r => r.LabelKey).ToArray());
        Assert.Matches(@"\d", net.Rows[1].Value);
        Assert.Matches(@"\d", net.Rows[5].Value);
    }

    // S25b: value split into Number + Unit (fixed right column); Fraction drives the inline bar, null = no bar.
    [Fact]
    public void Rows_SplitNumberAndUnit_FractionOnlyForBarRows()
    {
        using var _ = new CultureScope();
        var cpu = Group(Load(FullSet()), "sysinfo.group.cpu"); // load 3, clock 4136, temp 47

        var load = cpu.Rows.Single(r => r.LabelKey == "sysinfo.label.load");
        Assert.Equal("3", load.Number);
        Assert.Equal("%", load.Unit);
        Assert.NotNull(load.Fraction);
        Assert.Equal(0.03, load.Fraction!.Value, 6);

        var temp = cpu.Rows.Single(r => r.LabelKey == "sysinfo.label.temp");
        Assert.Equal("47", temp.Number);
        Assert.Equal("°C", temp.Unit);
        Assert.NotNull(temp.Fraction);
        Assert.Equal(0.47, temp.Fraction!.Value, 6);

        var clock = cpu.Rows.Single(r => r.LabelKey == "sysinfo.label.clock");
        Assert.Equal("4136", clock.Number);
        Assert.Equal("MHz", clock.Unit);
        Assert.Equal(1.0, clock.Fraction!.Value, 6); // first sample = session peak
    }

    [Fact]
    public void RamUsedRow_NumberUnitAndUsedOverTotalFraction()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("ram.total.gb", 32);
        src.Set("ram.used.gb", 8);
        var used = Group(Load(src), "sysinfo.group.ram").Rows.Single(r => r.LabelKey is "sysinfo.ram.used" or "sysinfo.ram.usedFree");

        Assert.Equal("8,0", used.Number);
        Assert.Equal("GiB", used.Unit);
        Assert.NotNull(used.Fraction);
        Assert.Equal(0.25, used.Fraction!.Value, 6);
    }

    [Fact]
    public void DiskUsedRow_NumberUnitAndPercentFraction()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Drives.Add("E");
        src.Set("disk.info", "Crucial MX500 500GB|SATA|536870912000|", "E");
        src.Set("disk.volume.used", 61, "E");
        var used = Group(Load(src), "sysinfo.group.storage").Rows[0]; // the name row carries the used %

        Assert.Equal("61", used.Number);
        Assert.Equal("%", used.Unit);
        Assert.NotNull(used.Fraction);
        Assert.Equal(0.61, used.Fraction!.Value, 6);
    }

    [Fact]
    public void GpuFirstRow_AppendsTotalGb_FromUsedPlusFreeMb()
    {
        using var _ = new CultureScope();
        var gpu = Group(Load(FullSet()), "sysinfo.group.gpu");

        Assert.Null(gpu.Rows[0].LabelKey);
        Assert.Equal("NVIDIA GeForce RTX 4080 SUPER · 8" + Nbsp + "GiB", gpu.Rows[0].Value);
    }

    [Fact]
    public void GpuFirstRow_NameOnly_WhenFreeMemoryMissing()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
        src.Set("gpu.mem.used", 2048);
        var gpu = Group(Load(src), "sysinfo.group.gpu");

        Assert.Null(gpu.Rows[0].LabelKey);
        Assert.Equal("NVIDIA GeForce RTX 4080 SUPER", gpu.Rows[0].Value);
    }

    // S25b: GPU memory row shows USED memory (not total); Fraction = used / total.
    [Fact]
    public void GpuMemRow_ShowsUsedGb_FractionUsedOverTotal()
    {
        using var _ = new CultureScope();
        var mem = Group(Load(FullSet()), "sysinfo.group.gpu").Rows.Single(r => r.LabelKey == "sysinfo.label.mem.used");

        Assert.Equal("2", mem.Number);
        Assert.Equal("GiB", mem.Unit);
        Assert.NotNull(mem.Fraction);
        Assert.Equal(0.25, mem.Fraction!.Value, 6);
    }

    // S25b: temp rows carry "°C" (or "°F" when the source is Fahrenheit) as Unit, for cpu, gpu and every disk.
    [Fact]
    public void TempRows_UnitCelsius_ForCpuGpuAndDisks()
    {
        using var _ = new CultureScope();
        var vm = Load(FullSet());

        Assert.Equal("°C", Group(vm, "sysinfo.group.cpu").Rows.Single(r => r.LabelKey == "sysinfo.label.temp").Unit);
        Assert.Equal("°C", Group(vm, "sysinfo.group.gpu").Rows.Single(r => r.LabelKey == "sysinfo.label.temp").Unit);
        var diskTemps = Group(vm, "sysinfo.group.storage").Rows.Where(r => r.LabelKey == "sysinfo.disk.free").ToList();
        Assert.Equal(2, diskTemps.Count); // two fixed drives with temps, so the loop below is not vacuous
        foreach (var t in diskTemps)
        {
            Assert.Equal("°C", t.Unit);
        }
    }

    [Fact]
    public void TempRows_UnitFahrenheit_WhenSourceFahrenheit()
    {
        using var _ = new CultureScope();
        var src = FullSet();
        src.Fahrenheit = true;
        var vm = Load(src);

        Assert.Equal("°F", Group(vm, "sysinfo.group.cpu").Rows.Single(r => r.LabelKey == "sysinfo.label.temp").Unit);
        Assert.Equal("°F", Group(vm, "sysinfo.group.gpu").Rows.Single(r => r.LabelKey == "sysinfo.label.temp").Unit);
        var diskTemps = Group(vm, "sysinfo.group.storage").Rows.Where(r => r.LabelKey == "sysinfo.disk.free").ToList();
        Assert.Equal(2, diskTemps.Count);
        foreach (var t in diskTemps)
        {
            Assert.Equal("°F", t.Unit);
        }
    }

    private static SysInfoViewModel Load(FakeInfoSource src)
    {
        var tick = new FakeTick();
        var vm = new SysInfoViewModel(src, tick, Text);
        tick.Fire();
        return vm;
    }

    private static SysInfoGroup Group(SysInfoViewModel vm, string titleKey) =>
        vm.Groups.Single(g => g.TitleKey == titleKey);

    private static (string? LabelKey, string Value)[] Rows(SysInfoGroup g) =>
        g.Rows.Select(r => (r.LabelKey, r.Text is null ? r.Value : r.Text + "|" + r.Value)).ToArray();

    // Full hardware set: every key the page reads, two fixed drives, two NICs, four DIMM-group lines.
    private static FakeInfoSource FullSet()
    {
        var s = new FakeInfoSource();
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
