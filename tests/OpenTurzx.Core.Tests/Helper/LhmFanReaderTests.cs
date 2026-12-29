// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using OpenTurzx.Core.Helper;
using OpenTurzx.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S26 Plan step 2 (LhmFanReader in the Helper project; no test project references Helper, so the seam tests live here).
// Seams: IPawnIoProbe (registry gate), ILhmHardwareFactory (LHM stand-in), LhmSensorReading (LHM-like tuple),
// pure MapFans. RED tests: fakes only, headless, no LibreHardwareMonitor types.
public sealed class LhmFanReaderTests
{
    private const string CpuFanId = "/lpc/it8689e/0/fan/0";
    private const string SystemFanId = "/lpc/it8689e/0/fan/1";
    private const string PumpFanId = "/lpc/it8689e/0/fan/4";

    private static LhmSensorReading Fan(string id, string name, float? value) =>
        new(id, name, LhmSensorType.Fan, value);

    private static LhmSensorReading Other(string id, string name, LhmSensorType type, float? value) =>
        new(id, name, type, value);

    private sealed class FakePawnIoProbe : IPawnIoProbe
    {
        public bool Installed { get; set; }
        public bool IsInstalled() => Installed;
    }

    private sealed class FakeHardwareFactory : ILhmHardwareFactory
    {
        public IReadOnlyList<LhmSensorReading> Sensors { get; set; } = Array.Empty<LhmSensorReading>();
        public int ReadCalls { get; private set; }

        public IReadOnlyList<LhmSensorReading> ReadSensors()
        {
            ReadCalls++;
            return Sensors;
        }
    }

    [Fact]
    public void Read_ReturnsMissingDriver_AndNeverOpensHardware_WhenPawnIoNotInstalled()
    {
        var probe = new FakePawnIoProbe { Installed = false };
        var hardware = new FakeHardwareFactory
        {
            Sensors = new[] { Fan(CpuFanId, "CPU Fan", 1503f) },
        };

        using var reader = new LhmFanReader(probe, hardware);
        var response = reader.Read();

        Assert.NotNull(response);
        Assert.Equal("missing", response.Driver);
        Assert.Empty(response.Fans);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void Read_ReturnsOkAndMappedFans_WhenPawnIoInstalled()
    {
        var probe = new FakePawnIoProbe { Installed = true };
        var hardware = new FakeHardwareFactory
        {
            Sensors = new[]
            {
                Fan(CpuFanId, "CPU Fan", 1503f),
                Other(SystemFanId, "Temperature", LhmSensorType.Temperature, 45f),
            },
        };

        using var reader = new LhmFanReader(probe, hardware);
        var response = reader.Read();

        Assert.NotNull(response);
        Assert.Equal("ok", response.Driver);
        Assert.Equal(1, hardware.ReadCalls);
        var fan = Assert.Single(response.Fans);
        Assert.Equal(CpuFanId, fan.Id);
        Assert.Equal("CPU Fan", fan.Name);
        Assert.Equal(1503, fan.Rpm);
    }

    [Fact]
    public void MapFans_RoundsRpmToInt()
    {
        var fans = LhmFanReader.MapFans(new[]
        {
            Fan(CpuFanId, "CPU Fan", 1502.6f),
            Fan(SystemFanId, "System Fan #1", 760f),
        });

        Assert.Equal(2, fans.Count);
        Assert.Equal(1503, fans[0].Rpm);
        Assert.Equal(760, fans[1].Rpm);
    }

    [Fact]
    public void MapFans_KeepsZeroRpm_AsZeroNotNull()
    {
        var fans = LhmFanReader.MapFans(new[] { Fan(SystemFanId, "System Fan #3", 0f) });

        var fan = Assert.Single(fans);
        Assert.Equal(0, fan.Rpm);
    }

    [Fact]
    public void MapFans_NanAndNullValues_BecomeNullRpm()
    {
        var fans = LhmFanReader.MapFans(new[]
        {
            Fan(CpuFanId, "CPU Fan", float.NaN),
            Fan(SystemFanId, "System Fan #2", null),
        });

        Assert.Equal(2, fans.Count);
        Assert.Null(fans[0].Rpm);
        Assert.Null(fans[1].Rpm);
    }

    [Fact]
    public void MapFans_IgnoresNonFanSensors()
    {
        var fans = LhmFanReader.MapFans(new[]
        {
            Other("/lpc/it8689e/0/temperature/0", "CPU", LhmSensorType.Temperature, 61f),
            Other("/lpc/it8689e/0/control/0", "CPU Fan", LhmSensorType.Control, 40f),
            Fan(CpuFanId, "CPU Fan", 1503f),
        });

        var fan = Assert.Single(fans);
        Assert.Equal(CpuFanId, fan.Id);
        Assert.Equal(1503, fan.Rpm);
    }

    [Fact]
    public void MapFans_PreservesHardwareOrder_AndCopiesIdAndName()
    {
        var fans = LhmFanReader.MapFans(new[]
        {
            Fan(PumpFanId, "Pump", 1275f),
            Other("/lpc/it8689e/0/temperature/0", "CPU", LhmSensorType.Temperature, 61f),
            Fan(CpuFanId, "CPU Fan", 1503f),
        });

        Assert.Equal(2, fans.Count);
        Assert.Equal(PumpFanId, fans[0].Id);
        Assert.Equal("Pump", fans[0].Name);
        Assert.Equal(CpuFanId, fans[1].Id);
        Assert.Equal("CPU Fan", fans[1].Name);
    }

    // T30a (voltage list). LhmSensorType.Voltage and LhmFanReader.MapVolts exist (GREEN); still looked up at runtime to keep the test compile-independent.
    private const string Volt12Id = "/lpc/it8689e/0/voltage/0";
    private const string Volt5Id = "/lpc/it8689e/0/voltage/1";

    private static LhmSensorType VoltageType()
    {
        Assert.True(Enum.TryParse("Voltage", out LhmSensorType t), "LhmSensorType.Voltage is missing");
        return t;
    }

    private static LhmSensorReading Volt(string id, string name, float? value) =>
        new(id, name, VoltageType(), value);

    private static MethodInfo MapVoltsMethod()
    {
        var m = typeof(LhmFanReader).GetMethod("MapVolts", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(m);
        return m!;
    }

    private static List<(string Id, string Name, double? Volts)> ToVoltTuples(object? collection)
    {
        Assert.NotNull(collection);
        var list = new List<(string Id, string Name, double? Volts)>();
        foreach (var item in (System.Collections.IEnumerable)collection!)
        {
            var t = item!.GetType();
            list.Add((
                (string)t.GetProperty("Id")!.GetValue(item)!,
                (string)t.GetProperty("Name")!.GetValue(item)!,
                (double?)t.GetProperty("Volts")!.GetValue(item)));
        }
        return list;
    }

    private static List<(string Id, string Name, double? Volts)> MapVolts(params LhmSensorReading[] sensors) =>
        ToVoltTuples(MapVoltsMethod().Invoke(null, new object[] { sensors }));

    private static object? VoltsOf(FanResponse response)
    {
        var p = typeof(FanResponse).GetProperty("Volts");
        Assert.NotNull(p);
        return p!.GetValue(response);
    }

    private sealed class ThrowingHardwareFactory : ILhmHardwareFactory
    {
        public IReadOnlyList<LhmSensorReading> ReadSensors() => throw new InvalidOperationException("LHM failed");
    }

    [Fact]
    public void T30a_MapVolts_MapsOnlyVoltageSensors()
    {
        var volts = MapVolts(
            Volt(Volt12Id, "+12V", 12.1f),
            Other("/lpc/it8689e/0/temperature/0", "CPU", LhmSensorType.Temperature, 61f),
            Fan(CpuFanId, "CPU Fan", 1503f),
            Other("/lpc/it8689e/0/control/0", "CPU Fan", LhmSensorType.Control, 40f),
            Volt(Volt5Id, "+5V", 5.02f));

        Assert.Equal(2, volts.Count);
        Assert.Equal(Volt12Id, volts[0].Id);
        Assert.Equal(Volt5Id, volts[1].Id);
    }

    [Fact]
    public void T30a_MapVolts_CopiesIdNameAndRoundedValue()
    {
        var volts = MapVolts(Volt(Volt12Id, "+12V", 12.25f));

        var v = Assert.Single(volts);
        Assert.Equal(Volt12Id, v.Id);
        Assert.Equal("+12V", v.Name);
        Assert.NotNull(v.Volts);
        Assert.Equal(12.25, v.Volts!.Value, 3);
    }

    [Fact]
    public void T30a_MapVolts_NanAndNullValues_BecomeNullVolts_NeverZero()
    {
        var volts = MapVolts(
            Volt(Volt12Id, "+12V", float.NaN),
            Volt(Volt5Id, "+5V", null));

        Assert.Equal(2, volts.Count);
        Assert.Null(volts[0].Volts);
        Assert.Null(volts[1].Volts);
    }

    [Fact]
    public void T30a_MapVolts_EmptySensors_ReturnsEmpty()
    {
        var volts = MapVolts();

        Assert.Empty(volts);
    }

    [Fact]
    public void T30a_MapVolts_KeepsDuplicateNames()
    {
        var volts = MapVolts(
            Volt(Volt12Id, "+12V", 12f),
            Volt(Volt5Id, "+12V", 11.9f));

        Assert.Equal(2, volts.Count);
        Assert.Equal("+12V", volts[0].Name);
        Assert.Equal("+12V", volts[1].Name);
        Assert.Equal(Volt5Id, volts[1].Id);
    }

    [Fact]
    public void T30a_EnumOrder_ExistingMembersUnchanged_PowerAppendedLast()
    {
        var names = Enum.GetNames(typeof(LhmSensorType));

        Assert.Equal(new[] { "Fan", "Temperature", "Control", "Other", "Voltage", "Power" }, names.Take(6).ToArray());
    }

    [Fact]
    public void T30a_Read_Ok_PopulatesVolts()
    {
        var probe = new FakePawnIoProbe { Installed = true };
        var hardware = new FakeHardwareFactory
        {
            Sensors = new[]
            {
                Fan(CpuFanId, "CPU Fan", 1503f),
                Volt(Volt12Id, "+12V", 12.1f),
            },
        };

        using var reader = new LhmFanReader(probe, hardware);
        var response = reader.Read();

        Assert.Equal("ok", response.Driver);
        var volts = ToVoltTuples(VoltsOf(response));
        var v = Assert.Single(volts);
        Assert.Equal(Volt12Id, v.Id);
        Assert.Equal(12.1, v.Volts!.Value, 3);
        Assert.Single(response.Fans);
    }

    [Fact]
    public void T30a_Read_ProbeMissing_VoltsEmptyNotNull()
    {
        var probe = new FakePawnIoProbe { Installed = false };
        var hardware = new FakeHardwareFactory
        {
            Sensors = new[] { Volt(Volt12Id, "+12V", 12.1f) },
        };

        using var reader = new LhmFanReader(probe, hardware);
        var response = reader.Read();

        Assert.Equal("missing", response.Driver);
        Assert.Empty(ToVoltTuples(VoltsOf(response)));
    }

    [Fact]
    public void T30a_Read_HardwareThrows_DriverError_VoltsEmpty()
    {
        var probe = new FakePawnIoProbe { Installed = true };

        using var reader = new LhmFanReader(probe, new ThrowingHardwareFactory());
        var response = reader.Read();

        Assert.Equal("error", response.Driver);
        Assert.Empty(ToVoltTuples(VoltsOf(response)));
    }

    [Fact]
    public void T280_Read_MapsCpuTctlAndPackagePower()
    {
        var probe = new FakePawnIoProbe { Installed = true };
        var hardware = new FakeHardwareFactory
        {
            Sensors = new[]
            {
                Other("/amdcpu/0/temperature/2", "CCD1 (Tdie)", LhmSensorType.Temperature, 53.1f),
                Other("/amdcpu/0/temperature/0", "Core (Tctl/Tdie)", LhmSensorType.Temperature, 55.25f),
                Other("/amdcpu/0/power/0", "Package", LhmSensorType.Power, 54.2f),
                Other("/lpc/it8689e/0/temperature/0", "Core (Tctl/Tdie)", LhmSensorType.Temperature, 99f),
            },
        };

        using var reader = new LhmFanReader(probe, hardware);
        var response = reader.Read();

        Assert.Equal(55.25, response.CpuTemp);
        Assert.Equal(54.2, response.CpuPower!.Value, 3);
    }

    [Fact]
    public void T655_MapCpuTemp_IntelCpuPackage_ReturnsTemp()
    {
        var result = LhmFanReader.MapCpuTemp(new[]
        {
            Other("/intelcpu/0/temperature/0", "Core Max", LhmSensorType.Temperature, 70.5f),
            Other("/intelcpu/0/temperature/1", "CPU Package", LhmSensorType.Temperature, 61.5f),
        });

        Assert.Equal(61.5, result);
    }

    [Fact]
    public void T655_MapCpuTemp_IntelOnlyCoreMax_ReturnsNull()
    {
        var result = LhmFanReader.MapCpuTemp(new[]
        {
            Other("/intelcpu/0/temperature/0", "Core Max", LhmSensorType.Temperature, 70.5f),
            Other("/intelcpu/0/temperature/1", "Core Average", LhmSensorType.Temperature, 65f),
            Other("/intelcpu/0/temperature/2", "CPU Core #1", LhmSensorType.Temperature, 62f),
        });

        Assert.Null(result);
    }

    [Fact]
    public void T655_MapCpuTemp_NonCpuIdCpuPackage_ReturnsNull()
    {
        var result = LhmFanReader.MapCpuTemp(new[]
        {
            Other("/lpc/it8689e/0/temperature/0", "CPU Package", LhmSensorType.Temperature, 61.5f),
        });

        Assert.Null(result);
    }

    [Fact]
    public void T655_MapCpuTemp_NaN_ReturnsNull()
    {
        var result = LhmFanReader.MapCpuTemp(new[]
        {
            Other("/intelcpu/0/temperature/1", "CPU Package", LhmSensorType.Temperature, float.NaN),
        });

        Assert.Null(result);
    }

    [Fact]
    public void T655_MapCpuTemp_Null_ReturnsNull()
    {
        var result = LhmFanReader.MapCpuTemp(new[]
        {
            Other("/intelcpu/0/temperature/1", "CPU Package", LhmSensorType.Temperature, null),
        });

        Assert.Null(result);
    }

    [Fact]
    public void T280_Read_NoCpuSensors_CpuValuesNull()
    {
        var probe = new FakePawnIoProbe { Installed = true };
        var hardware = new FakeHardwareFactory
        {
            Sensors = new[] { Fan(CpuFanId, "CPU Fan", 1503f) },
        };

        using var reader = new LhmFanReader(probe, hardware);
        var response = reader.Read();

        Assert.Null(response.CpuTemp);
        Assert.Null(response.CpuPower);
    }

    [Fact]
    public void T972_MapSensors_ReturnsTemperatureControlPower_WithUnits_AndNoOtherTypes()
    {
        var sensors = LhmFanReader.MapSensors(new[]
        {
            Other("/a/temperature/0", "CPU", LhmSensorType.Temperature, 61.5f),
            Fan(CpuFanId, "CPU Fan", 1503f),
            Other("/a/control/0", "CPU Fan", LhmSensorType.Control, 40f),
            Other("/a/voltage/0", "+12V", LhmSensorType.Voltage, 12f),
            Other("/a/load/0", "Load", LhmSensorType.Other, 5f),
            Other("/a/power/0", "Package", LhmSensorType.Power, 54.5f),
        });

        Assert.Equal(
            new[]
            {
                ("/a/temperature/0", "CPU", "\u00B0C", (double?)61.5),
                ("/a/control/0", "CPU Fan", "%", 40d),
                ("/a/voltage/0", "+12V", "V", 12d),
                ("/a/power/0", "Package", "W", 54.5),
            },
            sensors.Select(s => (s.Id, s.Name, s.Unit, s.Value)));
    }

    [Fact]
    public void T972_MapSensors_NonFiniteAndMissingValues_BecomeNull()
    {
        var sensors = LhmFanReader.MapSensors(new[]
        {
            Other("/a/temperature/0", "A", LhmSensorType.Temperature, float.NaN),
            Other("/a/temperature/1", "B", LhmSensorType.Temperature, float.PositiveInfinity),
            Other("/a/temperature/2", "C", LhmSensorType.Temperature, float.NegativeInfinity),
            Other("/a/temperature/3", "D", LhmSensorType.Temperature, null),
        });

        Assert.Equal(4, sensors.Count);
        Assert.All(sensors, s => Assert.Null(s.Value));
    }

    [Fact]
    public void T972_Read_BoundsSensors_AndResponseFitsFrame_WithOneHardwareRead()
    {
        var readings = new List<LhmSensorReading>
        {
            Other(new string('x', 129), "Too long id", LhmSensorType.Temperature, 1f),
        };
        for (var i = 0; i < 250; i++)
        {
            readings.Add(Other(i.ToString("D3") + new string('i', 125), new string('n', 100), LhmSensorType.Temperature, -1.2345678E-30f));
        }
        var hardware = new FakeHardwareFactory { Sensors = readings };

        using var reader = new LhmFanReader(new FakePawnIoProbe { Installed = true }, hardware);
        var response = reader.Read();

        Assert.Equal("ok", response.Driver);
        Assert.Equal(1, hardware.ReadCalls);
        Assert.InRange(response.Sensors.Count, 150, LhmFanReader.MaxMappedSensors);
        Assert.All(response.Sensors, s => Assert.Equal(128, s.Id.Length));
        Assert.All(response.Sensors, s => Assert.Equal(new string('n', 64), s.Name));
        Assert.StartsWith("000", response.Sensors[0].Id);
        var bytes = Encoding.UTF8.GetByteCount(HelperProtocol.ToJson(response));
        Assert.InRange(bytes, 1, FrameCodec.MaxFrameBytes);
    }

    [Fact]
    public void T978_MapFans_InfiniteValues_BecomeNullRpm()
    {
        var fans = LhmFanReader.MapFans(new[]
        {
            Fan(CpuFanId, "CPU Fan", float.PositiveInfinity),
            Fan(SystemFanId, "System Fan #2", float.NegativeInfinity),
        });

        Assert.Equal(2, fans.Count);
        Assert.Null(fans[0].Rpm);
        Assert.Null(fans[1].Rpm);
    }

    [Fact]
    public void T978_MapVolts_InfiniteValues_BecomeNullVolts()
    {
        var volts = MapVolts(
            Volt(Volt12Id, "+12V", float.PositiveInfinity),
            Volt(Volt5Id, "+5V", float.NegativeInfinity));

        Assert.Equal(2, volts.Count);
        Assert.Null(volts[0].Volts);
        Assert.Null(volts[1].Volts);
    }

    [Fact]
    public void T978_MapCpuTemp_InfiniteValues_AreSkipped_NotReturned()
    {
        var result = LhmFanReader.MapCpuTemp(new[]
        {
            Other("/intelcpu/0/temperature/0", "Core (Tctl/Tdie)", LhmSensorType.Temperature, float.PositiveInfinity),
            Other("/intelcpu/0/temperature/1", "Core (Tctl/Tdie)", LhmSensorType.Temperature, float.NegativeInfinity),
        });

        Assert.Null(result);
    }

    [Fact]
    public void T978_MapCpuPower_InfiniteValues_AreSkipped_NotReturned()
    {
        var result = LhmFanReader.MapCpuPower(new[]
        {
            Other("/amdcpu/0/power/0", "Package", LhmSensorType.Power, float.PositiveInfinity),
            Other("/amdcpu/0/power/1", "Package", LhmSensorType.Power, float.NegativeInfinity),
        });

        Assert.Null(result);
    }

    [Fact]
    public void T978_Read_InfiniteValues_NeverReachResponse()
    {
        var probe = new FakePawnIoProbe { Installed = true };
        var hardware = new FakeHardwareFactory
        {
            Sensors = new[]
            {
                Fan(CpuFanId, "CPU Fan", float.PositiveInfinity),
                Volt(Volt12Id, "+12V", float.NegativeInfinity),
                Other("/amdcpu/0/temperature/0", "Core (Tctl/Tdie)", LhmSensorType.Temperature, float.PositiveInfinity),
                Other("/amdcpu/0/power/0", "Package", LhmSensorType.Power, float.NegativeInfinity),
                Other("/a/temperature/0", "CPU", LhmSensorType.Temperature, float.PositiveInfinity),
            },
        };

        using var reader = new LhmFanReader(probe, hardware);
        var response = reader.Read();

        Assert.Equal("ok", response.Driver);
        Assert.Null(Assert.Single(response.Fans).Rpm);
        Assert.Null(Assert.Single(ToVoltTuples(VoltsOf(response))).Volts);
        Assert.Null(response.CpuTemp);
        Assert.Null(response.CpuPower);
        Assert.Equal(4, response.Sensors.Count);
        Assert.All(response.Sensors, x => Assert.Null(x.Value));
    }

    [Fact]
    public void T978_MapSensors_NonAsciiIds_AreSkipped_AndNamesSanitized_DegreeSignKept()
    {
        var id = new string('x', 128);
        var sensors = LhmFanReader.MapSensors(new[]
        {
            Other(id + "é", "Keep", LhmSensorType.Temperature, 50f),
            Other("/a/temperature/0", "Teplota °C \u010d", LhmSensorType.Temperature, 50f),
        });

        var s = Assert.Single(sensors);
        Assert.Equal("/a/temperature/0", s.Id);
        Assert.Equal("Teplota ?C ?", s.Name);
        Assert.Equal("\u00B0C", s.Unit);
    }

    [Fact]
    public void T978_Read_200MaximalNonAsciiSensors_FitWithinFrame()
    {
        var readings = new List<LhmSensorReading>();
        for (var i = 0; i < 200; i++)
        {
            // Maximum-length ASCII id (non-ASCII ids are skipped) and maximum-length non-ASCII name.
            var id = i.ToString("D3") + new string('i', 125);
            readings.Add(Other(id, new string('ř', 128), LhmSensorType.Temperature, 1f));
        }

        var hardware = new FakeHardwareFactory { Sensors = readings };
        using var reader = new LhmFanReader(new FakePawnIoProbe { Installed = true }, hardware);
        var response = reader.Read();

        Assert.Equal("ok", response.Driver);
        Assert.Equal(200, response.Sensors.Count);
        Assert.All(response.Sensors, x => Assert.Equal(new string('?', 64), x.Name));
        var bytes = Encoding.UTF8.GetByteCount(HelperProtocol.ToJson(response));
        Assert.True(bytes <= FrameCodec.MaxFrameBytes, $"response {bytes} bytes exceeds frame {FrameCodec.MaxFrameBytes}");
    }

    [Fact]
    public void T972_FanResponse_SensorsRoundTrip_AndOldJsonWithoutSensorsIsEmpty()
    {
        var json = HelperProtocol.ToJson(new FanResponse
        {
            Sensors = new[] { new HelperSensor { Id = "/a/power/0", Name = "Package", Unit = "W", Value = 54.5 } },
        });

        Assert.Contains("\"sensors\":[{\"id\":\"/a/power/0\",\"name\":\"Package\",\"unit\":\"W\",\"v\":54.5}]", json);
        var sensor = Assert.Single(HelperProtocol.FromJson<FanResponse>(json)!.Sensors);
        Assert.Equal(54.5, sensor.Value);

        var old = HelperProtocol.FromJson<FanResponse>("{\"v\":1,\"id\":1,\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\",\"fans\":[],\"volts\":[]}");
        Assert.NotNull(old!.Sensors);
        Assert.Empty(old.Sensors);
    }
}
