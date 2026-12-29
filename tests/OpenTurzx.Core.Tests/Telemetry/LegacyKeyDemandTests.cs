// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// RCA work\rca-empty-theme.md RC1 RED: converted themes keep legacy keys (CPULOAD, GPUTEMP, ...).
// TelemetryEngine matches providers by exact neutral id, so legacy-keyed demand never reaches a provider
// and every data label reads "--". Expected: legacy keys resolve to neutral ids via TelemetryCatalogue.
// Fake clock, lazy scheduler, scripted provider. Headless, no hardware.
public sealed class LegacyKeyDemandTests
{
    private const int TickMs = 250;

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    // Ticket reads the provider on first poll (zero latency).
    private sealed class LazyScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub) => new LazyTicket(provider, key, sub);

        private sealed class LazyTicket : IReadTicket
        {
            private readonly ITelemetryProvider _provider;
            private readonly string _key;
            private readonly string _sub;
            private bool _done;
            private object? _value;
            private Exception? _fault;

            public LazyTicket(ITelemetryProvider provider, string key, string sub)
            {
                _provider = provider;
                _key = key;
                _sub = sub;
            }

            public bool IsCompleted
            {
                get
                {
                    if (!_done)
                    {
                        _done = true;
                        try { _value = _provider.Read(_key, _sub); }
                        catch (Exception e) { _fault = e; }
                    }
                    return true;
                }
            }

            public object? Value => _value;
            public Exception? Fault => _fault;
        }
    }

    // Scripted provider: per-key function of zero-based read index; counts reads per key.
    private sealed class ScriptedProvider : ITelemetryProvider
    {
        public ScriptedProvider(string id, params ProviderKey[] keys)
        {
            Id = id;
            Keys = keys;
        }

        public string Id { get; }
        public IReadOnlyList<ProviderKey> Keys { get; }
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public Dictionary<string, Func<int, object?>> Script { get; } = new();
        public Dictionary<string, int> ReadCounts { get; } = new();

        public ProbeResult Probe() => new ProbeResult(true, string.Empty);

        public void Init() { }

        public object? Read(string key, string sub)
        {
            int index = ReadCounts.TryGetValue(key, out var n) ? n : 0;
            ReadCounts[key] = index + 1;
            return Script.TryGetValue(key, out var f) ? f(index) : null;
        }

        public void Dispose() { }
    }

    private static Func<int, object?> Seq(params object?[] values) => i => i < values.Length ? values[i] : null;

    private static TelemetryEngine Build(FakeClock clock, ITelemetryProvider[] providers)
        => new(clock, new LazyScheduler(), providers, new TelemetryEngineOptions());

    // Ticks at clock values 0, 250, ... before each advance; after Run(ms) the clock reads ms.
    private static void Run(TelemetryEngine engine, FakeClock clock, long ms)
    {
        for (long t = 0; t < ms; t += TickMs)
        {
            engine.Tick();
            clock.Advance(TickMs);
        }
    }

    // (a) SetDemand with legacy key CPULOAD must reach the neutral cpu.load provider; Get answers under both keys.
    [Fact]
    public void A_LegacyCpuLoadKey_ResolvesToNeutralProviderValue()
    {
        var clock = new FakeClock();
        var provider = new ScriptedProvider("p-cpu", new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = Seq(42.0);
        using var engine = Build(clock, new ITelemetryProvider[] { provider });
        engine.SetDemand(new[] { new TelemetryBinding("CPULOAD", "", 10) });
        Run(engine, clock, 1000);

        var legacy = engine.Get("CPULOAD", "");
        Assert.Equal(TelemetryStatus.Ok, legacy.Status);
        Assert.Equal(42.0, Assert.IsType<double>(legacy.Value), 6);

        var neutral = engine.Get("cpu.load", "");
        Assert.Equal(TelemetryStatus.Ok, neutral.Status);
        Assert.Equal(42.0, Assert.IsType<double>(neutral.Value), 6);
    }

    // (b) A theme element bound to legacy GPUTEMP: ThemeDemand output must make the gpu.temp provider get read.
    [Fact]
    public void B_ThemeDemandWithLegacyGpuTemp_ReachesNeutralGpuTempProvider()
    {
        var doc = new OpenThemeDocument
        {
            Name = "LegacyTheme",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Elements = new OpenElement[]
            {
                new OpenRingElement
                {
                    Kind = "ring",
                    Id = "ring-gpu",
                    Title = "GPU temp",
                    Visible = true,
                    Diameter = 100,
                    Thickness = 10,
                    Binding = new OpenBinding { Key = "GPUTEMP", Sub = string.Empty, Min = 0, Max = 100 },
                },
            },
        };

        var clock = new FakeClock();
        var provider = new ScriptedProvider("p-gpu", new ProviderKey("gpu.temp", 0));
        provider.Script["gpu.temp"] = Seq(55.0);
        using var engine = Build(clock, new ITelemetryProvider[] { provider });
        engine.SetDemand(ThemeDemand.Collect(doc));
        Run(engine, clock, 1000);

        int reads = provider.ReadCounts.TryGetValue("gpu.temp", out var n) ? n : 0;
        Assert.True(reads > 0, "gpu.temp provider was never read for a theme demand of legacy key GPUTEMP");

        var reading = engine.Get("GPUTEMP", "");
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal(55.0, Assert.IsType<double>(reading.Value), 6);
    }

    // (c) GetHistory under a legacy key returns the neutral key's history (oldest first, 3 samples).
    [Fact]
    public void C_GetHistoryWithLegacyKey_ReturnsNeutralHistory()
    {
        var clock = new FakeClock();
        var provider = new ScriptedProvider("p-cpu", new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = Seq(10.0, 20.0, 30.0);
        using var engine = Build(clock, new ITelemetryProvider[] { provider });
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load", "", 3) });
        Run(engine, clock, 3000);

        var neutral = engine.GetHistory("cpu.load", "", 3);
        Assert.Equal(3, neutral.Count);
        Assert.Equal(10.0, Assert.IsType<double>(neutral[0]), 6);
        Assert.Equal(20.0, Assert.IsType<double>(neutral[1]), 6);
        Assert.Equal(30.0, Assert.IsType<double>(neutral[2]), 6);

        var legacy = engine.GetHistory("CPULOAD", "", 3);
        Assert.Equal(3, legacy.Count);
        Assert.Equal(10.0, Assert.IsType<double>(legacy[0]), 6);
        Assert.Equal(20.0, Assert.IsType<double>(legacy[1]), 6);
        Assert.Equal(30.0, Assert.IsType<double>(legacy[2]), 6);
    }

    private static OpenThemeDocument ThemeWithBindings(params OpenBinding[] bindings)
    {
        var elements = new OpenElement[bindings.Length];
        for (int i = 0; i < bindings.Length; i++)
        {
            elements[i] = new OpenRingElement
            {
                Kind = "ring",
                Id = "ring-" + i,
                Title = "t" + i,
                Visible = true,
                Diameter = 100,
                Thickness = 10,
                Binding = bindings[i],
            };
        }

        return new OpenThemeDocument
        {
            Name = "DemandTheme",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Elements = elements,
        };
    }

    // (d) Theme demand with legacy FPS tag must yield the neutral "fps" key, so FPS demand switches on.
    [Fact]
    public void D_ThemeDemandWithLegacyFpsTag_YieldsNeutralFpsKey()
    {
        var doc = ThemeWithBindings(new OpenBinding { Key = "FPS", Sub = string.Empty, Min = 0, Max = 250 });

        var demand = ThemeDemand.Collect(doc);

        var binding = Assert.Single(demand);
        Assert.Equal("fps", binding.Key);
        Assert.Equal(string.Empty, binding.Sub);
    }

    // (e) Theme demand with legacy weather tag "Weather" must yield "weather.text"; sub and history pass through.
    [Fact]
    public void E_ThemeDemandWithLegacyWeatherTag_YieldsNeutralWeatherKey_KeepingSubAndHistory()
    {
        var doc = ThemeWithBindings(new OpenBinding { Key = "Weather", Sub = "city", History = 5, Min = 0, Max = 100 });

        var demand = ThemeDemand.Collect(doc);

        var binding = Assert.Single(demand);
        Assert.Equal("weather.text", binding.Key);
        Assert.Equal("city", binding.Sub);
        Assert.Equal(5, binding.History);
    }

    // (f) Already-neutral keys (fps, weather.temp) must pass through ThemeDemand unchanged.
    [Fact]
    public void F_ThemeDemandWithNeutralKeys_Unchanged()
    {
        var doc = ThemeWithBindings(
            new OpenBinding { Key = "fps", Sub = string.Empty, Min = 0, Max = 250 },
            new OpenBinding { Key = "weather.temp", Sub = "c", History = 3, Min = -40, Max = 60 });

        var demand = ThemeDemand.Collect(doc);

        Assert.Equal(2, demand.Count);
        Assert.Equal("fps", demand[0].Key);
        Assert.Equal("weather.temp", demand[1].Key);
        Assert.Equal("c", demand[1].Sub);
        Assert.Equal(3, demand[1].History);
    }

    // T448: chart bindings keep History+1 samples in the store (ChartRenderer draws History+1 points).
    private static OpenChartElement ChartOn(string key, int history) =>
        new() { Kind = "chart", Id = "chart-" + key + history, Title = "c", Visible = true, Binding = new OpenBinding { Key = key, Sub = string.Empty, History = history } };

    private static OpenThemeDocument ThemeWith(params OpenElement[] elements) => new()
    {
        Name = "DemandTheme",
        Canvas = new OpenCanvas { Width = 320, Height = 240 },
        Elements = elements,
    };

    private static OpenRingElement RingOn(string key, int history) => new()
    {
        Kind = "ring", Id = "ring-" + key + history, Title = "r", Visible = true, Diameter = 100, Thickness = 10,
        Binding = new OpenBinding { Key = key, Sub = string.Empty, History = history, Min = 0, Max = 100 },
    };

    private static int StoreCount(OpenThemeDocument doc, int reads, long ms)
    {
        var clock = new FakeClock();
        var provider = new ScriptedProvider("p-cpu", new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = i => (double)i;
        using var engine = Build(clock, new ITelemetryProvider[] { provider });
        engine.SetDemand(ThemeDemand.Collect(doc));
        Run(engine, clock, ms);
        Assert.True(provider.ReadCounts["cpu.load"] >= reads);
        return engine.GetHistory("cpu.load", string.Empty, 512).Count;
    }

    [Fact]
    public void ThemeDemand_ChartBinding_HistoryPlusOne()
    {
        var demand = ThemeDemand.Collect(ThemeWith(ChartOn("cpu.load", 48)));
        Assert.Equal(49, Assert.Single(demand).History);
    }

    [Fact]
    public void ThemeDemand_NonChartBinding_HistoryUnchanged()
    {
        var demand = ThemeDemand.Collect(ThemeWith(RingOn("cpu.load", 5), RingOn("ram.used", 0)));
        Assert.Equal(5, demand[0].History);
        Assert.Equal(10, demand[1].History);
    }

    [Fact]
    public void ThemeDemand_ChartHistoryUnset_DefaultTenPlusOne()
    {
        var demand = ThemeDemand.Collect(ThemeWith(ChartOn("cpu.load", 0)));
        Assert.Equal(11, Assert.Single(demand).History);
    }

    [Fact]
    public void ThemeDemand_ChartHistory1_GivesTwo()
    {
        var demand = ThemeDemand.Collect(ThemeWith(ChartOn("cpu.load", 1)));
        Assert.Equal(2, Assert.Single(demand).History);
    }

    [Fact]
    public void ThemeDemand_SameSensorChartAndRing_EngineKeepsMax()
    {
        Assert.Equal(10, StoreCount(ThemeWith(ChartOn("cpu.load", 3), RingOn("cpu.load", 10)), 12, 20000));
        Assert.Equal(4, StoreCount(ThemeWith(ChartOn("cpu.load", 3), RingOn("cpu.load", 2)), 6, 8000));
    }

    [Fact]
    public void ThemeDemand_ChartLive_StoreHoldsHistoryPlusOne()
    {
        Assert.Equal(4, StoreCount(ThemeWith(ChartOn("cpu.load", 3)), 6, 8000));
        // cpu.load IntervalMs = 1000 (TelemetryCatalogue), so 60 s gives > 49 reads.
        Assert.Equal(49, StoreCount(ThemeWith(ChartOn("cpu.load", 48)), 52, 60000));
    }

    [Fact]
    public void ThemeDemand_ChartHistory512_RingClampsTo512()
    {
        var demand = ThemeDemand.Collect(ThemeWith(ChartOn("cpu.load", 512)));
        Assert.Equal(513, Assert.Single(demand).History);
        Assert.Equal(512, StoreCount(ThemeWith(ChartOn("cpu.load", 512)), 520, 530000));
    }

    [Fact]
    public void ThemeDemand_TwoCharts_SameSensor_DifferentHistory_Max()
    {
        var doc = ThemeWith(ChartOn("cpu.load", 3), ChartOn("cpu.load", 48));
        var demand = ThemeDemand.Collect(doc);
        Assert.Equal(2, demand.Count);
        Assert.Equal(4, demand[0].History);
        Assert.Equal(49, demand[1].History);
        Assert.Equal(49, StoreCount(doc, 52, 60000));
    }
}
