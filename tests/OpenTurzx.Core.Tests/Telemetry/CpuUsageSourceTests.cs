// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// T245 slice A (RED): telemetry.cpuUsageSource selects the cpu.load source; default = Processor Utility mean.
public sealed class CpuUsageSourceTests
{
    private sealed class PlainCores : ICpuCores
    {
        public IReadOnlyList<double> LoadPercent { get; } = new[] { 10.0, 20.0, 30.0, 40.0 };
        public bool IsReady { get; set; } = true;
    }

    private sealed class UsageCores : ICpuCores, ICpuUsageTotal
    {
        public IReadOnlyList<double> LoadPercent { get; } = new[] { 10.0, 20.0, 30.0, 40.0 };
        public bool IsReady { get; set; } = true;
        public double? TotalProcessorTimePercent { get; set; } = 62.5;
        public bool IsUsageReady { get; set; } = true;
    }

    private static CpuCoreProvider With(ICpuCores c, string? setting) => new(c, _ => setting);

    [Fact]
    public void Usage_Selected_ReadsTotalProcessorTime()
        => Assert.Equal(62.5, With(new UsageCores(), CpuUsageSources.Usage).Read("cpu.load", ""));

    [Fact]
    public void Usage_CaseInsensitive()
        => Assert.Equal(62.5, With(new UsageCores(), "total cpu usage").Read("cpu.load", ""));

    [Fact]
    public void Utility_Selected_ReadsCoreMean()
        => Assert.Equal(25.0, With(new UsageCores(), CpuUsageSources.Utility).Read("cpu.load", ""));

    [Theory]
    [InlineData("auto")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Total CPU Bogus")]
    public void AutoEmptyNullBogus_DefaultToUtility(string? setting)
        => Assert.Equal(25.0, With(new UsageCores(), setting).Read("cpu.load", ""));

    [Fact]
    public void NoSetting_Delegate_Null_StaysUtility()
    {
        Assert.Equal(25.0, new CpuCoreProvider(new UsageCores()).Read("cpu.load", ""));
        Assert.Equal(25.0, new CpuCoreProvider(new UsageCores(), null).Read("cpu.load", ""));
    }

    [Fact]
    public void Usage_CoresWithoutUsageSeam_IsNull_NoFallback()
        => Assert.Null(With(new PlainCores(), CpuUsageSources.Usage).Read("cpu.load", ""));

    [Fact]
    public void Usage_SeamValueNull_IsNull()
        => Assert.Null(With(new UsageCores { TotalProcessorTimePercent = null }, CpuUsageSources.Usage).Read("cpu.load", ""));

    [Fact]
    public void Usage_NotReady_ReturnsNotReady()
    {
        var c = new UsageCores { IsUsageReady = false };
        Assert.Same(TelemetryReadSignal.NotReady, With(c, CpuUsageSources.Usage).Read("cpu.load", ""));
        Assert.Equal(25.0, With(c, CpuUsageSources.Utility).Read("cpu.load", ""));
    }

    [Fact]
    public void Usage_DoesNotAffectCoreSub()
        => Assert.Equal(30.0, With(new UsageCores(), CpuUsageSources.Usage).Read("cpu.load", "core:2"));

    [Fact]
    public void SettingChangedAtRuntime_NextReadFollows()
    {
        string? setting = CpuUsageSources.Usage;
        var p = new CpuCoreProvider(new UsageCores(), _ => setting);
        Assert.Equal(62.5, p.Read("cpu.load", ""));
        setting = CpuUsageSources.Utility;
        Assert.Equal(25.0, p.Read("cpu.load", ""));
    }
}
