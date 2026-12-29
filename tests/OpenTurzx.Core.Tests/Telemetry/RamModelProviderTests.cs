// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S24 RAM header design step 1 (RED), docs/specs/S24-model-name-source.md.
// Under test: RamModelProvider(IMemoryModuleInfo) serves key "ram.model" = RamModelText.Format(TotalGb, SmbiosType, SpeedsMts).
// The memory seam is read once (cached) across repeated reads.
public sealed class RamModelProviderTests
{
    private sealed class FakeMemoryModuleInfo : IMemoryModuleInfo
    {
        private int _totalGbReads;

        public int TotalGbReads => _totalGbReads;
        public double? TotalGb
        {
            get
            {
                _totalGbReads++;
                return 31.8;
            }
        }
        public int? SmbiosType => 34;
        public IReadOnlyList<int> SpeedsMts { get; } = new[] { 6000, 6000 };
    }

    [Fact]
    public void Read_RamModel_ReturnsFormattedHeader()
    {
        var info = new FakeMemoryModuleInfo();
        var provider = new RamModelProvider(info);

        var value = provider.Read("ram.model", string.Empty);

        Assert.Equal("32G DDR5 6000", value);
    }

    [Fact]
    public void Read_RamModelRepeated_ReadsMemorySeamOnce()
    {
        var info = new FakeMemoryModuleInfo();
        var provider = new RamModelProvider(info);

        var first = provider.Read("ram.model", string.Empty);
        var second = provider.Read("ram.model", string.Empty);
        var third = provider.Read("ram.model", string.Empty);

        Assert.Equal("32G DDR5 6000", first);
        Assert.Equal("32G DDR5 6000", second);
        Assert.Equal("32G DDR5 6000", third);
        Assert.Equal(1, info.TotalGbReads);
    }

    private sealed class FakeModuleListInfo : IMemoryModuleInfo
    {
        public FakeModuleListInfo(IReadOnlyList<RamModule> modules) => Modules = modules;
        public double? TotalGb => 32.0;
        public int? SmbiosType => 34;
        public IReadOnlyList<int> SpeedsMts { get; } = new[] { 6000, 5600 };
        public IReadOnlyList<RamModule> Modules { get; }
    }

    // S24 hover tooltip data (RED): ram.modules = RamModuleLines.Lines joined with "\n"; null when no modules.
    [Fact]
    public void Read_RamModules_TwoGroups_ReturnsLinesJoinedByNewline()
    {
        var modules = new[]
        {
            new RamModule("Kingston", 16, 34, 6000),
            new RamModule("Corsair", 16, 34, 5600),
        };
        var provider = new RamModelProvider(new FakeModuleListInfo(modules));

        var lines = RamModuleLines.Lines(modules);
        Assert.Equal(2, lines.Count);
        Assert.Equal(string.Join("\n", lines), provider.Read("ram.modules", string.Empty));
    }

    [Fact]
    public void Read_RamModules_NoModules_ReturnsNull()
    {
        var provider = new RamModelProvider(new FakeModuleListInfo(Array.Empty<RamModule>()));

        Assert.Null(provider.Read("ram.modules", string.Empty));
    }

    // S25 RED: ram.parts = distinct non-null PartNumbers in module order, joined with newline; null when none.
    [Fact]
    public void Read_RamParts_DistinctNonNullInModuleOrder_JoinedByNewline()
    {
        var modules = new[]
        {
            new RamModule("Kingston", 16, 34, 6000, "F5-6000J3636F16G"),
            new RamModule("Kingston", 16, 34, 6000, null),
            new RamModule("Corsair", 16, 34, 5600, "CMK32GX5M2"),
            new RamModule("Kingston", 16, 34, 6000, "F5-6000J3636F16G"),
        };
        var provider = new RamModelProvider(new FakeModuleListInfo(modules));

        Assert.Equal("F5-6000J3636F16G\nCMK32GX5M2", provider.Read("ram.parts", string.Empty));
    }

    [Fact]
    public void Read_RamParts_NoPartNumbers_ReturnsNull()
    {
        var modules = new[]
        {
            new RamModule("Kingston", 16, 34, 6000, null),
            new RamModule("Corsair", 16, 34, 5600),
        };
        var provider = new RamModelProvider(new FakeModuleListInfo(modules));

        Assert.Null(provider.Read("ram.parts", string.Empty));
    }

    [Fact]
    public void Read_RamParts_NoModules_ReturnsNull()
    {
        var provider = new RamModelProvider(new FakeModuleListInfo(Array.Empty<RamModule>()));

        Assert.Null(provider.Read("ram.parts", string.Empty));
    }

    [Fact]
    public void Keys_ListRamParts()
    {
        var provider = new RamModelProvider(new FakeModuleListInfo(Array.Empty<RamModule>()));

        Assert.Contains(provider.Keys, k => k.Key == "ram.parts");
    }
}
