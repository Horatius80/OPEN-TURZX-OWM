// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 4 startup, GetStatus null-not-ready (RED). PDH seams report not-ready before the second sample.
public sealed class NotReadyTests
{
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

    private sealed class ToggleCores : ICpuCores
    {
        public ToggleCores(bool ready, params double[] load) { IsReady = ready; LoadPercent = load; }
        public bool IsReady { get; set; }
        public IReadOnlyList<double> LoadPercent { get; set; }
    }

    private sealed class ToggleDisk : IPhysicalDisk
    {
        public ToggleDisk(bool ready, double activity) { IsReady = ready; ActivityPercent = activity; }
        public string HardwareId => "PhysicalDisk0";
        public double? TemperatureC => null;
        public double? ActivityPercent { get; set; }
        public bool IsReady { get; set; }
    }

    private static TelemetryEngine Engine(ITimeSource time, params ITelemetryProvider[] providers)
        => new(time, new ImmediateScheduler(), providers);

    private static void Demand(TelemetryEngine engine, string key, string sub)
        => engine.SetDemand(new[] { new TelemetryBinding(key, sub) });

    // Tick once at the current clock value, then advance the clock by ms.
    private static void TickAndAdvance(TelemetryEngine engine, FakeClock clock, long ms)
    {
        engine.Tick();
        clock.Advance(ms);
    }

    // Not ready: cpu.load core:0 must be null with status null-not-ready, never the placeholder 0.
    [Fact]
    public void CpuCore_NotReady_IsNullNotReady_NotZero()
    {
        var clock = new FakeClock();
        var cores = new ToggleCores(ready: false, 0.0, 0.0, 0.0, 0.0);
        var engine = Engine(clock, new CpuCoreProvider(cores));
        Demand(engine, "cpu.load", "core:0");

        TickAndAdvance(engine, clock, 250);
        var reading = engine.Get("cpu.load", "core:0");

        Assert.Null(reading.Value);
        Assert.Equal(TelemetryStatus.NullNotReady, reading.Status);
    }

    // Becomes ready after the second PDH sample: cpu.load core:0 is Ok with the real value.
    [Fact]
    public void CpuCore_BecomesReady_ThenOkWithValue()
    {
        var clock = new FakeClock();
        var cores = new ToggleCores(ready: false, 0.0, 0.0, 0.0, 0.0);
        var engine = Engine(clock, new CpuCoreProvider(cores));
        Demand(engine, "cpu.load", "core:0");
        TickAndAdvance(engine, clock, 250);
        Assert.Equal(TelemetryStatus.NullNotReady, engine.Get("cpu.load", "core:0").Status);

        cores.IsReady = true;
        cores.LoadPercent = new[] { 12.5, 0.0, 0.0, 0.0 };
        TickAndAdvance(engine, clock, 1000);
        var reading = engine.Get("cpu.load", "core:0");

        Assert.Equal(12.5, (double?)reading.Value);
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
    }

    // Not ready: disk.activity disk 1 must be null with status null-not-ready, never 0.
    [Fact]
    public void PhysicalDisk_NotReady_IsNullNotReady_NotZero()
    {
        var clock = new FakeClock();
        var disks = new List<IPhysicalDisk> { new ToggleDisk(ready: false, activity: 0.0) };
        var engine = Engine(clock, new PhysicalDiskProvider(disks));
        Demand(engine, "disk.activity", "1");

        TickAndAdvance(engine, clock, 250);
        var reading = engine.Get("disk.activity", "1");

        Assert.Null(reading.Value);
        Assert.Equal(TelemetryStatus.NullNotReady, reading.Status);
    }

    // Becomes ready: disk.activity disk 1 is Ok with the real value.
    [Fact]
    public void PhysicalDisk_BecomesReady_ThenOkWithValue()
    {
        var clock = new FakeClock();
        var disk = new ToggleDisk(ready: false, activity: 0.0);
        var engine = Engine(clock, new PhysicalDiskProvider(new List<IPhysicalDisk> { disk }));
        Demand(engine, "disk.activity", "1");
        TickAndAdvance(engine, clock, 250);
        Assert.Equal(TelemetryStatus.NullNotReady, engine.Get("disk.activity", "1").Status);

        disk.IsReady = true;
        disk.ActivityPercent = 42.0;
        TickAndAdvance(engine, clock, 1000);
        var reading = engine.Get("disk.activity", "1");

        Assert.Equal(42.0, (double?)reading.Value);
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
    }

    // Real PDH seam: before the second sample IsReady is false, and reading does not throw.
    [Fact]
    public void PdhCpuCores_IsNotReadyRightAfterConstruction_NoThrow()
    {
        using var pdh = new PdhCpuCores();
        ICpuCores cores = pdh;

        Assert.False(cores.IsReady);
        Assert.Equal(Environment.ProcessorCount, cores.LoadPercent.Count);
    }
}
