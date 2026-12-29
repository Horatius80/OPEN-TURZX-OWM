// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.App.Tests.ViewModels;

// T232 slice 1: Set.Fans lists FanSensor ids (not provider keys); the picked id must resolve in FanRoleProvider.
public sealed class FanRoleOptionsTests
{
    private const string CpuFanId = "/lpc/it8689e/0/fan/0";
    private const string SystemFanId = "/lpc/it8689e/0/fan/1";
    private const string PumpFanId = "/lpc/it8689e/0/fan/4";

    private sealed class FakeFanSensors : IFanSensors
    {
        public FakeFanSensors(FanSnapshot current) => Current = current;
        public FanSnapshot Current { get; set; }
    }

    private static FanSnapshot Snap(FanStatus status, params FanSensor[] fans) => new(status, fans);

    // Same selection as the Adapters.cs wiring lambda.
    private static SensorOptionsSource Source(FakeFanSensors sensors) =>
        new(() => Array.Empty<ITelemetryProvider>(), () => Array.Empty<IGpuAdapter>(), () => Array.Empty<string>(),
            () => Array.Empty<string>(), null,
            () => sensors.Current is { Status: FanStatus.Ok } s ? s.Fans : Array.Empty<FanSensor>());

    private static FakeFanSensors Ok(params FanSensor[] fans) => new(Snap(FanStatus.Ok, fans));

    private static FanRoleProvider Provider(IFanSensors sensors, Dictionary<string, string?> settings) =>
        new(sensors, key => settings.TryGetValue(key, out var v) ? v : null);

    [Fact]
    public void Legacy_ctor_without_fans_lists_nothing()
    {
        var src = new SensorOptionsSource(() => Array.Empty<ITelemetryProvider>());
        Assert.Empty(src.Entries("Set.Fans"));
        Assert.Empty(src.Entries("Set.Fans.Names"));
    }

    [Fact]
    public void Ok_snapshot_lists_ids_and_names_in_source_order()
    {
        var src = Source(Ok(new FanSensor(PumpFanId, "Pump", 2000), new FanSensor(CpuFanId, "CPU Fan", 1000), new FanSensor(SystemFanId, "System", null)));
        Assert.Equal(new[] { PumpFanId, CpuFanId, SystemFanId }, src.Entries("Set.Fans"));
        Assert.Equal(new[] { "Pump", "CPU Fan", "System" }, src.Entries("Set.Fans.Names"));
    }

    [Theory]
    [InlineData(FanStatus.Missing)]
    [InlineData(FanStatus.Error)]
    [InlineData(FanStatus.Declined)]
    [InlineData(FanStatus.Off)]
    [InlineData(FanStatus.Unavailable)]
    public void Non_ok_status_lists_nothing(FanStatus status)
    {
        var src = Source(new FakeFanSensors(Snap(status, new FanSensor(CpuFanId, "CPU Fan", 1000))));
        Assert.Empty(src.Entries("Set.Fans"));
        Assert.Empty(src.Entries("Set.Fans.Names"));
    }

    [Fact]
    public void Ok_with_zero_fans_lists_nothing() => Assert.Empty(Source(Ok()).Entries("Set.Fans"));

    [Fact]
    public void Duplicate_and_blank_ids_are_skipped_and_names_stay_aligned()
    {
        var src = Source(Ok(new FanSensor(CpuFanId, "CPU Fan", 1), new FanSensor(CpuFanId, "Dup", 2),
            new FanSensor(" ", "Blank", 3), new FanSensor("", "Empty", 4), new FanSensor(PumpFanId, "Pump", 5)));
        Assert.Equal(new[] { CpuFanId, PumpFanId }, src.Entries("Set.Fans"));
        Assert.Equal(new[] { "CPU Fan", "Pump" }, src.Entries("Set.Fans.Names"));
    }

    [Fact]
    public void Blank_name_falls_back_to_id()
    {
        var src = Source(Ok(new FanSensor(CpuFanId, "", 1), new FanSensor(PumpFanId, "  ", 2)));
        Assert.Equal(new[] { CpuFanId, PumpFanId }, src.Entries("Set.Fans.Names"));
    }

    [Fact]
    public void Provider_keys_no_longer_appear_in_fans_list()
    {
        var src = new SensorOptionsSource(() => new ITelemetryProvider[] { new KeyProvider("cpu.fan", "fan.pump") },
            () => Array.Empty<IGpuAdapter>(), () => Array.Empty<string>(), () => Array.Empty<string>(), null,
            () => new[] { new FanSensor(CpuFanId, "CPU Fan", null) });
        Assert.Equal(new[] { CpuFanId }, src.Entries("Set.Fans"));
    }

    [Fact]
    public void Picked_id_resolves_to_rpm_end_to_end()
    {
        var sensors = Ok(new FanSensor(CpuFanId, "CPU Fan", 1234), new FanSensor(PumpFanId, "Pump", 2345));
        var picks = Source(sensors).Entries("Set.Fans");
        var settings = new Dictionary<string, string?> { ["telemetry.sensor.cpuFan"] = picks[0], ["telemetry.sensor.pump"] = picks[1] };
        var provider = Provider(sensors, settings);
        Assert.Equal(1234.0, provider.Read("cpu.fan", ""));
        Assert.Equal(2345.0, provider.Read("fan.pump", ""));
    }

    [Fact]
    public void Same_id_for_two_roles_reads_same_rpm_at_provider_level()
    {
        var sensors = Ok(new FanSensor(CpuFanId, "CPU Fan", 1234));
        var settings = new Dictionary<string, string?> { ["telemetry.sensor.cpuFan"] = CpuFanId, ["telemetry.sensor.caseFan1"] = CpuFanId };
        var provider = Provider(sensors, settings);
        Assert.Equal(1234.0, provider.Read("cpu.fan", ""));
        Assert.Equal(1234.0, provider.Read("fan.case1", ""));
    }

    [Fact]
    public void Stale_none_and_non_ok_read_null()
    {
        var sensors = Ok(new FanSensor(CpuFanId, "CPU Fan", 1234));
        var settings = new Dictionary<string, string?>
        {
            ["telemetry.sensor.cpuFan"] = "/lpc/gone/fan/9",
            ["telemetry.sensor.pump"] = "none",
            ["telemetry.sensor.cpuOpt"] = CpuFanId,
        };
        var provider = Provider(sensors, settings);
        Assert.Null(provider.Read("cpu.fan", ""));
        Assert.Null(provider.Read("fan.pump", ""));
        Assert.Equal(1234.0, provider.Read("fan.cpuopt", ""));
        sensors.Current = Snap(FanStatus.Off, new FanSensor(CpuFanId, "CPU Fan", 1234));
        Assert.Null(provider.Read("fan.cpuopt", ""));
    }

    [Fact]
    public void Rpm_null_fan_is_listed_but_reads_null()
    {
        var sensors = Ok(new FanSensor(CpuFanId, "CPU Fan", null));
        var picks = Source(sensors).Entries("Set.Fans");
        Assert.Equal(new[] { CpuFanId }, picks);
        var provider = Provider(sensors, new Dictionary<string, string?> { ["telemetry.sensor.cpuFan"] = picks[0] });
        Assert.Null(provider.Read("cpu.fan", ""));
    }

    private sealed class KeyProvider : ITelemetryProvider
    {
        public KeyProvider(params string[] keys) { Keys = Array.ConvertAll(keys, k => new ProviderKey(k, 0)); }
        public string Id => "keys";
        public IReadOnlyList<ProviderKey> Keys { get; }
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public ProbeResult Probe() => new(true, "");
        public void Init() { }
        public object? Read(string key, string sub) => null;
        public void Dispose() { }
    }
}
