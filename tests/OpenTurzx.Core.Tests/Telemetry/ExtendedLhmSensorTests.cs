// SPDX-License-Identifier: GPL-3.0-or-later
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

public sealed class ExtendedLhmSensorTests
{
    private sealed class FakeExtraSource(IReadOnlyList<ExtraSensor> sensors) : IExtraSensorSource
    {
        public IReadOnlyList<ExtraSensor> Sensors => sensors;
    }

    [Fact]
    public void MapSensors_SupportsPerCoreCpuAndAllExtendedTypes()
    {
        var readings = new[]
        {
            new LhmSensorReading("/amdcpu/0/load/2", "CPU Core #1", LhmSensorType.Load, 26.3f),
            new LhmSensorReading("/amdcpu/0/clock/3", "Core #1", LhmSensorType.Clock, 5120f),
            new LhmSensorReading("/amdcpu/0/power/1", "Core #1 (SMU)", LhmSensorType.Power, 8.4f),
            new LhmSensorReading("/amdcpu/0/voltage/2", "Core #1 VID", LhmSensorType.Voltage, 1.32f),
            new LhmSensorReading("/nvme/0/throughput/0", "Read Rate", LhmSensorType.Throughput, 524_288_000f),
            new LhmSensorReading("/nvme/0/level/0", "Remaining Life", LhmSensorType.Level, 99f),
            new LhmSensorReading("/cooler/0/flow/0", "Coolant Flow", LhmSensorType.Flow, 145f),
            new LhmSensorReading("/psu/0/current/0", "+12V Current", LhmSensorType.Current, 18.5f),
        };

        var mapped = LhmFanReader.MapSensors(readings);
        Assert.Equal(8, mapped.Count);
        Assert.Equal("%", mapped[0].Unit);
        Assert.Equal("MHz", mapped[1].Unit);
        Assert.Equal("W", mapped[2].Unit);
        Assert.Equal("V", mapped[3].Unit);
        Assert.Equal("MB/s", mapped[4].Unit);
        Assert.Equal(500.0, mapped[4].Value);
        Assert.Equal("%", mapped[5].Unit);
        Assert.Equal("L/h", mapped[6].Unit);
        Assert.Equal("A", mapped[7].Unit);
    }

    [Fact]
    public void ExtraSensorProvider_PassesPerCoreCpuAndCategorizesHardwareGroups()
    {
        var sensors = new[]
        {
            new ExtraSensor("/amdcpu/0/load/2", "CPU Core #1", "", "%", true),
            new ExtraSensor("/amdcpu/0/load/0", "CPU Total", "", "%", true),
            new ExtraSensor("/amdcpu/0/clock/3", "Core #1", "", "MHz", true),
            new ExtraSensor("/amdcpu/0/power/1", "Core #1 (SMU)", "", "W", true),
            new ExtraSensor("/amdcpu/0/power/0", "Package", "", "W", true),
            new ExtraSensor("/lpc/it8689e/voltage/0", "+12V", "", "V", true),
        };
        var provider = new ExtraSensorProvider(new FakeExtraSource(sensors));
        var listed = provider.Sensors;

        Assert.Contains(listed, s => s.Id == "/amdcpu/0/load/2");
        Assert.DoesNotContain(listed, s => s.Id == "/amdcpu/0/load/0");
        Assert.Contains(listed, s => s.Id == "/amdcpu/0/clock/3");
        Assert.Contains(listed, s => s.Id == "/amdcpu/0/power/1");
        Assert.DoesNotContain(listed, s => s.Id == "/amdcpu/0/power/0");
        Assert.Contains(listed, s => s.Id == "/lpc/it8689e/voltage/0");

        Assert.Equal("extra.cpu.load", ExtraSensorProvider.HardwareGroupOf("/amdcpu/0/load/2"));
        Assert.Equal("extra.mb", ExtraSensorProvider.HardwareGroupOf("/lpc/it8689e/voltage/0"));
        Assert.Equal("extra.gpu", ExtraSensorProvider.HardwareGroupOf("/gpu-nvidia/0/temperature/2"));
        Assert.Equal("extra.ram", ExtraSensorProvider.HardwareGroupOf("/ram/temperature/0"));
        Assert.Equal("extra.storage", ExtraSensorProvider.HardwareGroupOf("/nvme/0/level/0"));
        Assert.Equal("extra.cooler", ExtraSensorProvider.HardwareGroupOf("/cooler/0/flow/0"));
        Assert.Equal("extra.psu", ExtraSensorProvider.HardwareGroupOf("/psu/0/power/0"));
        Assert.Equal("extra.battery", ExtraSensorProvider.HardwareGroupOf("/battery/0/level/0"));
    }

    [Fact]
    public void HelperHardwareSensorProvider_ResolvesPackageAKeysAndPresentSet()
    {
        var sensors = new[]
        {
            new ExtraSensor("/gpu-nvidia/0/temperature/2", "GPU Hot Spot", "k1", "°C", true),
            new ExtraSensor("/gpu-nvidia/0/temperature/3", "GPU Memory Junction", "k2", "°C", true),
            new ExtraSensor("/gpu-nvidia/0/clock/4", "GPU Memory", "k3", "MHz", true),
            new ExtraSensor("/gpu-nvidia/0/control/1", "GPU Fan 1", "k4", "%", true),
            new ExtraSensor("/gpu-nvidia/0/load/2", "GPU Video Engine", "k5", "%", true),
            new ExtraSensor("/amdcpu/0/load/1", "CPU Core Max", "k6", "%", true),
            new ExtraSensor("/amdcpu/0/temperature/3", "CCD1 (Tdie)", "k7", "°C", true),
            new ExtraSensor("/lpc/it8689e/temperature/2", "VRM MOS", "k8", "°C", true),
            new ExtraSensor("/nvme/0/level/0", "Remaining Life", "k9", "%", true),
        };
        var vals = new Dictionary<string, double?>
        {
            ["/gpu-nvidia/0/temperature/2"] = 68.5,
            ["/gpu-nvidia/0/temperature/3"] = 62.0,
            ["/gpu-nvidia/0/clock/4"] = 11500.0,
            ["/gpu-nvidia/0/control/1"] = 45.0,
            ["/gpu-nvidia/0/load/2"] = 14.0,
            ["/amdcpu/0/load/1"] = 77.0,
            ["/amdcpu/0/temperature/3"] = 58.0,
            ["/lpc/it8689e/temperature/2"] = 41.0,
            ["/nvme/0/level/0"] = 99.0,
        };

        var p = new HelperHardwareSensorProvider(new FakeExtraSource(sensors), () => vals);
        Assert.Equal(68.5, p.Read("gpu.hotspot", ""));
        Assert.Equal(62.0, p.Read("gpu.mem.temp", ""));
        Assert.Equal(11500.0, p.Read("gpu.mem.clock", ""));
        Assert.Equal(45.0, p.Read("gpu.fan.pct", ""));
        Assert.Equal(14.0, p.Read("gpu.video.load", ""));
        Assert.Equal(77.0, p.Read("cpu.max.load", ""));
        Assert.Equal(58.0, p.Read("cpu.ccd1.temp", ""));
        Assert.Null(p.Read("cpu.ccd2.temp", ""));
        Assert.Equal(41.0, p.Read("mb.vrm.temp", ""));
        Assert.Equal(99.0, p.Read("disk.health", ""));

        var present = p.GetPresentKeys();
        Assert.Contains("gpu.hotspot", present);
        Assert.Contains("mb.vrm.temp", present);
        Assert.DoesNotContain("cpu.ccd2.temp", present);
        Assert.DoesNotContain("mb.chipset.temp", present);
    }
}
