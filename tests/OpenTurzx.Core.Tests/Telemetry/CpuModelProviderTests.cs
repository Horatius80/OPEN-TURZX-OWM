// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S24 hover tooltip data (RED), docs/work-notes/s24-tooltips-plan.md Brief A.
// cpu.model.full = raw registry processor name (trimmed, interior runs collapsed); cpu.model unchanged.
// Served by CpuModelProvider, advertised in Keys so the engine polls it.
public sealed class CpuModelProviderTests
{
    private sealed class FakeProcessorName : IProcessorName
    {
        public string? Name { get; set; }
        public string? Read() => Name;
    }

    [Fact]
    public void Keys_AdvertiseCpuModelFull()
    {
        var provider = new CpuModelProvider(new FakeProcessorName { Name = "AMD Ryzen 7 5800X" });

        Assert.Contains(provider.Keys, k => k.Equals(new ProviderKey("cpu.model.full", 0)));
    }

    [Fact]
    public void Read_CpuModelFull_ReturnsCollapsedRawName_CpuModelUnchanged()
    {
        var provider = new CpuModelProvider(new FakeProcessorName { Name = "  Intel(R) Core(TM)   i7-12700K  " });

        Assert.Equal("Intel(R) Core(TM) i7-12700K", provider.Read("cpu.model", string.Empty));
        Assert.Equal("Intel(R) Core(TM) i7-12700K", provider.Read("cpu.model.full", string.Empty));
    }

    [Fact]
    public void Read_CpuModelFull_BlankRegistry_ReturnsNull()
    {
        var provider = new CpuModelProvider(new FakeProcessorName { Name = "   " });

        Assert.Null(provider.Read("cpu.model.full", string.Empty));
    }
}
