// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S29 network rate units (Nemesis decisions 4/5): one Core scale function, bytes = IEC 1024 labels, bits = decimal.
// Input is raw S06 net.up / net.down in KiB/s.
public sealed class S29NetRateTests
{
    private const double Tolerance = 1e-9;

    public static TheoryData<double, NetUnitMode, double, string> ScaleCases => new()
    {
        { 0, NetUnitMode.Bytes, 0, "KiB/s" },
        { 512, NetUnitMode.Bytes, 512, "KiB/s" },
        { 1024, NetUnitMode.Bytes, 1024, "KiB/s" },
        { 1536, NetUnitMode.Bytes, 1.5, "MiB/s" },
        { 2097152, NetUnitMode.Bytes, 2, "GiB/s" },
        { 100, NetUnitMode.Bits, 819.2, "Kb/s" },
        { 122.0703125, NetUnitMode.Bits, 1, "Mb/s" },
        { 122070.3125, NetUnitMode.Bits, 1, "Gb/s" },
        { 100, NetUnitMode.Bits1024, 800, "Kib/s" },
        { 128, NetUnitMode.Bits1024, 1024, "Kib/s" },
        { 256, NetUnitMode.Bits1024, 2, "Mib/s" },
        { 262144, NetUnitMode.Bits1024, 2, "Gib/s" },
        { 100, NetUnitMode.Bytes1000, 102.4, "KB/s" },
        { 976.5625, NetUnitMode.Bytes1000, 1, "MB/s" },
        { 976562.5, NetUnitMode.Bytes1000, 1, "GB/s" },
    };

    [Theory]
    [MemberData(nameof(ScaleCases))]
    public void S29_NetRateScale_ConvertsKibPerSecondToModeUnit(double kib, NetUnitMode mode, double expectedValue, string expectedUnit)
    {
        var (value, unit) = NetRate.Scale(kib, mode);

        Assert.Equal(expectedUnit, unit);
        Assert.True(Math.Abs(value - expectedValue) <= Tolerance, $"value {value} != expected {expectedValue}");
    }

    [Fact]
    public void S29_FormatNetDown_BytesMode_1536KiB_ShowsMiBPerSecond()
    {
        var text = TelemetryFormatter.Format(Row("net.down"), 1536.0, null, NetUnitMode.Bytes);

        Assert.Equal("1.5MiB/s", text);
    }

    [Fact]
    public void S29_FormatNetUp_BitsMode_100KiB_ShowsKbPerSecond()
    {
        var text = TelemetryFormatter.Format(Row("net.up"), 100.0, null, NetUnitMode.Bits);

        Assert.Equal("819.2Kb/s", text);
    }

    [Theory]
    [InlineData(NetUnitMode.Bits1024, "2.0Mib/s")]
    [InlineData(NetUnitMode.Bytes1000, "262.1KB/s")]
    public void S29_FormatNetDown_NewModes_256KiB(NetUnitMode mode, string expected) =>
        Assert.Equal(expected, TelemetryFormatter.Format(Row("net.down"), 256.0, null, mode));

    [Theory]
    [InlineData(NetUnitMode.Bits1024)]
    [InlineData(NetUnitMode.Bytes1000)]
    public void S29_FormatNetDown_ExplicitUnitOverride_IgnoresNewModes(NetUnitMode mode) =>
        Assert.Equal("1536.0KB/s", TelemetryFormatter.Format(Row("net.down"), 1536.0, new TelemetryBindingOverrides(Unit: "KB/s"), mode));

    [Fact]
    public void S29_FormatNetDown_ExplicitUnitOverride_IgnoresNetMode()
    {
        var text = TelemetryFormatter.Format(Row("net.down"), 1536.0,
            new TelemetryBindingOverrides(Unit: "KB/s"), NetUnitMode.Bits);

        Assert.Equal("1536.0KB/s", text);
    }

    private static TelemetryRow Row(string neutralId)
    {
        var row = TelemetryCatalogue.FindByNeutralId(neutralId);
        Assert.NotNull(row);
        return row!;
    }
}
