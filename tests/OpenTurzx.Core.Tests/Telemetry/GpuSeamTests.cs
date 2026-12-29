// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 2.2, 4 GPU seams (RED). Pure PDH aggregation, LUID matching, gpu.model normalisation,
// and a real DXGI+PDH adapter smoke on this PC. Headless, no admin, no window, no input.
public sealed class GpuSeamTests
{
    private const string LuidA = "0x00000000_0x0000C2A1";
    private const string LuidB = "0x00000000_0x0000D000";

    private static (string, double) Eng(string luid, int pid, int eng, string type, double v) =>
        ($"pid_{pid}_luid_{luid}_phys_0_eng_{eng}_engtype_{type}", v);

    public static IEnumerable<object[]> AggregationTable()
    {
        // 3D: 30 + 25 = 55; Copy 40; VideoDecode 10 -> max over types = 55.
        yield return new object[]
        {
            new[]
            {
                Eng("0x00000000_0x0000C2A1", 1234, 0, "3D", 30),
                Eng("0x00000000_0x0000C2A1", 2000, 1, "3D", 25),
                Eng("0x00000000_0x0000C2A1", 1234, 2, "Copy", 40),
                Eng("0x00000000_0x0000C2A1", 3000, 3, "VideoDecode", 10),
            },
            LuidA, 55.0,
        };
        // 3D: 80 + 60 = 140 -> clamp 100.
        yield return new object[]
        {
            new[]
            {
                Eng("0x00000000_0x0000C2A1", 1, 0, "3D", 80),
                Eng("0x00000000_0x0000C2A1", 2, 1, "3D", 60),
            },
            LuidA, 100.0,
        };
        // Single 3D engine at exactly 100 stays 100.
        yield return new object[]
        {
            new[] { Eng("0x00000000_0x0000C2A1", 1, 0, "3D", 100) },
            LuidA, 100.0,
        };
        // Copy 45 + Compute 35 are separate types -> max 45, not 80.
        yield return new object[]
        {
            new[]
            {
                Eng("0x00000000_0x0000C2A1", 1, 0, "Copy", 45),
                Eng("0x00000000_0x0000C2A1", 1, 1, "Compute_0", 35),
            },
            LuidA, 45.0,
        };
        // All zero -> 0 (entry present, not dropped).
        yield return new object[]
        {
            new[] { Eng("0x00000000_0x0000C2A1", 1, 0, "3D", 0) },
            LuidA, 0.0,
        };
    }

    [Theory]
    [MemberData(nameof(AggregationTable))]
    public void LoadByLuid_MaxOverTypesOfSummedPerTypeClampedTo100(
        (string Instance, double Value)[] samples, string luid, double expected)
    {
        var result = GpuEngineAggregator.LoadByLuid(samples);

        Assert.True(result.TryGetValue(luid, out var actual));
        Assert.Equal(expected, actual, 6);
    }

    // Two LUIDs never cross-sum: LuidA 3D = 20; LuidB 3D = 70, Copy = 90 -> LuidB = 90.
    [Fact]
    public void LoadByLuid_TwoAdaptersAreAggregatedIndependently()
    {
        var samples = new[]
        {
            Eng(LuidA, 1, 0, "3D", 20),
            Eng(LuidB, 1, 1, "3D", 70),
            Eng(LuidB, 2, 2, "Copy", 90),
        };

        var result = GpuEngineAggregator.LoadByLuid(samples);

        Assert.Equal(2, result.Count);
        Assert.Equal(20.0, result[LuidA], 6);
        Assert.Equal(90.0, result[LuidB], 6);
    }

    // Instances without a luid_ token are ignored; empty input gives an empty map.
    [Fact]
    public void LoadByLuid_InstancesWithoutLuidAndEmptyInputAreIgnored()
    {
        var noLuid = new[] { ("pid_9_phys_0_eng_0_engtype_3D", 50.0) };

        Assert.Empty(GpuEngineAggregator.LoadByLuid(noLuid));
        Assert.Empty(GpuEngineAggregator.LoadByLuid(Array.Empty<(string, double)>()));
    }

    // PDH instance LUID -> canonical form, case-insensitive hex.
    [Fact]
    public void FromInstanceName_ExtractsCanonicalLuid()
    {
        var name = "pid_1234_luid_0x00000000_0x0000C2A1_phys_0_eng_0_engtype_3D";

        Assert.Equal(LuidA, GpuLuid.FromInstanceName(name));
    }

    [Fact]
    public void FromInstanceName_LowerCaseHexMatchesSameCanonicalLuid()
    {
        var name = "pid_77_luid_0x00000000_0x0000c2a1_phys_1_eng_4_engtype_Copy";

        Assert.Equal(LuidA, GpuLuid.FromInstanceName(name));
    }

    [Fact]
    public void FromInstanceName_NoLuidToken_ReturnsNull()
    {
        Assert.Null(GpuLuid.FromInstanceName("pid_1234_phys_0_eng_0_engtype_3D"));
        Assert.Null(GpuLuid.FromInstanceName("pid_1_luid_zzz_phys_0"));
    }

    // DXGI LUID (HighPart int, LowPart uint) matches the PDH instance LUID, including sign-extended high part.
    [Fact]
    public void Format_DxgiLuidMatchesPdhInstanceLuid()
    {
        var pdh = GpuLuid.FromInstanceName("pid_5_luid_0x00000000_0x0000C2A1_phys_0_eng_0_engtype_3D");

        Assert.Equal(LuidA, GpuLuid.Format(0, 0xC2A1u));
        Assert.Equal(pdh, GpuLuid.Format(0, 0xC2A1u));
        Assert.Equal("0xFFFFFFFF_0xFFFFFFFF", GpuLuid.Format(-1, 0xFFFFFFFFu));
    }

    // Integration of the two pure helpers: DXGI LUID looks up its PDH load.
    [Fact]
    public void Aggregated_LoadIsReachableByDxgiLuid()
    {
        var byLuid = GpuEngineAggregator.LoadByLuid(new[]
        {
            Eng(LuidA, 1, 0, "3D", 30),
            Eng(LuidA, 2, 1, "3D", 25),
        });

        Assert.True(byLuid.TryGetValue(GpuLuid.Format(0, 0xC2A1u), out var load));
        Assert.Equal(55.0, load, 6);
    }

    // gpu.model: brand words kept, interior runs collapsed, trimmed.
    [Theory]
    [InlineData("GeForce RTX 3080", "GeForce RTX 3080")]
    [InlineData("  GeForce   GTX 1660  Ti ", "GeForce GTX 1660 Ti")]
    [InlineData("Radeon RX 6700 XT", "Radeon RX 6700 XT")]
    [InlineData("Intel(R) UHD Graphics 770", "Intel(R) UHD Graphics 770")]
    public void GpuModelName_NormalizesBrandWordAndSpaces(string raw, string expected)
    {
        Assert.Equal(expected, GpuModelName.Normalize(raw));
    }

    [Fact]
    public void GpuModelName_NullOrWhitespaceReturnsNull()
    {
        Assert.Null(GpuModelName.Normalize(null));
        Assert.Null(GpuModelName.Normalize("   "));
    }

    // Real seam: no throw, count in a sane range on this PC.
    [Fact]
    public void DxgiPdhGpuAdapters_EnumerationDoesNotThrowAndCountIsSane()
    {
        var list = new DxgiPdhGpuAdapters().Adapters;

        Assert.NotNull(list);
        Assert.InRange(list.Count, 0, 64);
    }

    // Software / Microsoft Basic Render adapters excluded; every real adapter has a description.
    [Fact]
    public void DxgiPdhGpuAdapters_ExcludesSoftwareAndBasicRender()
    {
        var list = new DxgiPdhGpuAdapters().Adapters;

        Assert.InRange(list.Count, 0, 64);
        Assert.DoesNotContain(list, a => a.Description.Contains("Microsoft Basic Render", StringComparison.OrdinalIgnoreCase));
        Assert.All(list, a => Assert.False(string.IsNullOrWhiteSpace(a.Description)));
    }

    // Dedicated memory: 0 <= used <= total; PDH load null or 0..100.
    [Fact]
    public void DxgiPdhGpuAdapters_ValuesInRange()
    {
        var list = new DxgiPdhGpuAdapters().Adapters;

        Assert.InRange(list.Count, 0, 64);
        Assert.All(list, a => Assert.InRange(a.DedicatedUsedMb, 0L, a.DedicatedTotalMb));
        Assert.All(list, a =>
        {
            if (a.LoadPercent is double v) Assert.InRange(v, 0.0, 100.0);
        });
    }
}
