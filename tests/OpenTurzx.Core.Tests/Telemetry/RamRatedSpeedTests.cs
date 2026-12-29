// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S24 "Rated RAM speed" (docs/specs/S24-model-name-source.md). Under test:
// OpenTurzx.Core.Telemetry.RamRatedSpeed.FromPartNumber(string? pn) -> int?
// Heuristics: G.SKILL ^F\d-(\d{4}); Corsair ^CM\w+?(\d{4})C\d{2}; Kingston Fury ^KF(\d{3})C (x10);
// others -> null; null/blank/garbage -> null. Pure Core, headless.
public sealed class RamRatedSpeedTests
{
    [Theory]
    [InlineData("F5-6000J3038F16G", 6000)]   // G.SKILL Trident Z5 DDR5
    [InlineData("F4-3600C16D-32GTZN", 3600)] // G.SKILL DDR4
    [InlineData("CMK32GX5M2B6000C36", 6000)] // Corsair Vengeance DDR5
    [InlineData("CMH32GX5M2B5600C36", 5600)] // Corsair Vengeance DDR5
    [InlineData("KF560C36-16", 6000)]        // Kingston Fury, x10 rule
    [InlineData("KF548C38-16", 4800)]        // Kingston Fury, x10 rule
    public void FromPartNumber_KnownVendorPattern_ReturnsRatedSpeed(string partNumber, int expected)
    {
        var rated = RamRatedSpeed.FromPartNumber(partNumber);

        Assert.Equal(expected, rated);
    }

    [Theory]
    [InlineData("M425R2GA3BB0-CQKOL")] // Samsung: no rated-speed heuristic
    [InlineData("F5-ABCD")]            // G.SKILL prefix but no 4-digit speed
    public void FromPartNumber_UnknownOrGarbage_ReturnsNull(string partNumber)
    {
        var rated = RamRatedSpeed.FromPartNumber(partNumber);

        Assert.Null(rated);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FromPartNumber_NullOrBlank_ReturnsNull(string? partNumber)
    {
        var rated = RamRatedSpeed.FromPartNumber(partNumber);

        Assert.Null(rated);
    }
}
