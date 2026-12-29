// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// T285 (UD:58): cpu.temp is served only by HelperCpuSensorProvider. Missing helper value -> no value ("--");
// never a value from an unrelated ACPI thermal zone.
public sealed class CpuTempSourceTests
{
    // T282: helper snapshot serves temp and power unchanged.
    [Fact]
    public void HelperProvider_ServesTempAndPower()
    {
        var p = new HelperCpuSensorProvider(() => 55.0, () => 54.0);
        Assert.Equal(55.0, p.Read("cpu.temp", ""));
        Assert.Equal(54.0, p.Read("cpu.power", ""));
    }

    [Fact]
    public void HelperProvider_NullValues_ReturnNull()
    {
        var p = new HelperCpuSensorProvider(() => null, () => null);
        Assert.Null(p.Read("cpu.temp", ""));
        Assert.Null(p.Read("cpu.power", ""));
    }

    private sealed class TestClock : ITimeSource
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

    // Edge case (T285): no cpu.temp provider registered at all -> NullNoSensor, Value null.
    private sealed class EmptyProvider : ITelemetryProvider
    {
        public string Id => "empty";
        public IReadOnlyList<ProviderKey> Keys { get; } = Array.Empty<ProviderKey>();
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public ProbeResult Probe() => new(true, "");
        public void Init() { }
        public object? Read(string key, string sub) => null;
        public void Dispose() { }
    }

    private static (TelemetryReading Temp, TelemetryReading Power) ResolveThroughEngine(double? helperTemp, double? helperPower)
    {
        var clock = new TestClock();
        var providers = new ITelemetryProvider[]
        {
            new HelperCpuSensorProvider(() => helperTemp, () => helperPower),
        };
        using var engine = new TelemetryEngine(clock, new ImmediateScheduler(), providers, new TelemetryEngineOptions(SafeMode: false));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp"), new TelemetryBinding("cpu.power") });
        for (int i = 0; i < 4; i++) { engine.Tick(); clock.Advance(250); }
        return (engine.Get("cpu.temp"), engine.Get("cpu.power"));
    }

    // T285: helper null (PawnIO absent / not elevated / sensor missing) -> no value, never the ACPI zone temp.
    [Fact]
    public void Engine_HelperNull_TempHasNoValue_NeverZone()
    {
        var (temp, power) = ResolveThroughEngine(null, null);
        Assert.Null(temp.Value);
        Assert.NotEqual(TelemetryStatus.Ok, temp.Status);
        Assert.Null(power.Value);
    }

    // T285: no cpu.temp provider registered at all -> Get("cpu.temp") NullNoSensor, Value null.
    [Fact]
    public void Engine_NoCpuTempProvider_Registered_TempHasNoValue()
    {
        var clock = new TestClock();
        using var engine = new TelemetryEngine(clock, new ImmediateScheduler(), new ITelemetryProvider[] { new EmptyProvider() }, new TelemetryEngineOptions(SafeMode: false));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp") });
        for (int i = 0; i < 4; i++) { engine.Tick(); clock.Advance(250); }
        var temp = engine.Get("cpu.temp");
        Assert.Null(temp.Value);
        Assert.Equal(TelemetryStatus.NullNoSensor, temp.Status);
    }

    [Fact]
    public void Engine_HelperValues_Served()
    {
        var (temp, power) = ResolveThroughEngine(55.0, 54.0);
        Assert.Equal(55.0, temp.Value);
        Assert.Equal(54.0, power.Value);
    }

    // T340: default cpu.temp source name = the original-style sensor (first match, R1-data-sources cpu.temp row).
    [Fact]
    public void CpuTempSource_DefaultSource_IsOriginalSensorName()
    {
        Assert.Equal("CPU Temp", TelemetryCatalogue.CpuTempDefaultSource);
    }

    // T340: setting absent / empty / whitespace / "auto" -> default source; helper value served unchanged.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("auto")]
    public void CpuTempSource_AutoSetting_ServesHelperValue(string? setting)
    {
        var source = TelemetryCatalogue.ResolveCpuTempSource(setting);
        Assert.Equal(TelemetryCatalogue.CpuTempDefaultSource, source);
        var (temp, power) = ResolveThroughEngine(55.0, 54.0);
        Assert.Equal(55.0, temp.Value);
        Assert.Equal(54.0, power.Value);
    }

    // T340: setting = the default name -> same value as today; cpu.power unaffected.
    [Fact]
    public void CpuTempSource_DefaultNameSetting_ServesHelperValue()
    {
        var source = TelemetryCatalogue.ResolveCpuTempSource(TelemetryCatalogue.CpuTempDefaultSource);
        Assert.Equal(TelemetryCatalogue.CpuTempDefaultSource, source);
        var (temp, power) = ResolveThroughEngine(55.0, 54.0);
        Assert.Equal(55.0, temp.Value);
        Assert.Equal(54.0, power.Value);
    }

    // T340: setting = a name we cannot serve -> no value ("--"), never another sensor; cpu.power still 54.0.
    [Theory]
    [InlineData("CPU Package")]
    [InlineData("TMP0")]
    [InlineData("Core Temp")]
    public void CpuTempSource_UnknownNameSetting_TempNull_PowerUnaffected(string setting)
    {
        var source = TelemetryCatalogue.ResolveCpuTempSource(setting);
        Assert.Null(source);
        var (temp, power) = ResolveThroughEngine(null, 54.0);
        Assert.Null(temp.Value);
        Assert.NotEqual(TelemetryStatus.Ok, temp.Status);
        Assert.Equal(54.0, power.Value);
    }
}
