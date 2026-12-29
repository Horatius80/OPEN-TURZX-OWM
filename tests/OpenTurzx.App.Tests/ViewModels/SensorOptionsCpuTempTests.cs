// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Reflection;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.App.Tests.ViewModels;

// T093 RED (slice S2 of T037): cpuTemp combo = "auto" first, then thermal zone ids in order, deduplicated.
// zoneNames is the 5th ctor param (Func<IReadOnlyList<string>>), resolved via reflection like voltNames (T30d)
// so the RED is an assertion failure, not a compile failure.
public class SensorOptionsCpuTempTests
{
    private static SensorOptionsSource WithZones(Func<IReadOnlyList<string>> zones, Func<IEnumerable<ITelemetryProvider>>? providers = null)
    {
        var ctor = typeof(SensorOptionsSource).GetConstructor(new[]
        {
            typeof(Func<IEnumerable<ITelemetryProvider>>), typeof(Func<IReadOnlyList<IGpuAdapter>>),
            typeof(Func<IReadOnlyList<string>>), typeof(Func<IReadOnlyList<string>>), typeof(Func<IReadOnlyList<string>>),
        });
        Assert.NotNull(ctor);
        Func<IEnumerable<ITelemetryProvider>> prov = providers ?? (() => Array.Empty<ITelemetryProvider>());
        Func<IReadOnlyList<IGpuAdapter>> gpu = () => new List<IGpuAdapter>();
        Func<IReadOnlyList<string>> nics = () => Array.Empty<string>();
        Func<IReadOnlyList<string>> volts = () => Array.Empty<string>();
        return (SensorOptionsSource)ctor!.Invoke(new object[] { prov, gpu, nics, volts, zones });
    }

    [Fact]
    public void CpuTemp_AutoFirst_ThenZoneIdsInOrder()
        => Assert.Equal(new[] { "auto", "TZ.A", "TZ.B" }, WithZones(() => new[] { "TZ.A", "TZ.B" }).Entries("Set.Sensors.CpuTemp"));

    [Fact]
    public void CpuTemp_EmptyZoneList_OnlyAuto()
        => Assert.Equal(new[] { "auto" }, WithZones(() => Array.Empty<string>()).Entries("Set.Sensors.CpuTemp"));

    [Fact]
    public void CpuTemp_DuplicatesAndBlanksRemoved_CaseInsensitive()
        => Assert.Equal(new[] { "auto", "TZ.A", "TZ.B" }, WithZones(() => new[] { "TZ.A", "", "tz.a", "  ", "TZ.B", "TZ.B" }).Entries("Set.Sensors.CpuTemp"));

    [Fact]
    public void CpuTemp_ZoneNamedAuto_DoesNotDuplicateAuto()
        => Assert.Equal(new[] { "auto", "TZ.A" }, WithZones(() => new[] { "Auto", "TZ.A" }).Entries("Set.Sensors.CpuTemp"));

    [Fact]
    public void CpuTemp_ZonesEvaluatedPerCall_HelperConnectsLater()
    {
        var zones = new List<string>();
        var src = WithZones(() => zones);
        Assert.Equal(new[] { "auto" }, src.Entries("Set.Sensors.CpuTemp"));
        zones.Add("TZ.A");
        Assert.Equal(new[] { "auto", "TZ.A" }, src.Entries("Set.Sensors.CpuTemp"));
    }

    [Fact]
    public void CpuTemp_ZoneNames_DoNotLeakIntoOtherRows()
    {
        var src = WithZones(() => new[] { "TZ.A" }, () => new[] { new FakeKeyProvider("cpu.fan", "fan.case1") });
        Assert.Equal(new[] { "cpu.fan" }, src.Entries("Set.Sensors.CpuFan"));
        Assert.Equal(new[] { "fan.case1" }, src.Entries("Set.Sensors.CaseFan1"));
        Assert.Empty(src.Entries("Set.Sensors.Netcard"));
        Assert.Equal(new[] { "auto", "TZ.A" }, src.Entries("Set.Sensors.CpuTemp"));
    }

    private sealed class FakeKeyProvider : ITelemetryProvider
    {
        public FakeKeyProvider(params string[] keys) { Keys = Array.ConvertAll(keys, k => new ProviderKey(k, 0)); }
        public string Id => "fake";
        public IReadOnlyList<ProviderKey> Keys { get; }
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public ProbeResult Probe() => new(true, "");
        public void Init() { }
        public object? Read(string key, string sub) => null;
        public void Dispose() { }
    }
}
