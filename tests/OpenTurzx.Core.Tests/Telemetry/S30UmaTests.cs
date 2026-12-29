// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;
using Xunit.Abstractions;

namespace OpenTurzx.Core.Tests.Telemetry;

public class S30UmaTests
{
    private readonly ITestOutputHelper _o;
    public S30UmaTests(ITestOutputHelper o) { _o = o; }

    [Theory]
    [InlineData(null, 256L, true)]
    [InlineData(null, 16000L, false)]
    [InlineData(true, 2048L, true)]
    [InlineData(false, 256L, false)]
    public void Resolve_UsesUmaElseHeuristic(bool? uma, long mb, bool expected)
        => Assert.Equal(expected, GpuIntegratedClassifier.Resolve(uma, mb));

    [RealGpuFact]
    [Trait("Category", "RealHardware")]
    public void RealPc_PrintsAdapters()
    {
        using var a = new DxgiPdhGpuAdapters();
        var list = a.Adapters;
        Assert.NotEmpty(list);
        foreach (var x in list) _o.WriteLine($"S30UMA {x.Description} IsIntegrated={x.IsIntegrated} dedicatedMb={x.DedicatedTotalMb}");
    }
}
