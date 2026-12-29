// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.Shell;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S24 rule 4 (RED). Seam: internal static SettingsModelNames.AutoName(get, shortNames, controlId) in the App composer.
// Expected to fail to compile until the dev adds the helper (missing API).
public sealed class S24ModelNameAutoTests
{
    private const string RawCpu = "AMD Ryzen 9 9950X 16-Core Processor";

    [Fact]
    public void S24_Rule4_AutoName_ShortNamesOn_ReturnsResolverShortenedName()
    {
        var expected = ModelNameResolver.Resolve(RawCpu, null, true);
        Assert.NotNull(expected);
        Assert.NotEqual(RawCpu, expected);

        var actual = SettingsModelNames.AutoName(k => k == "cpu.model.full" ? RawCpu : null, true, "Set.Model.Cpu");

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void S24_Rule4_AutoName_ShortNamesOff_ReturnsRawName()
    {
        var actual = SettingsModelNames.AutoName(k => k == "cpu.model.full" ? RawCpu : null, false, "Set.Model.Cpu");

        Assert.Equal(RawCpu, actual);
    }

    // UD:28: the RAM auto name is never shortened.
    [Fact]
    public void S24_Rule4_AutoName_Ram_ShortNamesOn_ReturnsUnshortenedName()
    {
        const string rawRam = "Kingston(R) 16G DDR4 3200";
        Assert.NotEqual(rawRam, ModelNameResolver.Resolve(rawRam, null, true));

        var actual = SettingsModelNames.AutoName(k => k == "ram.model.full" ? rawRam : null, true, "Set.Model.Ram");

        Assert.Equal(rawRam, actual);
    }
}
