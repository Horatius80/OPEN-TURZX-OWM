// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// A-171 slice 1 (user decision 2026-12-12): all LibreHardwareMonitor sensors the existing LHM source
// already reads are available in the editor, marked extra. Core-only slice: ExtraSensorProvider lists the
// sensors that are NOT catalogue-backed, each with a stable key, name, unit and Extra = true, and serves
// values through the existing telemetry path (Read -> value | null). Fakes only: no device, registry,
// scheduled task or network.
//
// Seams under test (T945 manifest VERIFIED_SYMBOLS):
//   IFanSensors { FanSnapshot Current }                       (FanRoleProvider.cs:22)
//   FanSnapshot(FanStatus Status, IReadOnlyList<FanSensor> Fans, IReadOnlyList<VoltSensor>? Volts)
//   ExtraSensorProvider(IExtraSensorSource source, IEnumerable<string>? demandedKeys) : DerivedTelemetryProvider
//   IExtraSensorSource { IReadOnlyList<ExtraSensor> Sensors } + ExtraSensor(Id, Name, Key, Unit, Extra)
//   BuildKey(sensorId) -> "extra." + sanitised id, <= 64 chars, collision suffix _2/_3 in snapshot order.
public sealed class ExtraSensorProviderTests
{
    // ---- fakes (counting: every access is recorded so "no extra sampling" is measurable) ----

    private sealed class FakeExtraSensorSource : IExtraSensorSource
    {
        public List<ExtraSensor> List { get; } = new();
        public int Accesses { get; private set; }
        public int ThrowAfter { get; set; } = int.MaxValue;

        public IReadOnlyList<ExtraSensor> Sensors
        {
            get
            {
                Accesses++;
                if (Accesses > ThrowAfter) throw new InvalidOperationException("source failure");
                return List;
            }
        }
    }

    private sealed class FakeFanSensors : IFanSensors
    {
        public FanSnapshot Current { get; set; } = new(FanStatus.Missing, Array.Empty<FanSensor>());
        public int Accesses { get; private set; }

        public FanSnapshot Snapshot()
        {
            Accesses++;
            return Current;
        }

        FanSnapshot IFanSensors.Current => Snapshot();
    }

    // ---- helpers ----

    private static ExtraSensor Sensor(string id, string name, string unit) =>
        new(id, name, string.Empty, unit, true);

    private static FanSnapshot Snap(FanStatus status, params FanSensor[] fans) => new(status, fans);

    private static ExtraSensorProvider Make(IExtraSensorSource source, params string[] demanded) =>
        new(source, demanded);

    private static IReadOnlyList<ExtraSensor> Rows(IExtraSensorSource source, IFanSensors? fans = null)
    {
        var p = new ExtraSensorProvider(source, new[] { "extra.x" });
        p.BeginTick();
        return p.Sensors;
    }

    private static object? ReadValue(ExtraSensorProvider p, string key) => p.Read(key, string.Empty);

    private static double? Dbl(object? v) =>
        v == null ? null : System.Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture);

    // ---- 1. extra sensors listed with stable keys, name, unit, Extra flag ----

    [Fact]
    public void T945_ExtraSensors_ListedWithStableKey_Name_Unit_ExtraFlag()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/lpc/nct/0/temperature/2", "CPU Package", "\u00b0C"));
        src.List.Add(Sensor("/npcd3h10b/0/temperature/0", "SSD Temp", "\u00b0C"));

        var rows = Rows(src);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(r.Extra));
        Assert.Equal("CPU Package", rows[0].Name);
        Assert.Equal("\u00b0C", rows[0].Unit);
        Assert.Equal("extra.lpc_nct_0_temperature_2", rows[0].Key);
        Assert.Equal("SSD Temp", rows[1].Name);
        Assert.NotEqual(rows[0].Key, rows[1].Key);
    }

    [Fact]
    public void T945_ExtraSensorProvider_Identity_And_NoAdmin_NoRing0()
    {
        var src = new FakeExtraSensorSource();
        var p = Make(src);
        Assert.Equal("extra-sensor", p.Id);
        Assert.False(p.NeedsAdmin);
        Assert.False(p.IsRing0);
        var probe = p.Probe();
        Assert.True(probe.Available);
        Assert.Equal(0, src.Accesses); // Probe must not touch the source (ITelemetryProvider contract).
    }

    // ---- 2. catalogue sensors are not listed twice ----

    [Fact]
    public void T945_CatalogueBackedSensors_Excluded_ByTypeAndId()
    {
        var src = new FakeExtraSensorSource();
        // fans/volts in the snapshot are catalogue candidates (cpu.fan, fan.pump, cpu.voltage, ...)
        var fans = new FakeFanSensors
        {
            Current = Snap(FanStatus.Ok,
                new FanSensor("/lpc/x/fan/0", "CPU Fan", 1200),
                new FanSensor("/lpc/x/fan/1", "Pump", 2400)),
        };
        fans.Current = fans.Current with { Volts = new List<VoltSensor> { new("/lpc/x/volt/0", "Vcore", 1.05) } };
        // the extra source nevertheless reports every sensor the LHM reader enumerates
        src.List.Add(Sensor("/lpc/x/fan/0", "CPU Fan", "R"));
        src.List.Add(Sensor("/lpc/x/fan/1", "Pump", "R"));
        src.List.Add(Sensor("/lpc/x/volt/0", "Vcore", "V"));
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));

        var p = new ExtraSensorProvider(src, new[] { "extra.x" }, fans);
        p.BeginTick();

        Assert.Equal(new[] { "extra.lpc_x_volt_0", "extra.nvme_0_temperature_0" }, p.Sensors.Select(s => s.Key));
    }

    [Fact]
    public void T945_CatalogueMeanings_Excluded_CpuTemp_CpuPower_AmdCpuIntelCpu()
    {
        var src = new FakeExtraSensorSource();
        // /amdcpu|/intelcpu temperature+power rows are served by the catalogue (cpu.temp / cpu.power).
        src.List.Add(Sensor("/amdcpu/0/temperature/2", "CPU Package", "\u00b0C"));
        src.List.Add(Sensor("/intelcpu/0/power/0", "Package Power", "W"));
        src.List.Add(Sensor("/gpu-nvidia/0/fan/0", "GPU Fan", "R"));
        src.List.Add(Sensor("/amdcpu/0/fan/0", "CPU Fan", "R"));
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));

        var rows = Rows(src);

        Assert.Equal(new[] { "extra.nvme_0_temperature_0" }, rows.Select(s => s.Key));
    }

    // ---- 3. BuildKey: stable, ASCII-safe, collision-suffixed, bounded ----

    [Fact]
    public void T945_BuildKey_Stable_Sanitised_Prefixed_NoLeadingSeparator()
    {
        Assert.Equal("extra.amdcpu_0_temperature_2", ExtraSensorProvider.BuildKey("/amdcpu/0/temperature/2"));
        // non [a-z0-9._] -> _, uppercase folded, leading separator stripped (no leading '_')
        Assert.Equal("extra.lpc_x_fan_0", ExtraSensorProvider.BuildKey("/LPC:X!fan@0"));
        Assert.DoesNotContain("__", ExtraSensorProvider.BuildKey("/a//b"));
        Assert.False(ExtraSensorProvider.BuildKey("/x").StartsWith("extra._", StringComparison.Ordinal));
    }

    [Fact]
    public void T945_BuildKey_CollisionSuffix_InSnapshotOrder()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/amdcpu/0/temp", "A", "\u00b0C"));
        src.List.Add(Sensor("/amdcpu/0:temp", "B", "\u00b0C"));
        src.List.Add(Sensor("/amdcpu/0,temp", "C", "\u00b0C"));

        var rows = Rows(src);

        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows.Select(r => r.Key).Distinct().Count());
        Assert.Equal("extra.amdcpu_0_temp", rows[0].Key);
        Assert.Equal("extra.amdcpu_0_temp_2", rows[1].Key);
        Assert.Equal("extra.amdcpu_0_temp_3", rows[2].Key);
    }

    [Fact]
    public void T945_BuildKey_Bounded_64Chars_Deterministic()
    {
        var longId = "/very/long/sensor/path/" + new string('x', 120);
        var key = ExtraSensorProvider.BuildKey(longId);
        Assert.True(key.Length <= 64, $"key length {key.Length} > 64");
        Assert.Equal(key, ExtraSensorProvider.BuildKey(longId));
    }

    [Fact]
    public void T945_BuildKey_UnicodeName_Preserved_Display_KeyAsciiSafe()
    {
        var name = "\u010dIDL\u00e9 teplota \u010dlsi\u010d";
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/lpc/x/teplota", name, "\u00b0C"));
        var rows = Rows(src);
        Assert.Equal(name, rows[0].Name); // display name preserved unchanged
        Assert.All(rows[0].Key, c => Assert.InRange(c, '\x20', '\x7e')); // key ASCII-safe
    }

    // ---- 4. value serving through the existing path ----

    [Fact]
    public void T945_Read_ServesDemandedKey_Value_FromSnapshot()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var p = Make(src, "extra.nvme_0_temperature_0");
        p.BeginTick();
        p.SetValues(new Dictionary<string, double?> { ["extra.nvme_0_temperature_0"] = 42.5 });
        Assert.Equal(42.5, Dbl(ReadValue(p, "extra.nvme_0_temperature_0")));
    }

    [Fact]
    public void T945_Read_UndemandedKey_Null_NoSourceAccess()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var p = Make(src, "extra.other");
        p.BeginTick();
        p.SetValues(new Dictionary<string, double?> { ["extra.nvme_0_temperature_0"] = 42.5 });
        Assert.Null(ReadValue(p, "extra.nvme_0_temperature_0"));
        Assert.Equal(0, src.Accesses); // undemanded key must not touch the source
    }

    [Fact]
    public void T945_EmptyDemandedSet_ZeroSourceReads_CpuLoadCriterion()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var p = Make(src); // no demanded keys
        p.BeginTick();
        p.SetValues(new Dictionary<string, double?> { ["extra.nvme_0_temperature_0"] = 42.5 });
        Assert.Null(ReadValue(p, "extra.nvme_0_temperature_0"));
        Assert.Equal(0, src.Accesses);
    }

    [Fact]
    public void T945_DisappearedSensor_Null_NotLastValue()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var p = Make(src, "extra.nvme_0_temperature_0");
        p.BeginTick();
        p.SetValues(new Dictionary<string, double?> { ["extra.nvme_0_temperature_0"] = 42.5 });
        Assert.Equal(42.5, Dbl(ReadValue(p, "extra.nvme_0_temperature_0")));

        // sensor gone in the next tick
        src.List.Clear();
        p.BeginTick();
        p.SetValues(new Dictionary<string, double?>());
        Assert.Null(ReadValue(p, "extra.nvme_0_temperature_0"));
    }

    [Fact]
    public void T945_EmptySource_ZeroRows_ReadNull_NoException()
    {
        var src = new FakeExtraSensorSource();
        var p = Make(src, "extra.x", "extra.y");
        p.BeginTick();
        Assert.Empty(p.Sensors);
        p.SetValues(new Dictionary<string, double?>());
        Assert.Null(ReadValue(p, "extra.x"));
        Assert.Null(ReadValue(p, "extra.y"));
    }

    [Fact]
    public void T945_FanSnapshotNotOk_ZeroExtraRows()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var fans = new FakeFanSensors { Current = Snap(FanStatus.Error) };
        var p = new ExtraSensorProvider(src, new[] { "extra.x" }, fans);
        p.BeginTick();
        Assert.Empty(p.Sensors);
    }

    [Fact]
    public void T945_DuplicateId_OneRow_DuplicateNames_DistinctKeys()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "Same Name", "\u00b0C"));
        src.List.Add(Sensor("/nvme/0/temperature/0", "Same Name", "\u00b0C")); // same id twice
        src.List.Add(Sensor("/nvme/1/temperature/0", "Same Name", "\u00b0C")); // same name, other id
        var rows = Rows(src);
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, rows.Select(r => r.Key).Distinct().Count());
    }

    [Fact]
    public void T945_NaNValue_TreatedAsNoValue()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var p = Make(src, "extra.nvme_0_temperature_0");
        p.BeginTick();
        p.SetValues(new Dictionary<string, double?> { ["extra.nvme_0_temperature_0"] = double.NaN });
        Assert.Null(ReadValue(p, "extra.nvme_0_temperature_0"));
    }

    [Fact]
    public void T945_ThrowingSource_ReadReturnsNull_ExceptionDoesNotEscape()
    {
        var src = new FakeExtraSensorSource { ThrowAfter = 0 };
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var p = Make(src, "extra.nvme_0_temperature_0");
        Assert.Null(ReadValue(p, "extra.nvme_0_temperature_0")); // BeginTick not even called; source throws
        p.BeginTick();
        Assert.Empty(p.Sensors); // BeginTick must swallow the source exception too
        Assert.Null(ReadValue(p, "extra.nvme_0_temperature_0"));
    }

    [Fact]
    public void T945_Keys_PropertyExposesExtraKeys_ForEngineBinding()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var p = Make(src);
        p.BeginTick();
        var keys = p.Keys.Select(k => k.Key).ToList();
        Assert.Contains("extra.nvme_0_temperature_0", keys);
    }

    // ---- T977: production seams (demand before the first poll, values by sensor id) ----

    private sealed class StepClock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    private sealed class NowScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub) => new Done(provider.Read(key, sub));

        private sealed class Done : IReadTicket
        {
            public Done(object? value) => Value = value;
            public bool IsCompleted => true;
            public object? Value { get; }
            public Exception? Fault => null;
        }
    }

    [Fact]
    public void ExtraSensor_DemandedBeforeFirstPoll_EngineDeliversValueById()
    {
        const string id = "/amdcpu/0/temp/1";
        string key = ExtraSensorProvider.BuildKey(id);
        var src = new FakeExtraSensorSource();
        var values = new Dictionary<string, double?>();
        var provider = new ExtraSensorProvider(src) { ValuesById = () => values };
        var clock = new StepClock();
        using var engine = new TelemetryEngine(clock, new NowScheduler(), new ITelemetryProvider[] { provider });
        provider.SetDemandedKeys(new[] { key });
        engine.SetDemand(new[] { new TelemetryBinding(key) });
        engine.Tick();

        src.List.Add(Sensor(id, "Package", "W"));
        values[id] = 54.5;
        clock.MonotonicMs = 1000;
        engine.Tick();

        TelemetryReading reading = engine.Get(key);
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal(54.5, Dbl(reading.Value));
    }

    [Fact]
    public void ExtraSensor_Keys_UnionOfLiveAndDemandedExtra_NoDuplicates_DemandReplaced()
    {
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor("/nvme/0/temperature/0", "SSD Temp", "\u00b0C"));
        var p = Make(src, "extra.old");
        p.SetDemandedKeys(new[] { "extra.nvme_0_temperature_0", "extra.later", "cpu.load" });
        Assert.Equal(new[] { "extra.nvme_0_temperature_0", "extra.later" }, p.Keys.Select(k => k.Key));
    }

    [Fact]
    public void ExtraSensor_ValuesById_NullNaNOrGone_ReadsNull()
    {
        const string id = "/nvme/0/temperature/0";
        const string key = "extra.nvme_0_temperature_0";
        var src = new FakeExtraSensorSource();
        src.List.Add(Sensor(id, "SSD Temp", "\u00b0C"));
        var values = new Dictionary<string, double?> { [id] = null };
        var p = new ExtraSensorProvider(src, new[] { key }) { ValuesById = () => values };
        Assert.Null(ReadValue(p, key));
        values[id] = double.NaN;
        Assert.Null(ReadValue(p, key));
        values[id] = 41;
        Assert.Equal(41.0, Dbl(ReadValue(p, key)));
        src.List.Clear();
        p.BeginTick();
        Assert.Null(ReadValue(p, key));
    }
}
