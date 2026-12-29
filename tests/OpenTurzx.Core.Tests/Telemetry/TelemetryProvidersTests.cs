// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 5 T13-T18, T32, T33 (RED). Fake OS data, fake clocks, immediate scheduler. No hardware, headless.
public sealed class TelemetryProvidersTests
{
    private const int TickMs = 250;

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class ImmediateScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub)
        {
            try { return new Done(provider.Read(key, sub), null); }
            catch (Exception e) { return new Done(null, e); }
        }

        private sealed class Done : IReadTicket
        {
            public Done(object? value, Exception? fault) { Value = value; Fault = fault; }
            public bool IsCompleted => true;
            public object? Value { get; }
            public Exception? Fault { get; }
        }
    }

    private sealed class FakeRam : IRamInfo
    {
        public long TotalMb { get; set; }
        public long AvailableMb { get; set; }
        public long InstalledMb { get; set; }
    }

    private sealed class FakeDrive : IDriveInfo
    {
        public FakeDrive(string letter, bool ready, double total, double free)
        {
            Letter = letter;
            IsReady = ready;
            TotalBytes = total;
            FreeBytes = free;
        }

        public string Letter { get; }
        public bool IsReady { get; }
        public double TotalBytes { get; }
        public double FreeBytes { get; }
    }

    private sealed class FakeDriveSource : IDriveSource
    {
        public List<IDriveInfo> Items { get; } = new();
        public int Calls { get; private set; }
        public IReadOnlyList<IDriveInfo> GetDrives()
        {
            Calls++;
            return Items;
        }
    }

    private sealed class FakeGpu : IGpuAdapter
    {
        public FakeGpu(string id, long totalMb, long usedMb)
        {
            HardwareId = id;
            DedicatedTotalMb = totalMb;
            DedicatedUsedMb = usedMb;
        }

        public string HardwareId { get; }
        public long DedicatedTotalMb { get; }
        public long DedicatedUsedMb { get; }
    }

    private sealed class FakeGpus : IGpuAdapters
    {
        public List<IGpuAdapter> Items { get; } = new();
        public IReadOnlyList<IGpuAdapter> Adapters => Items;
    }

    // Cumulative counters grow linearly with the fake clock: rate per ms in bytes.
    private sealed class FakeNetIf : INetInterface
    {
        private readonly FakeClock _clock;
        private readonly double _rxPerMs;
        private readonly double _txPerMs;

        public FakeNetIf(FakeClock clock, string name, bool up, bool loopback, bool tunnel, double rxPerMs, double txPerMs)
        {
            _clock = clock;
            Name = name;
            IsUp = up;
            IsLoopback = loopback;
            IsTunnel = tunnel;
            _rxPerMs = rxPerMs;
            _txPerMs = txPerMs;
        }

        public string Name { get; }
        public bool IsUp { get; }
        public bool IsLoopback { get; }
        public bool IsTunnel { get; }
        public long BytesReceived => (long)(_rxPerMs * _clock.MonotonicMs);
        public long BytesSent => (long)(_txPerMs * _clock.MonotonicMs);
    }

    private sealed class FakeNetInterfaces : INetInterfaces
    {
        public List<INetInterface> Items { get; } = new();
        public IReadOnlyList<INetInterface> Interfaces => Items;
    }

    private sealed class FakeCores : ICpuCores
    {
        public FakeCores(params double[] load) => LoadPercent = load;
        public IReadOnlyList<double> LoadPercent { get; }
    }

    private sealed class FakeDisk : IPhysicalDisk
    {
        public FakeDisk(string id, double? tempC, double? activity)
        {
            HardwareId = id;
            TemperatureC = tempC;
            ActivityPercent = activity;
        }

        public string HardwareId { get; }
        public double? TemperatureC { get; }
        public double? ActivityPercent { get; }
    }

    // Returns scripted values in order; the last value repeats. Counts Now reads.
    private sealed class ScriptedClock : ILocalClock
    {
        private readonly DateTime[] _values;

        public ScriptedClock(params DateTime[] values) => _values = values;

        public int NowCalls { get; private set; }

        public DateTime Now
        {
            get
            {
                int i = Math.Min(NowCalls, _values.Length - 1);
                NowCalls++;
                return _values[i];
            }
        }
    }

    private static TelemetryEngine Engine(ITimeSource time, params ITelemetryProvider[] providers)
        => new(time, new ImmediateScheduler(), providers);

    private static void Demand(TelemetryEngine engine, params (string Key, string Sub)[] bindings)
        => engine.SetDemand(bindings.Select(b => new TelemetryBinding(b.Key, b.Sub)).ToList());

    // Ticks at clock values 0, 250, ... before each advance; after Run(ms) the clock reads ms.
    private static void Run(TelemetryEngine engine, FakeClock clock, long ms)
    {
        for (long t = 0; t < ms; t += TickMs)
        {
            engine.Tick();
            clock.Advance(TickMs);
        }
    }

    private static object? Val(TelemetryEngine engine, string key, string sub = "") => engine.Get(key, sub).Value;

    private static double? Num(object? value) => (double?)value;

    private static string? Str(TelemetryEngine engine, string key, string sub = "") => engine.Get(key, sub).Value as string;

    private static FakeDriveSource Drives(params FakeDrive[] drives)
    {
        var source = new FakeDriveSource();
        source.Items.AddRange(drives);
        return source;
    }

    private static TelemetryEngine ClockEngine(ILocalClock local, params (string Key, string Sub)[] bindings)
    {
        var time = new FakeClock();
        var engine = Engine(time, new ClockProvider(local));
        Demand(engine, bindings);
        engine.Tick();
        return engine;
    }

    // T13 RAM derivations: total 16384 MB, available 4096 MB.
    [Fact]
    public void T13_Ram_Derivations_Through_Engine()
    {
        var time = new FakeClock();
        var engine = Engine(time, new RamProvider(new FakeRam { TotalMb = 16384, AvailableMb = 4096 }));
        Demand(engine, ("ram.used", ""), ("ram.used.gb", ""), ("ram.load", ""), ("ram.free", ""), ("ram.free.gb", ""));
        engine.Tick();

        Assert.Equal(12288.0, Num(Val(engine, "ram.used")));
        Assert.Equal(12.0, Num(Val(engine, "ram.used.gb")));
        Assert.Equal(75.0, Num(Val(engine, "ram.load")));
        Assert.Equal(4096.0, Num(Val(engine, "ram.free")));
        Assert.Equal(4.0, Num(Val(engine, "ram.free.gb")));
    }

    [Fact]
    public void T13_Ram_GetMax_Is_Total_For_Ram_Keys_Only()
    {
        var provider = new RamProvider(new FakeRam { TotalMb = 16384, AvailableMb = 4096 });

        Assert.Equal(16384.0, provider.GetMax("ram.used", ""));
        Assert.Equal(16.0, provider.GetMax("ram.used.gb", ""));
        Assert.Equal(16384.0, provider.GetMax("ram.free", ""));
        Assert.Null(provider.GetMax("cpu.load", ""));
    }

    // RED: ram.total / ram.total.gb must serve INSTALLED memory (SMBIOS), not usable TotalPhys.
    [Fact]
    public void RamTotal_Serves_Installed_Memory_When_Known()
    {
        var provider = new RamProvider(new FakeRam { TotalMb = 64980, AvailableMb = 30000, InstalledMb = 65536 });

        Assert.Equal(65536.0, Assert.IsType<double>(provider.Read("ram.total", "")));
        Assert.Equal(64.0, Assert.IsType<double>(provider.Read("ram.total.gb", "")));
    }

    // RED: installed size unknown (0) -> ram.total falls back to usable TotalMb.
    [Fact]
    public void RamTotal_Falls_Back_To_Usable_Total_When_Installed_Unknown()
    {
        var provider = new RamProvider(new FakeRam { TotalMb = 64980, AvailableMb = 30000, InstalledMb = 0 });

        Assert.Equal(64980.0, Assert.IsType<double>(provider.Read("ram.total", "")));
        Assert.Equal(64980 / 1024.0, Assert.IsType<double>(provider.Read("ram.total.gb", "")));
    }

    // Guard: load/used/free keep deriving from usable TotalMb even when InstalledMb differs.
    [Fact]
    public void RamLoadUsedFree_Keep_Using_Usable_Total_When_Installed_Differs()
    {
        var provider = new RamProvider(new FakeRam { TotalMb = 64980, AvailableMb = 30000, InstalledMb = 65536 });

        Assert.Equal(34980.0, Assert.IsType<double>(provider.Read("ram.used", "")));
        Assert.Equal(30000.0, Assert.IsType<double>(provider.Read("ram.free", "")));
        Assert.Equal(34980.0 / 64980.0 * 100.0, Assert.IsType<double>(provider.Read("ram.load", "")), 6);
    }

    // T14 drive: free 25 of 100 -> 75; free 24.9 of 100 -> 75 (truncation).
    [Fact]
    public void T14_Drive_Used_Percent_Truncates()
    {
        var time = new FakeClock();
        var drives = Drives(new FakeDrive("C", true, 100, 25), new FakeDrive("D", true, 100, 24.9));
        var engine = Engine(time, new DriveProvider(time, drives));
        Demand(engine, ("disk.volume.used", "C"), ("disk.volume.used", "D"));
        engine.Tick();

        Assert.Equal(75.0, Num(Val(engine, "disk.volume.used", "C")));
        Assert.Equal(75.0, Num(Val(engine, "disk.volume.used", "D")));
    }

    // T14 letter forms: `c`, `C`, `C:` equal.
    [Fact]
    public void T14_Drive_Letter_Forms_Are_Equal()
    {
        var time = new FakeClock();
        var drives = Drives(new FakeDrive("C", true, 100, 25));
        var engine = Engine(time, new DriveProvider(time, drives));
        Demand(engine, ("disk.volume.used", "c"), ("disk.volume.used", "C"), ("disk.volume.used", "C:"));
        engine.Tick();

        Assert.Equal(75.0, Num(Val(engine, "disk.volume.used", "c")));
        Assert.Equal(75.0, Num(Val(engine, "disk.volume.used", "C")));
        Assert.Equal(75.0, Num(Val(engine, "disk.volume.used", "C:")));
    }

    // T14 not-ready -> null; unknown letter -> null.
    [Fact]
    public void T14_Drive_NotReady_And_Unknown_Letter_Are_Null()
    {
        var time = new FakeClock();
        var drives = Drives(new FakeDrive("E", false, 100, 50), new FakeDrive("C", true, 100, 25));
        var engine = Engine(time, new DriveProvider(time, drives));
        Demand(engine, ("disk.volume.used", "E"), ("disk.volume.used", "Z"), ("disk.volume.used", "C"));
        engine.Tick();

        Assert.Null(Val(engine, "disk.volume.used", "E"));
        Assert.Null(Val(engine, "disk.volume.used", "Z"));
        Assert.Equal(75.0, Num(Val(engine, "disk.volume.used", "C")));
    }

    // T949 cache: cached letter refreshed at 30 min, not before; missing letter re-read after 5 s.
    [Fact]
    public void T14_Drive_Second_Read_Within_5s_Does_Not_Call_Source()
    {
        var time = new FakeClock();
        var drives = Drives(new FakeDrive("C", true, 100, 25));
        var provider = new DriveProvider(time, drives);

        Assert.Equal(75.0, Num(provider.Read("disk.volume.used", "C")));
        time.Advance(1000);
        Assert.Equal(75.0, Num(provider.Read("disk.volume.used", "C")));
        Assert.Equal(1, drives.Calls);

        time.Advance(5000);
        Assert.Equal(75.0, Num(provider.Read("disk.volume.used", "C")));
        Assert.Equal(1, drives.Calls);

        time.Advance(1800000 - 6001);
        Assert.Equal(75.0, Num(provider.Read("disk.volume.used", "C")));
        Assert.Equal(1, drives.Calls);

        time.Advance(1);
        Assert.Equal(75.0, Num(provider.Read("disk.volume.used", "C")));
        Assert.Equal(2, drives.Calls);
    }

    // T949 missing or not-ready letter stays on the 5 s re-read, never 30 min.
    [Fact]
    public void T14_Drive_Missing_Letter_Rereads_After_5s()
    {
        var time = new FakeClock();
        var drives = Drives(new FakeDrive("E", false, 100, 50));
        var provider = new DriveProvider(time, drives);

        Assert.Null(provider.Read("disk.volume.used", "E"));
        Assert.Null(provider.Read("disk.volume.used", "Z"));
        Assert.Equal(1, drives.Calls);

        time.Advance(5000);
        Assert.Null(provider.Read("disk.volume.used", "Z"));
        Assert.Equal(2, drives.Calls);
    }

    // T948 no-disk option on: used space has no value and the drive source is not touched.
    [Theory]
    [InlineData("true", "C")]
    [InlineData("TRUE", "c")]
    [InlineData("true", "C:")]
    [InlineData("true", "Z")]
    [InlineData("true", "0")]
    [InlineData("true", "-1")]
    [InlineData("true", "x")]
    [InlineData("true", "")]
    public void DriveProvider_HideDisks_On_Has_No_Value_And_Skips_Source(string setting, string sub)
    {
        var drives = Drives(new FakeDrive("C", true, 100, 25));
        var provider = new DriveProvider(new FakeClock(), drives, _ => setting);

        Assert.Null(provider.Read("disk.volume.used", sub));
        Assert.Equal(0, drives.Calls);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("FALSE")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yes")]
    public void DriveProvider_HideDisks_Off_Keeps_Value(string? setting)
    {
        var provider = new DriveProvider(new FakeClock(), Drives(new FakeDrive("C", true, 100, 25)),
            key => key == "telemetry.hideDisks" ? setting : null);

        Assert.Equal(75.0, Num(provider.Read("disk.volume.used", "C")));
    }

    [Fact]
    public void DriveProvider_HideDisks_Toggles_Live_On_One_Instance()
    {
        string setting = "true";
        var time = new FakeClock();
        var drives = Drives(new FakeDrive("C", true, 100, 25));
        var engine = Engine(time, new DriveProvider(time, drives,
            key => key == "telemetry.hideDisks" ? setting : null));
        Demand(engine, ("disk.volume.used", "C"));

        engine.Tick();
        Assert.Null(Val(engine, "disk.volume.used", "C"));

        setting = "false";
        time.Advance(5000);
        engine.Tick();
        Assert.Equal(75.0, Num(Val(engine, "disk.volume.used", "C")));

        setting = "true";
        // The engine keeps the last good value for max(3 * 5000 ms, 3000 ms); step just past it.
        time.Advance(15001);
        engine.Tick();
        Assert.Null(Val(engine, "disk.volume.used", "C"));
    }

    // T15 GPU instances: sub empty = 0, `1` = second, `2` = null.
    [Fact]
    public void T15_Gpu_Instance_Subs_Index_Then_Null_Out_Of_Range()
    {
        var time = new FakeClock();
        var gpus = new FakeGpus();
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_A", 8192, 1024));
        gpus.Items.Add(new FakeGpu("PCI\\VEN_1002&DEV_B", 4096, 2048));
        var engine = Engine(time, new GpuProvider(gpus));
        Demand(engine, ("gpu.mem.used", ""), ("gpu.mem.used", "1"), ("gpu.mem.used", "2"));
        engine.Tick();

        Assert.Equal(1024.0, Num(Val(engine, "gpu.mem.used", "")));
        Assert.Equal(2048.0, Num(Val(engine, "gpu.mem.used", "1")));
        Assert.Null(Val(engine, "gpu.mem.used", "2"));
    }

    // T15 removal: adapter 0 removed -> survivor served; removed adapter's provider state freed.
    [Fact]
    public void T15_Gpu_Removing_Adapter0_Keeps_Survivor_And_Frees_History()
    {
        var time = new FakeClock();
        var gpus = new FakeGpus();
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_A", 8192, 1024));
        gpus.Items.Add(new FakeGpu("PCI\\VEN_1002&DEV_B", 4096, 2048));
        var provider = new GpuProvider(gpus);
        var engine = Engine(time, provider);
        Demand(engine, ("gpu.mem.used", ""), ("gpu.mem.used", "1"));
        engine.Tick();
        Assert.Equal(1024.0, Num(Val(engine, "gpu.mem.used", "")));

        gpus.Items.RemoveAt(0);
        time.Advance(4000);
        engine.Tick();

        Assert.Equal(2048.0, Num(Val(engine, "gpu.mem.used", "")));
        Assert.Null(Val(engine, "gpu.mem.used", "1"));
        Assert.Equal(new[] { "PCI\\VEN_1002&DEV_B" }, provider.TrackedHardwareIds);
    }

    // T16 disk selector: sub 1 and 3 map through the settings disk list (1-based); not found -> null.
    [Fact]
    public void T16_Physical_Disk_Selector_Maps_Through_Settings_List()
    {
        var time = new FakeClock();
        var disks = new List<IPhysicalDisk>
        {
            new FakeDisk("SN-A", 35.0, 12.5),
            new FakeDisk("SN-B", 50.0, 0.0),
            new FakeDisk("SN-C", 41.0, 80.0),
        };
        var engine = Engine(time, new PhysicalDiskProvider(disks));
        Demand(engine, ("disk.temp", "1"), ("disk.temp", "3"), ("disk.temp", "4"), ("disk.temp", "0"),
            ("disk.activity", "1"), ("disk.activity", "3"));
        engine.Tick();

        Assert.Equal(35.0, Num(Val(engine, "disk.temp", "1")));
        Assert.Equal(41.0, Num(Val(engine, "disk.temp", "3")));
        Assert.Null(Val(engine, "disk.temp", "4"));
        Assert.Null(Val(engine, "disk.temp", "0"));
        Assert.Equal(12.5, Num(Val(engine, "disk.activity", "1")));
        Assert.Equal(80.0, Num(Val(engine, "disk.activity", "3")));
    }

    // T17 net sub empty: sum over up, non-loopback, non-tunnel. Rates KB/s: rx 1024 B/ms -> 1000 KB/s.
    [Fact]
    public void T17_Net_Sum_Counts_Only_Up_NonLoopback_NonTunnel()
    {
        var clock = new FakeClock();
        var ifs = new FakeNetInterfaces();
        ifs.Items.Add(new FakeNetIf(clock, "Ethernet", true, false, false, 1024, 512));
        ifs.Items.Add(new FakeNetIf(clock, "Wi-Fi", true, false, false, 2048, 0));
        ifs.Items.Add(new FakeNetIf(clock, "Loopback Pseudo-Interface 1", true, true, false, 9216, 9216));
        ifs.Items.Add(new FakeNetIf(clock, "Teredo Tunneling Pseudo-Interface", true, false, true, 4096, 4096));
        ifs.Items.Add(new FakeNetIf(clock, "Ethernet 2", false, false, false, 8192, 8192));
        var engine = Engine(clock, new NetProvider(clock, ifs));
        Demand(engine, ("net.down", ""), ("net.up", ""));

        engine.Tick();
        Assert.Equal(TelemetryStatus.NullNotReady, engine.Get("net.down", "").Status);
        Run(engine, clock, 1250);

        Assert.Equal(3000.0, Num(Val(engine, "net.down", "")));
        Assert.Equal(500.0, Num(Val(engine, "net.up", "")));
    }

    // T17 named sub: exact name selects one interface, case-insensitive; unknown -> null.
    [Fact]
    public void T17_Net_Named_Interface_Selects_One_CaseInsensitive()
    {
        var clock = new FakeClock();
        var ifs = new FakeNetInterfaces();
        ifs.Items.Add(new FakeNetIf(clock, "Ethernet", true, false, false, 1024, 512));
        ifs.Items.Add(new FakeNetIf(clock, "Wi-Fi", true, false, false, 2048, 0));
        var engine = Engine(clock, new NetProvider(clock, ifs));
        Demand(engine, ("net.down", "Ethernet"), ("net.down", "ethernet"), ("net.down", "Wi-Fi"), ("net.down", "Missing"));

        Run(engine, clock, 1250);

        Assert.Equal(1000.0, Num(Val(engine, "net.down", "Ethernet")));
        Assert.Equal(1000.0, Num(Val(engine, "net.down", "ethernet")));
        Assert.Equal(2000.0, Num(Val(engine, "net.down", "Wi-Fi")));
        Assert.Null(Val(engine, "net.down", "Missing"));
    }

    // T18 core:N reads instance N; core:99 null.
    [Fact]
    public void T18_Cpu_Core_Sub_Reads_Instance_And_OutOfRange_Is_Null()
    {
        var time = new FakeClock();
        var engine = Engine(time, new CpuCoreProvider(new FakeCores(10.0, 20.0, 30.0, 40.0)));
        Demand(engine, ("cpu.load", "core:0"), ("cpu.load", "core:2"), ("cpu.load", "core:99"));
        engine.Tick();

        Assert.Equal(10.0, Num(Val(engine, "cpu.load", "core:0")));
        Assert.Equal(30.0, Num(Val(engine, "cpu.load", "core:2")));
        Assert.Null(Val(engine, "cpu.load", "core:99"));
    }

    // T220 cpu.load with empty sub is the mean of per-core load; no cores -> null.
    [Fact]
    public void T220_Cpu_Load_Total_Is_Mean_Of_Cores_And_Empty_Is_Null()
    {
        var time = new FakeClock();
        var engine = Engine(time, new CpuCoreProvider(new FakeCores(10.0, 20.0, 30.0, 40.0)));
        Demand(engine, ("cpu.load", ""), ("cpu.load", "core:0"));
        engine.Tick();

        Assert.Equal(25.0, Num(Val(engine, "cpu.load", "")));
        Assert.Equal(10.0, Num(Val(engine, "cpu.load", "core:0")));

        var none = Engine(time, new CpuCoreProvider(new FakeCores()));
        Demand(none, ("cpu.load", ""));
        none.Tick();
        Assert.Null(Val(none, "cpu.load", ""));
    }

    // T32 DATE subs at 2026-03-07 15:04:05 (Saturday).
    [Fact]
    public void T32_Clock_Date_Subs_At_Fixed_Time()
    {
        var engine = ClockEngine(new ScriptedClock(new DateTime(2026, 3, 7, 15, 4, 5)),
            ("clock.date", ""), ("clock.date", "Y-M-D"), ("clock.date", "Y"), ("clock.date", "M"),
            ("clock.date", "D"), ("clock.date", "D.M.Y"));

        Assert.Equal("2026-03-07", Str(engine, "clock.date", ""));
        Assert.Equal("2026-03-07", Str(engine, "clock.date", "Y-M-D"));
        Assert.Equal("2026", Str(engine, "clock.date", "Y"));
        Assert.Equal("03", Str(engine, "clock.date", "M"));
        Assert.Equal("07", Str(engine, "clock.date", "D"));
        Assert.Equal("07.03.2026", Str(engine, "clock.date", "D.M.Y"));
    }

    // T320 (R4d B-045): M_cn = zh-CN short month; other subs unchanged.
    [Fact]
    public void T320_Clock_Date_M_cn_Is_ZhCn_Short_Month()
    {
        var march = ClockEngine(new ScriptedClock(new DateTime(2026, 3, 7, 15, 4, 5)),
            ("clock.date", "M_cn"), ("clock.date", "M_en"), ("clock.date", "M"), ("clock.date", ""));
        var december = ClockEngine(new ScriptedClock(new DateTime(2026, 12, 9, 15, 4, 5)),
            ("clock.date", "M_cn"));

        Assert.Equal("3\u6708", Str(march, "clock.date", "M_cn"));
        Assert.Equal("12\u6708", Str(december, "clock.date", "M_cn"));
        Assert.Equal("Mar", Str(march, "clock.date", "M_en"));
        Assert.Equal("03", Str(march, "clock.date", "M"));
        Assert.Equal("2026-03-07", Str(march, "clock.date", ""));
    }

    // T32 TIME subs at 15:04:05.
    [Fact]
    public void T32_Clock_Time_Subs_At_Fixed_Time()
    {
        var engine = ClockEngine(new ScriptedClock(new DateTime(2026, 3, 7, 15, 4, 5)),
            ("clock.time", "h:m:s"), ("clock.time", "h:m"), ("clock.time", "h:m_ap"), ("clock.time", "h_12"),
            ("clock.time", "h_24"), ("clock.time", "m"), ("clock.time", "s"));

        Assert.Equal("15:04:05", Str(engine, "clock.time", "h:m:s"));
        Assert.Equal("15:04", Str(engine, "clock.time", "h:m"));
        Assert.Equal("03:04 PM", Str(engine, "clock.time", "h:m_ap"));
        Assert.Equal("03", Str(engine, "clock.time", "h_12"));
        Assert.Equal("15", Str(engine, "clock.time", "h_24"));
        Assert.Equal("04", Str(engine, "clock.time", "m"));
        Assert.Equal("05", Str(engine, "clock.time", "s"));
    }

    // T32 DAY and APM subs; midnight APM AM; unknown sub = default.
    [Fact]
    public void T32_Clock_Day_Ampm_Midnight_And_Unknown_Sub_Default()
    {
        var engine = ClockEngine(new ScriptedClock(new DateTime(2026, 3, 7, 15, 4, 5)),
            ("clock.day", "Day_en"), ("clock.day", "Num"), ("clock.ampm", ""), ("clock.date", "bogus"), ("clock.time", "bogus"));

        Assert.Equal("Sat", Str(engine, "clock.day", "Day_en"));
        Assert.Equal("6", Str(engine, "clock.day", "Num"));
        Assert.Equal("PM", Str(engine, "clock.ampm", ""));
        Assert.Equal("2026-03-07", Str(engine, "clock.date", "bogus"));
        Assert.Equal("15:04:05", Str(engine, "clock.time", "bogus"));

        var midnight = ClockEngine(new ScriptedClock(new DateTime(2026, 3, 7, 0, 30, 0)), ("clock.ampm", ""));
        Assert.Equal("AM", Str(midnight, "clock.ampm", ""));
    }

    // T33 one `now` per tick: DATE, TIME, DAY consistent across a midnight boundary within one tick.
    [Fact]
    public void T33_Clock_One_Now_Per_Tick_Across_Midnight()
    {
        var local = new ScriptedClock(new DateTime(2026, 3, 7, 23, 59, 59, 900), new DateTime(2026, 3, 8, 0, 0, 0, 100));
        var engine = ClockEngine(local, ("clock.date", ""), ("clock.time", "h:m:s"), ("clock.day", "Day_en"));

        Assert.Equal(1, local.NowCalls);
        Assert.Equal("2026-03-07", Str(engine, "clock.date", ""));
        Assert.Equal("23:59:59", Str(engine, "clock.time", "h:m:s"));
        Assert.Equal("Sat", Str(engine, "clock.day", "Day_en"));
    }
}
