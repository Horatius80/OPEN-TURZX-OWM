// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S26 B3 (S26-provider step 4, CEO decisions 2026-11-19): FanRoleProvider maps role settings
// telemetry.sensor.{cpuFan,pump,cpuOpt,caseFan1..N} (= sensor id | "none" | null) to fan.* keys.
// Contract under test: IFanSensors { FanSnapshot Current }, FanSnapshot(FanStatus Status, IReadOnlyList<FanSensor> Fans),
// FanSensor(string Id, string Name, int? Rpm), enum FanStatus { Ok, Missing, Error, Declined, Off, Unavailable }.
public sealed class FanRoleProviderTests
{
    private const string CpuFanId = "/lpc/x/fan/0";
    private const string PumpId = "/lpc/x/fan/1";
    private const string CpuOptId = "/lpc/x/fan/2";
    private const string Case1Id = "/lpc/x/fan/3";
    private const string Case2Id = "/lpc/x/fan/4";
    private const string Case3Id = "/lpc/x/fan/5";

    private sealed class FakeFanSensors : IFanSensors
    {
        public FakeFanSensors(FanSnapshot current) => Current = current;
        public FanSnapshot Current { get; set; }
    }

    private static FanSensor Sensor(string id, int? rpm) => new(id, "Fan " + id, rpm);

    private static FanSnapshot Snap(FanStatus status, params FanSensor[] fans) => new(status, fans);

    private static FanSnapshot AllOk() => Snap(FanStatus.Ok,
        Sensor(CpuFanId, 1000), Sensor(PumpId, 2000), Sensor(CpuOptId, 3000),
        Sensor(Case1Id, 4000), Sensor(Case2Id, 5000), Sensor(Case3Id, 6000));

    private static Dictionary<string, string?> AllRoles() => new()
    {
        ["telemetry.sensor.cpuFan"] = CpuFanId,
        ["telemetry.sensor.pump"] = PumpId,
        ["telemetry.sensor.cpuOpt"] = CpuOptId,
        ["telemetry.sensor.caseFan1"] = Case1Id,
        ["telemetry.sensor.caseFan2"] = Case2Id,
        ["telemetry.sensor.caseFan3"] = Case3Id,
    };

    private static FanRoleProvider Make(IFanSensors sensors, Dictionary<string, string?> settings) =>
        new(sensors, key => settings.TryGetValue(key, out var value) ? value : null);

    private static double? Rpm(ITelemetryProvider provider, string key)
    {
        var value = provider.Read(key, string.Empty);
        return value == null ? null : System.Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    // (1) role keys -> engine keys -> that sensor's rpm.
    [Fact]
    public void S26_RoleKeys_ServeAssignedSensorRpm_ForEveryFanKey()
    {
        var provider = Make(new FakeFanSensors(AllOk()), AllRoles());

        Assert.Equal(1000d, Rpm(provider, "cpu.fan"));
        Assert.Equal(2000d, Rpm(provider, "fan.pump"));
        Assert.Equal(3000d, Rpm(provider, "fan.cpuopt"));
        Assert.Equal(4000d, Rpm(provider, "fan.case1"));
        Assert.Equal(5000d, Rpm(provider, "fan.case2"));
        Assert.Equal(6000d, Rpm(provider, "fan.case3"));
    }

    // (2) "none", empty, null or unknown sensor id -> no value for that key; other keys still live (no leak).
    [Theory]
    [InlineData("none")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("/lpc/unknown/fan/9")]
    public void S26_UnassignedOrUnknownRole_ReadsNull_NeverAnotherSensorRpm(string? roleValue)
    {
        var roles = AllRoles();
        roles["telemetry.sensor.cpuFan"] = roleValue;
        var provider = Make(new FakeFanSensors(AllOk()), roles);

        Assert.Equal(2000d, Rpm(provider, "fan.pump"));
        Assert.Null(provider.Read("cpu.fan", string.Empty));
    }

    // (3) assigned sensor reports rpm null -> key has no value.
    [Fact]
    public void S26_SensorWithNullRpm_ReadsNull()
    {
        var snapshot = Snap(FanStatus.Ok, Sensor(CpuFanId, null), Sensor(PumpId, 2000));
        var provider = Make(new FakeFanSensors(snapshot), AllRoles());

        Assert.Equal(2000d, Rpm(provider, "fan.pump"));
        Assert.Null(provider.Read("cpu.fan", string.Empty));
    }

    // (4) status not ok -> every fan key null, even though sensors with rpm are still listed.
    [Theory]
    [InlineData(FanStatus.Missing)]
    [InlineData(FanStatus.Off)]
    [InlineData(FanStatus.Declined)]
    [InlineData(FanStatus.Error)]
    [InlineData(FanStatus.Unavailable)]
    public void S26_NonOkStatus_ReadsNullForAllFanKeys(FanStatus status)
    {
        var sensors = new FakeFanSensors(AllOk());
        var provider = Make(sensors, AllRoles());
        Assert.Equal(1000d, Rpm(provider, "cpu.fan"));

        sensors.Current = Snap(status,
            Sensor(CpuFanId, 1000), Sensor(PumpId, 2000), Sensor(CpuOptId, 3000),
            Sensor(Case1Id, 4000), Sensor(Case2Id, 5000), Sensor(Case3Id, 6000));

        Assert.Null(provider.Read("cpu.fan", string.Empty));
        Assert.Null(provider.Read("fan.pump", string.Empty));
        Assert.Null(provider.Read("fan.cpuopt", string.Empty));
        Assert.Null(provider.Read("fan.case1", string.Empty));
        Assert.Null(provider.Read("fan.case2", string.Empty));
        Assert.Null(provider.Read("fan.case3", string.Empty));
    }

    // (5) role change at runtime -> next read follows the new assignment (no cached mapping).
    [Fact]
    public void S26_RoleChangeAtRuntime_NextReadFollowsNewAssignment()
    {
        var roles = AllRoles();
        var provider = Make(new FakeFanSensors(AllOk()), roles);
        Assert.Equal(1000d, Rpm(provider, "cpu.fan"));

        roles["telemetry.sensor.cpuFan"] = PumpId;
        Assert.Equal(2000d, Rpm(provider, "cpu.fan"));

        roles["telemetry.sensor.cpuFan"] = "none";
        Assert.Null(provider.Read("cpu.fan", string.Empty));
    }

    // ---- T30b RED: cpu.voltage via FanSnapshot volts (VoltSensor type and 3-arg FanSnapshot resolved at runtime).
    private const string VoltTypeName = "OpenTurzx.Core.Telemetry.Providers.VoltSensor";
    private const string VoltSettingKey = "telemetry.sensor.cpuVolt";

    private static FanSnapshot VoltSnap(FanStatus status, params (string Name, double? Volts)[] volts)
    {
        var voltType = typeof(FanSnapshot).Assembly.GetType(VoltTypeName);
        Assert.NotNull(voltType); // RED until VoltSensor exists
        var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(voltType!))!;
        foreach (var (name, v) in volts)
            list.Add(Activator.CreateInstance(voltType!, "volt-" + name, name, v));
        var ctor = typeof(FanSnapshot).GetConstructor(new[]
        {
            typeof(FanStatus), typeof(IReadOnlyList<FanSensor>), typeof(IReadOnlyList<>).MakeGenericType(voltType!),
        });
        Assert.NotNull(ctor); // RED until FanSnapshot gains the volts parameter
        return (FanSnapshot)ctor!.Invoke(new object?[] { status, new List<FanSensor>(), list })!;
    }

    private static FanRoleProvider VoltProvider(FanSnapshot snap, string? setting) =>
        Make(new FakeFanSensors(snap), new Dictionary<string, string?> { [VoltSettingKey] = setting });

    [Fact]
    public void T30b_CpuVoltage_IsServedByProviderKeys()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("Vcore", 1.15)), null);
        Assert.Contains("cpu.voltage", provider.Keys.Select(k => k.Key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("auto")]
    public void T30b_CpuVoltageAuto_PrefersVcoreOverEarlierSensor(string? setting)
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", 1.2), ("Vcore", 1.15)), setting);
        Assert.Equal(1.15d, Rpm(provider, "cpu.voltage"));
    }

    [Fact]
    public void T30b_CpuVoltageAuto_VcoreNameIsCaseInsensitive()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", 1.2), ("vcore", 1.15)), "auto");
        Assert.Equal(1.15d, Rpm(provider, "cpu.voltage"));
    }

    [Fact]
    public void T30b_CpuVoltageAuto_WithoutVcore_UsesFirstSensorWithValue()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", null), ("CPU Core", 1.3), ("SoC", 1.1)), "auto");
        Assert.Equal(1.3d, Rpm(provider, "cpu.voltage"));
    }

    [Fact]
    public void T30b_CpuVoltageNamed_ServesThatSensor()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", 1.2), ("Vcore", 1.15)), "VID");
        Assert.Equal(1.2d, Rpm(provider, "cpu.voltage"));
    }

    // T094 S3: unknown/bogus stored name -> same value as auto (Vcore, else first volt with a value).
    [Fact]
    public void T94_CpuVoltageBogusName_FallsBackToAuto_PrefersVcore()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", 1.2), ("Vcore", 1.15)), "xyz");
        Assert.Equal(1.15d, Rpm(provider, "cpu.voltage"));
    }

    [Fact]
    public void T94_CpuVoltageBogusName_WithoutVcore_FallsBackToFirstWithValue()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", null), ("CPU Core", 1.3), ("SoC", 1.1)), "xyz");
        Assert.Equal(1.3d, Rpm(provider, "cpu.voltage"));
    }

    // T094 S3: selected sensor vanished from the list -> auto value, never null.
    [Fact]
    public void T94_CpuVoltageVanishedName_FallsBackToAutoValue()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", 1.2), ("Vcore", 1.15)), "Gone");
        Assert.Equal(1.15d, Rpm(provider, "cpu.voltage"));
    }

    // T094 S3: "none" keeps reading null; a known name keeps serving that sensor.
    [Fact]
    public void T94_CpuVoltageNoneSetting_StaysNull()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", 1.2), ("Vcore", 1.15)), "none");
        Assert.Null(provider.Read("cpu.voltage", string.Empty));
    }

    [Fact]
    public void T94_CpuVoltageKnownName_StillServesThatSensor()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", 1.2), ("Vcore", 1.15)), "VID");
        Assert.Equal(1.2d, Rpm(provider, "cpu.voltage"));
    }

    [Fact]
    public void T30b_CpuVoltage_NoSensors_ReadsNull()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok), "auto");
        Assert.Null(provider.Read("cpu.voltage", string.Empty));
    }

    [Theory]
    [InlineData(FanStatus.Missing)]
    [InlineData(FanStatus.Error)]
    [InlineData(FanStatus.Unavailable)]
    public void T30b_CpuVoltage_NonOkStatus_ReadsNull(FanStatus status)
    {
        var provider = VoltProvider(VoltSnap(status, ("Vcore", 1.15)), "auto");
        Assert.Null(provider.Read("cpu.voltage", string.Empty));
    }

    [Fact]
    public void T30b_CpuVoltage_NoneSetting_ReadsNull()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("Vcore", 1.15)), "none");
        Assert.Null(provider.Read("cpu.voltage", string.Empty));
    }

    [Fact]
    public void T30b_CpuVoltage_NullOrNaNValue_ReadsNull()
    {
        var nullValue = VoltProvider(VoltSnap(FanStatus.Ok, ("Vcore", null)), "Vcore");
        Assert.Null(nullValue.Read("cpu.voltage", string.Empty));

        var nanValue = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", double.NaN)), "VID");
        Assert.Null(nanValue.Read("cpu.voltage", string.Empty));
    }

    [Fact]
    public void T30b_CpuVoltage_ZeroIsValidValue()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("Vcore", 0.0)), "auto");
        Assert.Equal(0d, Rpm(provider, "cpu.voltage"));
    }

    [Fact]
    public void T30b_CpuVoltage_DuplicateNames_UsesFirst()
    {
        var provider = VoltProvider(VoltSnap(FanStatus.Ok, ("VID", 1.2), ("VID", 1.3)), "VID");
        Assert.Equal(1.2d, Rpm(provider, "cpu.voltage"));
    }

    // Existing 2-arg FanSnapshot callers keep working: fan roles live, no voltage.
    [Fact]
    public void T30b_TwoArgFanSnapshot_StillServesFanRoles_AndNoVoltage()
    {
        var roles = AllRoles();
        roles[VoltSettingKey] = "auto";
        var provider = Make(new FakeFanSensors(AllOk()), roles);

        Assert.Equal(1000d, Rpm(provider, "cpu.fan"));
        Assert.Null(provider.Read("cpu.voltage", string.Empty));
    }

    // ---- T221: role setting "auto" resolves a fan by name / unclaimed pool ----
    private static FanSensor Named(string id, string name, int? rpm) => new(id, name, rpm);

    private static Dictionary<string, string?> Auto(params string[] roles) =>
        roles.ToDictionary(r => "telemetry.sensor." + r, _ => (string?)"auto");

    [Fact]
    public void T221_CpuFanAuto_PicksCpuNamedFan_CaseInsensitive_ElseFirst()
    {
        var withCpu = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "Chassis 1", 100), Named("b", "cpu_fan", 200), Named("c", "CPU Fan", 300))), Auto("cpuFan"));
        Assert.Equal(200d, Rpm(withCpu, "cpu.fan"));

        var noCpu = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "Chassis 1", 100), Named("b", "Chassis 2", 200))), Auto("cpuFan"));
        Assert.Equal(100d, Rpm(noCpu, "cpu.fan"));
    }

    [Fact]
    public void T221_CaseFansAuto_TakeUnclaimedFansInOrder_NeverCpuFan()
    {
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "Chassis 1", 100), Named("b", "CPU Fan", 200), Named("c", "Chassis 2", 300), Named("d", "Chassis 3", 400))),
            Auto("cpuFan", "caseFan1", "caseFan2"));

        Assert.Equal(200d, Rpm(provider, "cpu.fan"));
        Assert.Equal(100d, Rpm(provider, "fan.case1"));
        Assert.Equal(300d, Rpm(provider, "fan.case2"));
    }

    [Fact]
    public void T221_ExplicitIdOnOtherRole_IsExcludedFromAutoPool()
    {
        var settings = Auto("caseFan1");
        settings["telemetry.sensor.cpuFan"] = "a";
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "Chassis 1", 100), Named("b", "Chassis 2", 200))), settings);

        Assert.Equal(100d, Rpm(provider, "cpu.fan"));
        Assert.Equal(200d, Rpm(provider, "fan.case1"));
    }

    [Fact]
    public void T221_NoFans_AllAutoRolesNull_FewFans_FillCpuFirst()
    {
        var all = Auto("cpuFan", "pump", "cpuOpt", "caseFan1", "caseFan2");
        var none = Make(new FakeFanSensors(Snap(FanStatus.Ok)), all);
        foreach (var key in new[] { "cpu.fan", "fan.pump", "fan.cpuopt", "fan.case1", "fan.case2" })
            Assert.Null(none.Read(key, string.Empty));

        var one = Make(new FakeFanSensors(Snap(FanStatus.Ok, Named("a", "Fan", 100))), all);
        Assert.Equal(100d, Rpm(one, "cpu.fan"));
        Assert.Null(one.Read("fan.case1", string.Empty));
        Assert.Null(one.Read("fan.case2", string.Empty));
    }

    [Fact]
    public void T221_AutoPickWithNullRpm_KeepsSlot_ReadsNull()
    {
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "CPU Fan", 100), Named("b", "Chassis 1", null), Named("c", "Chassis 2", 300))),
            Auto("cpuFan", "caseFan1", "caseFan2"));

        Assert.Null(provider.Read("fan.case1", string.Empty));
        Assert.Equal(300d, Rpm(provider, "fan.case2"));
    }

    [Theory]
    [InlineData(FanStatus.Missing)]
    [InlineData(FanStatus.Error)]
    [InlineData(FanStatus.Declined)]
    [InlineData(FanStatus.Off)]
    [InlineData(FanStatus.Unavailable)]
    public void T221_AutoWithNonOkStatus_ReadsNull(FanStatus status)
    {
        var provider = Make(new FakeFanSensors(Snap(status, Named("a", "CPU Fan", 100))), Auto("cpuFan"));
        Assert.Null(provider.Read("cpu.fan", string.Empty));
    }

    [Fact]
    public void T221_PumpAndOptAuto_MatchByName_CpuFanSkipsOptAndPump_ZeroRpmValid()
    {
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("c", "Fan C", 700), Named("a", "CPU_OPT", 500), Named("b", "AIO PUMP", 0))),
            Auto("cpuFan", "pump", "cpuOpt"));

        Assert.Equal(700d, Rpm(provider, "cpu.fan"));
        Assert.Equal(0d, Rpm(provider, "fan.pump"));
        Assert.Equal(500d, Rpm(provider, "fan.cpuopt"));

        var noMatch = Make(new FakeFanSensors(Snap(FanStatus.Ok, Named("c", "Fan C", 700))), Auto("pump", "cpuOpt"));
        Assert.Null(noMatch.Read("fan.pump", string.Empty));
        Assert.Null(noMatch.Read("fan.cpuopt", string.Empty));
    }

    [Fact]
    public void T221_SettingFlipsBetweenAutoAndExplicit_FollowsNextRead()
    {
        var settings = Auto("cpuFan");
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "Chassis 1", 100), Named("b", "CPU Fan", 200))), settings);

        Assert.Equal(200d, Rpm(provider, "cpu.fan"));
        settings["telemetry.sensor.cpuFan"] = "a";
        Assert.Equal(100d, Rpm(provider, "cpu.fan"));
        settings["telemetry.sensor.cpuFan"] = "auto";
        Assert.Equal(200d, Rpm(provider, "cpu.fan"));
    }

    [Fact]
    public void T221_CaseFan3Auto_UsesSamePool()
    {
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "CPU Fan", 100), Named("b", "C1", 200), Named("c", "C2", 300), Named("d", "C3", 400))),
            Auto("cpuFan", "caseFan1", "caseFan2", "caseFan3"));

        Assert.Equal(400d, Rpm(provider, "fan.case3"));
    }

    [Fact]
    public void T231_CpuFanAuto_NoCpuNamed_SkipsOptAndPumpFans()
    {
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "Pump", 100), Named("b", "CPU_OPT", 200), Named("c", "Sys1", 300))), Auto("cpuFan"));

        Assert.Equal(300d, Rpm(provider, "cpu.fan"));
    }

    [Fact]
    public void T231_PumpAndCpuFanAuto_NoDoublePick()
    {
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "Pump", 100), Named("b", "Sys1", 300))), Auto("cpuFan", "pump"));

        Assert.Equal(300d, Rpm(provider, "cpu.fan"));
        Assert.Equal(100d, Rpm(provider, "fan.pump"));
    }

    [Fact]
    public void T231_CpuFanAuto_AllOptOrPump_FallsBackToFirstFan()
    {
        var provider = Make(new FakeFanSensors(Snap(FanStatus.Ok,
            Named("a", "Pump", 100), Named("b", "CPU_OPT", 200))), Auto("cpuFan"));

        Assert.Equal(100d, Rpm(provider, "cpu.fan"));
    }
}
