// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 5 T06-T12 (RED).
public sealed class TelemetryFormatTests
{
    private static TelemetryRow Row(string neutralId)
    {
        var row = TelemetryCatalogue.FindByNeutralId(neutralId);
        Assert.NotNull(row);
        return row!;
    }

    // T06 default formatting via S03 3.8.
    [Fact]
    public void T06_DefaultFormat_CpuLoadRoundsToWholeNumberWithPercent()
    {
        Assert.Equal("56%", TelemetryFormatter.Format(Row("cpu.load"), 55.5));
    }

    [Fact]
    public void T06_DefaultFormat_CpuVoltageTwoDecimalsWithV()
    {
        Assert.Equal("1.23V", TelemetryFormatter.Format(Row("cpu.voltage"), 1.234));
    }

    [Fact]
    public void T06_DefaultFormat_RamUsedGbOneDecimalWithG()
    {
        Assert.Equal("16.0G", TelemetryFormatter.Format(Row("ram.used.gb"), 15.96));
    }

    [Fact]
    public void T06_DefaultFormat_CpuClockGhzTwoDecimalsWithG()
    {
        Assert.Equal("4.46G", TelemetryFormatter.Format(Row("cpu.clock.ghz"), 4.4567));
    }

    // T07 binding decimals and unit override catalogue defaults.
    [Fact]
    public void T07_BindingDecimals_OverrideCatalogueDecimals()
    {
        Assert.Equal("55.6%", TelemetryFormatter.Format(Row("cpu.load"), 55.56,
            new TelemetryBindingOverrides(Decimals: 1)));
    }

    [Fact]
    public void T07_BindingUnit_OverridesCatalogueUnit()
    {
        Assert.Equal("56pct", TelemetryFormatter.Format(Row("cpu.load"), 55.5,
            new TelemetryBindingOverrides(Unit: "pct")));
    }

    [Fact]
    public void T07_EmptyUnit_ShowsNumberOnly()
    {
        Assert.Equal("56", TelemetryFormatter.Format(Row("cpu.load"), 55.5,
            new TelemetryBindingOverrides(Unit: "")));
    }

    [Fact]
    public void T07_ShowUnitFalse_ShowsNumberOnly()
    {
        Assert.Equal("56", TelemetryFormatter.Format(Row("cpu.load"), 55.5,
            new TelemetryBindingOverrides(ShowUnit: false)));
    }

    // T08 Fahrenheit: only cpu.temp, gpu.temp, disk.temp.
    [Fact]
    public void T08_Fahrenheit_CpuTemp60CIs140WithDegreeF()
    {
        Assert.Equal("140°F", TelemetryFormatter.Format(Row("cpu.temp"), 60.0,
            new TelemetryBindingOverrides(Fahrenheit: true)));
    }

    [Fact]
    public void T08_Fahrenheit_CpuTemp36Point6TruncatesTo96()
    {
        Assert.Equal("96", TelemetryFormatter.Format(Row("cpu.temp"), 36.6,
            new TelemetryBindingOverrides(Fahrenheit: true, ShowUnit: false)));
    }

    [Theory]
    [InlineData(45.9, "113")]
    [InlineData(-5.7, "23")]
    public void T08_Fahrenheit_TruncatesCelsiusTowardZeroBeforeConverting(double celsius, string expected)
    {
        Assert.Equal(expected, TelemetryFormatter.Format(Row("cpu.temp"), celsius,
            new TelemetryBindingOverrides(Fahrenheit: true, ShowUnit: false)));
    }

    [Fact]
    public void T08_Fahrenheit_AppliesToGpuTempAndDiskTemp()
    {
        Assert.Equal("140", TelemetryFormatter.Format(Row("gpu.temp"), 60.0,
            new TelemetryBindingOverrides(Fahrenheit: true, ShowUnit: false)));
        Assert.Equal("140", TelemetryFormatter.Format(Row("disk.temp"), 60.0,
            new TelemetryBindingOverrides(Fahrenheit: true, ShowUnit: false)));
    }

    [Fact]
    public void T08_Fahrenheit_IgnoredForCpuLoad()
    {
        Assert.Equal("56", TelemetryFormatter.Format(Row("cpu.load"), 55.5,
            new TelemetryBindingOverrides(Fahrenheit: true, ShowUnit: false)));
    }

    [Fact]
    public void T08_FahrenheitTransform_ConvertsBeforeRounding()
    {
        Assert.Equal(140.0, TelemetryTransforms.Fahrenheit(60.0), 6);
        Assert.Equal(97.88, TelemetryTransforms.Fahrenheit(36.6), 6);
    }

    // T09 net unit switch (default unit only).
    [Fact]
    public void T09_NetRate_1023KbStaysInKb()
    {
        Assert.Equal("1023.0KiB/s", TelemetryFormatter.Format(Row("net.up"), 1023.0));
    }

    [Fact]
    public void T09_NetRate_1024KbStaysInKb()
    {
        Assert.Equal("1024.0KiB/s", TelemetryFormatter.Format(Row("net.up"), 1024.0));
    }

    [Fact]
    public void T09_NetRate_1536KbSwitchesToMbPerSecond()
    {
        Assert.Equal("1.5MiB/s", TelemetryFormatter.Format(Row("net.down"), 1536.0));
    }

    [Fact]
    public void T09_NetRate_ExplicitUnitDisablesSwitch()
    {
        Assert.Equal("1536.0KB/s", TelemetryFormatter.Format(Row("net.down"), 1536.0,
            new TelemetryBindingOverrides(Unit: "KB/s")));
    }

    // T10 net floor: 0.03 KB/s with traffic > 0 -> 0.1; zero traffic -> 0.0.
    [Fact]
    public void T10_NetFloor_NonZeroTrafficRoundingToZeroFloorsToPointOne()
    {
        var rate = TelemetryTransforms.NetRateKbps(0, 31, 1.0);
        Assert.NotNull(rate);
        Assert.Equal(31.0 / 1024.0, rate!.Value, 6);
        Assert.Equal(0.1, TelemetryTransforms.ApplyNetFloor(rate.Value, 31), 6);
    }

    [Fact]
    public void T10_NetFloor_ZeroTrafficStaysZero()
    {
        Assert.Equal(0.0, TelemetryTransforms.ApplyNetFloor(0.0, 0), 6);
    }

    // T11 net counter reset: decrease -> that sample null, next recomputed from new base.
    [Fact]
    public void T11_NetCounterDecrease_ReturnsNull()
    {
        Assert.Null(TelemetryTransforms.NetRateKbps(5000, 100, 1.0));
    }

    [Fact]
    public void T11_NetCounterAfterReset_RecomputesFromNewBase()
    {
        var rate = TelemetryTransforms.NetRateKbps(100, 2148, 1.0);
        Assert.NotNull(rate);
        Assert.Equal(2.0, rate!.Value, 6);
    }

    // T12 clamp and temperature range.
    [Fact]
    public void T12_Clamp_PercentAbove100ClampsTo100()
    {
        Assert.Equal(100.0, TelemetryTransforms.Clamp(130.0, 0.0, 100.0), 6);
    }

    [Fact]
    public void T12_Clamp_NegativePercentClampsTo0()
    {
        Assert.Equal(0.0, TelemetryTransforms.Clamp(-4.0, 0.0, 100.0), 6);
    }

    [Fact]
    public void T12_Temperature400IsNull()
    {
        Assert.Null(TelemetryTransforms.ValidTemperature(400.0, -50.0, 150.0));
    }

    [Fact]
    public void T12_DiskTemperatureBelowMinIsNull()
    {
        Assert.Null(TelemetryTransforms.ValidTemperature(-30.0, -20.0, 150.0));
    }

    [Fact]
    public void T12_InRangeTemperatureIsKept()
    {
        Assert.Equal(60.0, TelemetryTransforms.ValidTemperature(60.0, -50.0, 150.0)!.Value, 6);
    }
}
