// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S24 RAM details popup (RED): module grouping, line format and JEDEC maker mapping. Pure Core, headless.
public sealed class RamModuleLinesTests
{
    [Fact]
    public void TwoIdenticalSticks_GroupIntoSingleLine()
    {
        var modules = new List<RamModule>
        {
            new("G.SKILL", 16, 34, 6000),
            new("G.SKILL", 16, 34, 6000),
        };

        var lines = RamModuleLines.Lines(modules);

        Assert.Equal(new[] { "2× G.SKILL 16 GiB DDR5 6000" }, lines);
    }

    [Fact]
    public void MixedSticks_ProduceOneLinePerGroupInFirstAppearanceOrder()
    {
        var modules = new List<RamModule>
        {
            new("G.SKILL", 16, 34, 6000),
            new("Corsair", 8, 34, 5600),
            new("G.SKILL", 16, 34, 6000),
            new("Corsair", 8, 34, 5600),
        };

        var lines = RamModuleLines.Lines(modules);

        Assert.Equal(new[] { "2× G.SKILL 16 GiB DDR5 6000", "2× Corsair 8 GiB DDR5 5600" }, lines);
    }

    [Fact]
    public void UnknownMaker_OmitsMakerPart()
    {
        var modules = new List<RamModule> { new(null, 8, 26, 3200) };

        var lines = RamModuleLines.Lines(modules);

        Assert.Equal(new[] { "1× 8 GiB DDR4 3200" }, lines);
    }

    [Theory]
    [InlineData("04CD", "G.SKILL")]
    [InlineData("04CD00000000", "G.SKILL")]
    [InlineData("0x04cd", "G.SKILL")]
    [InlineData("029E", "Corsair")]
    [InlineData("0198", "Kingston")]
    [InlineData("00CE", "Samsung")]
    [InlineData("80AD", "SK hynix")]
    [InlineData("802C", "Micron")]
    [InlineData("859B", "Crucial")]
    [InlineData("04EF", "TeamGroup")]
    [InlineData("04CB", "ADATA")]
    [InlineData("8502", "Patriot")]
    public void JedecMakerCode_MapsToName(string raw, string expected)
    {
        Assert.Equal(expected, RamModuleLines.MakerName(raw));
    }

    [Fact]
    public void KnownTextName_PassesThroughTrimmed()
    {
        Assert.Equal("G Skill Intl", RamModuleLines.MakerName("  G Skill Intl  "));
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("Undefined")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownEmptyOrUndefined_MapsToNull(string? raw)
    {
        Assert.Null(RamModuleLines.MakerName(raw));
    }

    // S24 Brief B impl (RED): rated speed (from part number) above running speed appends neutral token " {rated:N}".
    [Fact]
    public void RatedAboveRunning_AppendsRatedToken()
    {
        var modules = new List<RamModule>
        {
            new("G.SKILL", 16, 34, 3600, "F5-6000J3636F16G"),
            new("G.SKILL", 16, 34, 3600, "F5-6000J3636F16G"),
            new("G.SKILL", 16, 34, 3600, "F5-6000J3636F16G"),
            new("G.SKILL", 16, 34, 3600, "F5-6000J3636F16G"),
        };

        var lines = RamModuleLines.Lines(modules);

        Assert.Equal(new[] { "4× G.SKILL 16 GiB DDR5 3600 {rated:6000}" }, lines);
    }

    [Theory]
    [InlineData("F5-3600J1616G", 3600)]
    [InlineData("F5-3600J1616G", 6000)]
    public void RatedNotAboveRunning_NoToken(string partNumber, int speed)
    {
        var modules = new List<RamModule>
        {
            new("G.SKILL", 16, 34, speed, partNumber),
            new("G.SKILL", 16, 34, speed, partNumber),
            new("G.SKILL", 16, 34, speed, partNumber),
            new("G.SKILL", 16, 34, speed, partNumber),
        };

        var lines = RamModuleLines.Lines(modules);

        Assert.Equal(new[] { $"4× G.SKILL 16 GiB DDR5 {speed}" }, lines);
    }

    [Fact]
    public void UnknownPartNumber_NoToken()
    {
        var modules = new List<RamModule>
        {
            new("G.SKILL", 16, 34, 3600, "UNKNOWN-PN-123"),
            new("G.SKILL", 16, 34, 3600, "UNKNOWN-PN-123"),
            new("G.SKILL", 16, 34, 3600, "UNKNOWN-PN-123"),
            new("G.SKILL", 16, 34, 3600, "UNKNOWN-PN-123"),
        };

        var lines = RamModuleLines.Lines(modules);

        Assert.Equal(new[] { "4× G.SKILL 16 GiB DDR5 3600" }, lines);
    }

    [Fact]
    public void TwoGroupsDifferingOnlyInRated_ProduceTwoLines()
    {
        var modules = new List<RamModule>
        {
            new("G.SKILL", 16, 34, 3600, "F5-6000J3636F16G"),
            new("G.SKILL", 16, 34, 3600, "F5-6000J3636F16G"),
            new("G.SKILL", 16, 34, 3600, "F5-6400J3239G16G"),
            new("G.SKILL", 16, 34, 3600, "F5-6400J3239G16G"),
        };

        var lines = RamModuleLines.Lines(modules);

        Assert.Equal(
            new[] { "2× G.SKILL 16 GiB DDR5 3600 {rated:6000}", "2× G.SKILL 16 GiB DDR5 3600 {rated:6400}" },
            lines);
    }
}
