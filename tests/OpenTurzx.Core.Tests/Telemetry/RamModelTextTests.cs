// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S24 RAM header design step 1: pure formatter under test is
// OpenTurzx.Core.Telemetry.RamModelText.Format(double? totalGb, int? smbiosType, IReadOnlyList<int>? speedsMts) -> string?.
// Rules: "<n>G" (n = rounded totalGb, null -> null); type map 24 DDR3, 26 DDR4, 30 LPDDR4, 34 DDR5, 35 LPDDR5,
// other/0/null -> omitted; speed = min of positive speeds, none -> omitted; joined by single spaces.
public sealed class RamModelTextTests
{
    [Theory]
    [MemberData(nameof(Cases))]
    public void Format_ReturnsExpectedHeader(double? totalGb, int? smbiosType, int[]? speeds, string? expected)
    {
        var actual = RamModelText.Format(totalGb, smbiosType, speeds);

        Assert.Equal(expected, actual);
    }

    public static TheoryData<double?, int?, int[]?, string?> Cases => new()
    {
        { 31.8, 34, new[] { 6000, 6000 }, "32G DDR5 6000" },
        { 16.0, 26, new[] { 3200, 2933 }, "16G DDR4 2933" },
        { 32.0, 0, new[] { 4800 }, "32G 4800" },
        { 32.0, 34, null, "32G DDR5" },
        { 32.0, null, Array.Empty<int>(), "32G" },
        { null, 34, new[] { 6000 }, null },
        { 8.0, 24, new[] { 1600 }, "8G DDR3 1600" },
    };

    [Fact]
    public void Format_NullTotal_ReturnsNull()
    {
        var actual = RamModelText.Format(null, 34, new[] { 6000 });

        Assert.Null(actual);
    }

    [Fact]
    public void Format_RoundsTotalToNearestGb_WhenFractional()
    {
        var actual = RamModelText.Format(31.8, null, null);

        Assert.NotNull(actual);
        Assert.Equal("32G", actual);
    }
}
