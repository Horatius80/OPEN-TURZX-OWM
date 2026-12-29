// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S25 RED: real Windows disk.info (IDiskVolumes) and net.adapters (INetAdapters) seam smoke on THIS PC.
// Expected compile-RED: WindowsDiskVolumes and WindowsNetAdapters do not exist yet.
// Read-only, no window, no input, headless.
[Trait("Category", "Hardware")]
public sealed class WindowsDiskNetSeamSmokeTests
{
    private static string NormalizeLetter(string letter) => letter.TrimEnd(':', '\\').Trim().ToUpperInvariant();

    [Fact]
    public void DiskVolumes_ContainsSystemVolume_WithPlausibleTotalBusAndModel()
    {
        IDiskVolumes source = new WindowsDiskVolumes();

        IReadOnlyList<IDiskVolume> volumes = source.Volumes;

        Assert.NotNull(volumes);
        Assert.NotEmpty(volumes);
        IDiskVolume? c = volumes.FirstOrDefault(v => NormalizeLetter(v.Letter) == "C");
        Assert.NotNull(c);
        Assert.True(c!.TotalBytes > 0, $"C: TotalBytes must be > 0, was {c.TotalBytes}");
        Assert.NotEqual(DiskBusType.Unknown, c.Bus);
        Assert.False(string.IsNullOrWhiteSpace(c.Model), "C: Model must be non-empty");
    }

    [Fact]
    public void DiskVolumes_EveryFixedDriveLetter_AppearsExactlyOnce()
    {
        IDiskVolumes source = new WindowsDiskVolumes();
        IReadOnlyList<IDiskVolume> volumes = source.Volumes;
        Assert.NotEmpty(volumes);

        string[] fixedLetters = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed)
            .Select(d => NormalizeLetter(d.Name))
            .ToArray();
        Assert.NotEmpty(fixedLetters);

        foreach (string letter in fixedLetters)
        {
            int count = volumes.Count(v => NormalizeLetter(v.Letter) == letter);
            Assert.True(count == 1, $"Fixed drive {letter}: expected exactly 1 volume entry, found {count}");
        }
    }

    [Fact]
    public void NetAdapters_HasAtLeastOneUpNonLoopbackAdapterWithSpeedAndDescription()
    {
        INetAdapters source = new WindowsNetAdapters();

        IReadOnlyList<INetAdapter> adapters = source.Adapters;

        Assert.NotNull(adapters);
        Assert.NotEmpty(adapters);
        INetAdapter? up = adapters.FirstOrDefault(a => a.IsUp && !a.IsLoopback && a.SpeedBps > 0
                                                       && !string.IsNullOrWhiteSpace(a.Description));
        Assert.NotNull(up);
    }

    [Fact]
    public void NetAdapters_LoopbackAdapter_IsFlaggedIsLoopback()
    {
        INetAdapters source = new WindowsNetAdapters();
        IReadOnlyList<INetAdapter> adapters = source.Adapters;
        Assert.NotEmpty(adapters);

        INetAdapter[] loopbackByName = adapters
            .Where(a => a.Name.IndexOf("Loopback", StringComparison.OrdinalIgnoreCase) >= 0)
            .ToArray();
        Assert.NotEmpty(loopbackByName);
        Assert.All(loopbackByName, a => Assert.True(a.IsLoopback,
            $"Adapter '{a.Name}' looks like loopback but IsLoopback is false"));
        Assert.True(adapters.Any(a => a.IsLoopback), "No adapter flagged IsLoopback on this PC");
    }
}
