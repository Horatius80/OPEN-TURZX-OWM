// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 3.1 P-PDH batch 2 (RED). Real PDH smoke on this PC (no throw, values in range, two collections 500 ms apart),
// plus cpu.clock provider over a fake seam. Headless, no admin, no window, no input.
public sealed class PdhSeamSmokeTests
{
    private sealed class FakeClock : IPdhCpuClock
    {
        public double? MeanMhz { get; set; }
    }

    // \Processor Information(*)\% Processor Utility: count == Environment.ProcessorCount, each 0..100 after two collections.
    [Fact]
    public void PdhCpuCores_CountMatchesProcessorCountAndValuesInRange()
    {
        using var cores = new PdhCpuCores();
        var first = cores.LoadPercent;
        Thread.Sleep(500);
        var second = cores.LoadPercent;

        Assert.Equal(Environment.ProcessorCount, first.Count);
        Assert.Equal(Environment.ProcessorCount, second.Count);
        Assert.All(second, v => Assert.InRange(v, 0.0, 100.0));
    }

    // \PhysicalDisk(*)\% Disk Time clamp 0..100: at least one disk, each activity value non-null and in range.
    [Fact]
    public void PdhPhysicalDisk_AtLeastOneDiskWithActivityInRange()
    {
        using var disks = new PdhPhysicalDisk();
        _ = disks.Disks;
        Thread.Sleep(500);
        IReadOnlyList<IPhysicalDisk> list = disks.Disks;

        Assert.NotEmpty(list);
        Assert.All(list, d =>
        {
            Assert.NotNull(d.ActivityPercent);
            Assert.InRange(d.ActivityPercent!.Value, 0.0, 100.0);
        });
    }

    // Mean of % Processor Performance x Processor Frequency: no throw; MHz in range when a value is present.
    [Fact]
    public void PdhCpuClock_MeanMhzInRangeWhenPresent()
    {
        using var clock = new PdhCpuClock();
        double? mhz = clock.MeanMhz;

        if (mhz is double v) Assert.InRange(v, 100.0, 10000.0);
        else Assert.Null(mhz);
    }

    // \Thermal Zone Information(*)\Temperature (Kelvin -> Celsius), highest zone: no throw; range when present.
    [Fact]
    public void PdhThermalZone_HighestCelsiusInRangeWhenPresent()
    {
        using var zone = new PdhThermalZone();
        double? c = zone.HighestCelsius;

        if (c is double v) Assert.InRange(v, -50.0, 150.0);
        else Assert.Null(c);
    }

    // cpu.clock provider serves the seam mean MHz unchanged (sub is empty).
    [Fact]
    public void CpuClockProvider_ReturnsSeamMeanMhz()
    {
        var provider = new CpuClockProvider(new FakeClock { MeanMhz = 3200.0 });

        Assert.Equal(3200.0, Assert.IsType<double>(provider.Read("cpu.clock", "")));
    }

    // cpu.clock provider returns null when the seam has no value.
    [Fact]
    public void CpuClockProvider_NullWhenSeamNull()
    {
        var provider = new CpuClockProvider(new FakeClock { MeanMhz = null });

        Assert.Null(provider.Read("cpu.clock", ""));
    }

    // Lifecycle: two instances constructed, read, disposed (twice is a no-op); no leak or throw.
    [Fact]
    public void PdhCpuCores_ConstructTwiceReadDisposeNoThrow()
    {
        var a = new PdhCpuCores();
        var b = new PdhCpuCores();
        Assert.Equal(Environment.ProcessorCount, a.LoadPercent.Count);
        Assert.Equal(Environment.ProcessorCount, b.LoadPercent.Count);

        a.Dispose();
        b.Dispose();
        a.Dispose();
    }

    [Fact]
    public void PdhCpuCores_TotalUsage_NoThrowAndInRange()
    {
        using var c = new PdhCpuCores();
        ICpuUsageTotal u = c;
        Assert.False(u.IsUsageReady);
        double? v = u.TotalProcessorTimePercent;
        Assert.True(v is null || (v >= 0 && v <= 100));
    }

    [Fact]
    public void PdhPhysicalDisk_ConstructTwiceReadDisposeNoThrow()
    {
        var a = new PdhPhysicalDisk();
        var b = new PdhPhysicalDisk();
        Assert.NotEmpty(a.Disks);
        Assert.NotEmpty(b.Disks);

        a.Dispose();
        b.Dispose();
        a.Dispose();
    }

    [Fact]
    public void PdhCpuClock_ConstructTwiceReadDisposeNoThrow()
    {
        var a = new PdhCpuClock();
        var b = new PdhCpuClock();
        Assert.True(a.MeanMhz is null || a.MeanMhz > 0);
        Assert.True(b.MeanMhz is null || b.MeanMhz > 0);

        a.Dispose();
        b.Dispose();
        a.Dispose();
    }

    [Fact]
    public void PdhThermalZone_ConstructTwiceReadDisposeNoThrow()
    {
        var a = new PdhThermalZone();
        var b = new PdhThermalZone();
        Assert.True(a.HighestCelsius is null || a.HighestCelsius > -50.0);
        Assert.True(b.HighestCelsius is null || b.HighestCelsius > -50.0);

        a.Dispose();
        b.Dispose();
        a.Dispose();
    }
}
