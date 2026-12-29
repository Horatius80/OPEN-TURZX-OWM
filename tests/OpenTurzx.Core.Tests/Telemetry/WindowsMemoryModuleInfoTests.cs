// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.Linq;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S24 Step 1 RAM reader (RED). Real Windows SMBIOS seam smoke on this PC (no throw, plausible values), headless.
public sealed class WindowsMemoryModuleInfoTests
{
    [Fact]
    public void Modules_NonEmpty_EachHasPositiveCapacityAndSmbiosType()
    {
        var info = new WindowsMemoryModuleInfo();

        var modules = info.Modules;

        Assert.NotEmpty(modules);
        Assert.All(modules, m => Assert.True(m.CapacityGb > 0, $"CapacityGb {m.CapacityGb}"));
        Assert.All(modules, m => Assert.NotNull(m.SmbiosType));
    }

    [Fact]
    public void Modules_CapacitySumWithinOneGbOfTotalGb()
    {
        var info = new WindowsMemoryModuleInfo();

        Assert.True(info.TotalGb.HasValue, "TotalGb unknown");
        double sum = info.Modules.Sum(m => m.CapacityGb);

        Assert.True(Math.Abs(sum - info.TotalGb!.Value) <= 1.0,
            $"sum {sum} GB vs TotalGb {info.TotalGb} GB");
    }

    [Fact]
    public void SpeedsMts_NonEmptyAndAllPositive()
    {
        var info = new WindowsMemoryModuleInfo();

        var speeds = info.SpeedsMts;

        Assert.NotEmpty(speeds);
        Assert.All(speeds, s => Assert.True(s > 0, $"speed {s} MT/s"));
    }

    [Fact]
    public void RamModelProvider_ReadsRamModelStartingWithRoundedTotalGb()
    {
        var info = new WindowsMemoryModuleInfo();
        Assert.True(info.TotalGb.HasValue, "TotalGb unknown");
        string expectedPrefix =
            Math.Round(info.TotalGb!.Value, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) + "G";

        var provider = new RamModelProvider(new WindowsMemoryModuleInfo());
        object? value = provider.Read("ram.model", "");

        string text = Assert.IsType<string>(value);
        Assert.StartsWith(expectedPrefix, text, StringComparison.Ordinal);
    }
}
