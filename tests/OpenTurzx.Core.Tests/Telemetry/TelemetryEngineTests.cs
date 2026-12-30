// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 4-5 engine tests (RED): T19 T20 T21 T22 T23 T24 T25 T26 T27 T28 T30 T40.
// Fake clock, scripted providers, deterministic scheduler. No real timers, no hardware.
public sealed class TelemetryEngineTests
{
    private const int TickMs = 250;

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    // Ticket completes when the fake clock reaches start + latency; read runs at completion.
    private sealed class FakeScheduler : IReadScheduler
    {
        private readonly FakeClock _clock;
        public Dictionary<string, long> LatencyByKey { get; } = new();

        public FakeScheduler(FakeClock clock) => _clock = clock;

        public IReadTicket Start(ITelemetryProvider provider, string key, string sub)
        {
            long latency = LatencyByKey.TryGetValue(key, out var l) ? l : 0;
            return new Ticket(_clock, _clock.MonotonicMs + latency, () => provider.Read(key, sub));
        }

        private sealed class Ticket : IReadTicket
        {
            private readonly FakeClock _clock;
            private readonly long _completeAt;
            private readonly Func<object?> _read;
            private bool _done;
            private object? _value;
            private Exception? _fault;

            public Ticket(FakeClock clock, long completeAt, Func<object?> read)
            {
                _clock = clock;
                _completeAt = completeAt;
                _read = read;
            }

            public bool IsCompleted
            {
                get
                {
                    if (!_done && _clock.MonotonicMs >= _completeAt)
                    {
                        _done = true;
                        try { _value = _read(); }
                        catch (Exception ex) { _fault = ex; }
                    }
                    return _done;
                }
            }

            public object? Value => _value;
            public Exception? Fault => _fault;
        }
    }

    private sealed class FakeProvider : ITelemetryProvider
    {
        public FakeProvider(string id, params ProviderKey[] keys)
        {
            Id = id;
            Keys = keys;
        }

        public string Id { get; }
        public IReadOnlyList<ProviderKey> Keys { get; }
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public bool Available { get; set; } = true;
        public int ProbeCount { get; private set; }
        public int InitCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Dictionary<string, int> ReadCounts { get; } = new();
        // key -> function of the zero-based read index for that key.
        public Dictionary<string, Func<int, object?>> Script { get; } = new();

        public ProbeResult Probe()
        {
            ProbeCount++;
            return new ProbeResult(Available, Available ? string.Empty : "unavailable");
        }

        public void Init() => InitCount++;

        public object? Read(string key, string sub)
        {
            int index = ReadCounts.TryGetValue(key, out var n) ? n : 0;
            ReadCounts[key] = index + 1;
            return Script.TryGetValue(key, out var f) ? f(index) : null;
        }

        public void Dispose() => DisposeCount++;

        public int Reads(string key) => ReadCounts.TryGetValue(key, out var n) ? n : 0;
    }

    private static TelemetryEngine Build(FakeClock clock, FakeScheduler scheduler, params ITelemetryProvider[] providers)
        => new(clock, scheduler, providers, new TelemetryEngineOptions());

    // Ticks at clock values 0, 250, ... before each advance; after Run(ms) the clock reads ms.
    private static void Run(TelemetryEngine engine, FakeClock clock, long ms)
    {
        for (long t = 0; t < ms; t += TickMs)
        {
            engine.Tick();
            clock.Advance(TickMs);
        }
    }

    private static double? Num(object? value) => (double?)value;

    private static List<double?> Nums(IEnumerable<object?> values) => values.Select(Num).ToList();

    // T19 provider order: primary first, fallback on unavailable or null, null when all fail.
    [Fact]
    public void T19_PrimaryProviderIsUsedWhenAvailable()
    {
        var clock = new FakeClock();
        var primary = new FakeProvider("p-primary", new ProviderKey("cpu.temp", 0));
        var fallback = new FakeProvider("p-fallback", new ProviderKey("cpu.temp", 1));
        primary.Script["cpu.temp"] = _ => 60.0;
        fallback.Script["cpu.temp"] = _ => 35.0;
        var engine = Build(clock, new FakeScheduler(clock), primary, fallback);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp") });

        Run(engine, clock, 1000);

        var reading = engine.Get("cpu.temp");
        Assert.Equal(60.0, Num(reading.Value));
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal("p-primary", reading.ProviderId);
        Assert.Equal(0, fallback.Reads("cpu.temp"));
    }

    [Fact]
    public void T19_FallbackUsedWhenPrimaryUnavailable()
    {
        var clock = new FakeClock();
        var primary = new FakeProvider("p-primary", new ProviderKey("cpu.temp", 0)) { Available = false };
        var fallback = new FakeProvider("p-fallback", new ProviderKey("cpu.temp", 1));
        primary.Script["cpu.temp"] = _ => 60.0;
        fallback.Script["cpu.temp"] = _ => 35.0;
        var engine = Build(clock, new FakeScheduler(clock), primary, fallback);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp") });

        Run(engine, clock, 1000);

        var reading = engine.Get("cpu.temp");
        Assert.Equal(35.0, Num(reading.Value));
        Assert.Equal("p-fallback", reading.ProviderId);
        Assert.Equal(0, primary.Reads("cpu.temp"));
    }

    [Fact]
    public void T19_FallbackUsedWhenPrimaryReturnsNull()
    {
        var clock = new FakeClock();
        var primary = new FakeProvider("p-primary", new ProviderKey("cpu.temp", 0));
        var fallback = new FakeProvider("p-fallback", new ProviderKey("cpu.temp", 1));
        primary.Script["cpu.temp"] = _ => null;
        fallback.Script["cpu.temp"] = _ => 35.0;
        var engine = Build(clock, new FakeScheduler(clock), primary, fallback);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp") });

        Run(engine, clock, 1000);

        var reading = engine.Get("cpu.temp");
        Assert.Equal(35.0, Num(reading.Value));
        Assert.Equal("p-fallback", reading.ProviderId);
        Assert.True(primary.Reads("cpu.temp") > 0);
    }

    [Fact]
    public void T19_BothNullYieldsNullNoSensor()
    {
        var clock = new FakeClock();
        var primary = new FakeProvider("p-primary", new ProviderKey("cpu.temp", 0));
        var fallback = new FakeProvider("p-fallback", new ProviderKey("cpu.temp", 1));
        primary.Script["cpu.temp"] = _ => null;
        fallback.Script["cpu.temp"] = _ => null;
        var engine = Build(clock, new FakeScheduler(clock), primary, fallback);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp") });

        Run(engine, clock, 1000);

        var reading = engine.Get("cpu.temp");
        Assert.Null(reading.Value);
        Assert.Equal(TelemetryStatus.NullNoSensor, reading.Status);
        Assert.True(fallback.Reads("cpu.temp") > 0);
    }

    // T20 circuit breaker: throw disables provider 30 s (fake clock), then re-probe and resume.
    [Fact]
    public void T20_ThrowingProviderIsDisabledFor30sThenReprobed()
    {
        var clock = new FakeClock();
        var primary = new FakeProvider("p-primary", new ProviderKey("cpu.load", 0));
        var fallback = new FakeProvider("p-fallback", new ProviderKey("cpu.load", 1));
        primary.Script["cpu.load"] = _ => throw new InvalidOperationException("sensor blew up");
        fallback.Script["cpu.load"] = _ => 20.0;
        var engine = Build(clock, new FakeScheduler(clock), primary, fallback);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load") });

        Run(engine, clock, 1000);
        Assert.Equal(1, primary.Reads("cpu.load"));
        Assert.Equal(20.0, Num(engine.Get("cpu.load").Value));

        int probesWhileDisabled = primary.ProbeCount;
        Run(engine, clock, 29000);
        Assert.Equal(1, primary.Reads("cpu.load"));
        Assert.Equal(probesWhileDisabled, primary.ProbeCount);

        Run(engine, clock, 2000);
        Assert.True(primary.ProbeCount > probesWhileDisabled);
        Assert.True(primary.Reads("cpu.load") > 1);
    }

    // T21 latency: slow provider times out at 500 ms; other key keeps its 1000 ms interval.
    [Fact]
    public void T21_SlowProviderTimesOutAt500msWithoutDelayingOtherKeys()
    {
        var clock = new FakeClock();
        var scheduler = new FakeScheduler(clock);
        var slow = new FakeProvider("p-slow", new ProviderKey("mb.vrm.temp", 0));
        var fast = new FakeProvider("p-fast", new ProviderKey("fan.case1", 0));
        slow.Script["mb.vrm.temp"] = _ => 50.0;
        fast.Script["fan.case1"] = i => (double)i;
        scheduler.LatencyByKey["mb.vrm.temp"] = 800;
        var engine = Build(clock, scheduler, slow, fast);
        engine.SetDemand(new[] { new TelemetryBinding("mb.vrm.temp"), new TelemetryBinding("fan.case1") });

        Run(engine, clock, 750);
        Assert.Null(engine.Get("mb.vrm.temp").Value);
        Assert.Equal(TelemetryStatus.NullError, engine.Get("mb.vrm.temp").Status);

        // CEO ruling: reads occur at multiples of the interval incl. t=0 (as T22/T23); ticks 0..5500 read at 0,1000,...,5000 = 6.
        Run(engine, clock, 5000);
        Assert.Equal(6, fast.Reads("fan.case1"));
        Assert.NotNull(engine.Get("fan.case1").Value);
        Assert.Null(engine.Get("mb.vrm.temp").Value);
    }

    // T22 intervals over [0, 60000): 250 ms key 240x, 1000 ms key 60x, 5000 ms key 12x, model 1x.
    [Fact]
    public void T22_KeysArePolledAtTheirOwnIntervals()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider(
            "p-all",
            new ProviderKey("audio.volume", 0),
            new ProviderKey("cpu.load", 0),
            new ProviderKey("disk.volume.used", 0),
            new ProviderKey("cpu.model", 0));
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[]
        {
            new TelemetryBinding("audio.volume"),
            new TelemetryBinding("cpu.load"),
            new TelemetryBinding("disk.volume.used"),
            new TelemetryBinding("cpu.model"),
        });

        Run(engine, clock, 60000);

        Assert.Equal(240, provider.Reads("audio.volume"));
        Assert.Equal(240, provider.Reads("cpu.load"));
        Assert.Equal(12, provider.Reads("disk.volume.used"));
        Assert.Equal(1, provider.Reads("cpu.model"));
    }

    // S24 model-name filter seam (RED): TelemetryEngineOptions.ModelFilter(key, detected) is applied per Get to Ok
    // string readings of cpu.model and gpu.model only. Filter output is live (not cached) and never triggers a provider read.
    private static TelemetryEngine BuildWithModelFilter(FakeClock clock, FakeProvider provider, Func<string, string?, string?>? filter)
        => new(clock, new FakeScheduler(clock), new ITelemetryProvider[] { provider }, new TelemetryEngineOptions(ModelFilter: filter));

    [Fact]
    public void S24_CpuModelGet_ReturnsFilterResult()
    {
        var clock = new FakeClock();
        const string detected = "AMD Ryzen 7 5800X";
        var provider = new FakeProvider("p-cpu-model", new ProviderKey("cpu.model", 0));
        provider.Script["cpu.model"] = _ => detected;
        var engine = BuildWithModelFilter(clock, provider, (key, det) => ModelNameResolver.Resolve(det, "My CPU  ", false));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.model") });
        Run(engine, clock, 1000);

        string? expected = ModelNameResolver.Resolve(detected, "My CPU  ", false);
        Assert.NotNull(expected);
        var reading = engine.Get("cpu.model");
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal(expected, reading.Value);
    }

    [Fact]
    public void S24_EngineRenderDataText_MatchesEngineGet_ForCpuModel()
    {
        var clock = new FakeClock();
        const string detected = "AMD Ryzen 7 5800X";
        var provider = new FakeProvider("p-cpu-model", new ProviderKey("cpu.model", 0));
        provider.Script["cpu.model"] = _ => detected;
        var engine = BuildWithModelFilter(clock, provider, (key, det) => ModelNameResolver.Resolve(det, "My CPU  ", false));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.model") });
        Run(engine, clock, 1000);

        string? expected = ModelNameResolver.Resolve(detected, "My CPU  ", false);
        Assert.NotNull(expected);
        var data = new EngineRenderData(engine);
        Assert.Equal(expected, data.GetText("cpu.model"));
        Assert.Equal(engine.Get("cpu.model").Value, data.GetText("cpu.model"));
    }

    [Fact]
    public void S24_CpuModelFilterInputs_ChangeResultOnNextGetWithoutProviderRead()
    {
        var clock = new FakeClock();
        const string detected = "AMD Ryzen 7 5800X";
        string? overrideText = null;
        bool shortNames = false;
        var provider = new FakeProvider("p-cpu-model", new ProviderKey("cpu.model", 0));
        provider.Script["cpu.model"] = _ => detected;
        var engine = BuildWithModelFilter(clock, provider, (key, det) => ModelNameResolver.Resolve(det, overrideText, shortNames));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.model") });
        Run(engine, clock, 1000);

        var before = engine.Get("cpu.model");
        int readsBefore = provider.Reads("cpu.model");
        overrideText = "Renamed CPU";
        shortNames = true;
        string? expectedAfter = ModelNameResolver.Resolve(detected, "Renamed CPU", true);
        Assert.NotNull(expectedAfter);

        var after = engine.Get("cpu.model");
        Assert.Equal(expectedAfter, after.Value);
        Assert.NotEqual(before.Value, after.Value);
        Assert.Equal(readsBefore, provider.Reads("cpu.model"));
    }

    [Fact]
    public void S24_GpuModelGet_ReturnsFilterResult()
    {
        var clock = new FakeClock();
        const string detected = "NVIDIA GeForce RTX 4080 SUPER";
        var provider = new FakeProvider("p-gpu-model", new ProviderKey("gpu.model", 0));
        provider.Script["gpu.model"] = _ => detected;
        var engine = BuildWithModelFilter(clock, provider, (key, det) => ModelNameResolver.Resolve(det, "My GPU  ", false));
        engine.SetDemand(new[] { new TelemetryBinding("gpu.model") });
        Run(engine, clock, 1000);

        string? expected = ModelNameResolver.Resolve(detected, "My GPU  ", false);
        Assert.NotNull(expected);
        var reading = engine.Get("gpu.model");
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal(expected, reading.Value);
    }

    [Fact]
    public void S24_NonModelKeys_AreNotPassedToFilter_AndKeepRawValue()
    {
        var clock = new FakeClock();
        var seenKeys = new List<string>();
        var provider = new FakeProvider("p-mixed", new ProviderKey("cpu.model", 0), new ProviderKey("cpu.load", 0));
        provider.Script["cpu.model"] = _ => "AMD Ryzen 7 5800X";
        provider.Script["cpu.load"] = _ => 42.0;
        var engine = BuildWithModelFilter(clock, provider, (key, det) =>
        {
            seenKeys.Add(key);
            return ModelNameResolver.Resolve(det, "X", false);
        });
        engine.SetDemand(new[] { new TelemetryBinding("cpu.model"), new TelemetryBinding("cpu.load") });
        Run(engine, clock, 1000);

        var model = engine.Get("cpu.model");
        Assert.Equal("X", model.Value);
        var load = engine.Get("cpu.load");
        Assert.Equal(TelemetryStatus.Ok, load.Status);
        Assert.Equal(42.0, load.Value);
        Assert.Contains("cpu.model", seenKeys);
        Assert.DoesNotContain("cpu.load", seenKeys);
    }

    [Fact]
    public void S24_NoFilter_ReturnsRawModelValue()
    {
        var clock = new FakeClock();
        const string raw = "AMD  Ryzen 7 5800X ";
        var provider = new FakeProvider("p-raw", new ProviderKey("cpu.model", 0));
        provider.Script["cpu.model"] = _ => raw;
        var engine = BuildWithModelFilter(clock, provider, null);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.model") });
        Run(engine, clock, 1000);

        var reading = engine.Get("cpu.model");
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal(raw, reading.Value);
    }

    // S24 RAM header (RED): ModelFilter also covers ram.model (non-blank override replaces the detected header text).
    [Fact]
    public void S24_RamModelGet_ReturnsFilterResult()
    {
        var clock = new FakeClock();
        const string detected = "32G DDR5 6000";
        var provider = new FakeProvider("p-ram-model", new ProviderKey("ram.model", 0));
        provider.Script["ram.model"] = _ => detected;
        var engine = BuildWithModelFilter(clock, provider, (key, det) => key == "ram.model" ? "My RAM" : det);
        engine.SetDemand(new[] { new TelemetryBinding("ram.model") });
        Run(engine, clock, 1000);

        var reading = engine.Get("ram.model");
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal("My RAM", reading.Value);
    }

    // T23 demand set: unbound key never polled; bind -> polled next tick; unbind -> stops, buffer freed after 10 s.
    [Fact]
    public void T23_UnboundKeyIsNeverPolled()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-gpu", new ProviderKey("gpu.temp", 0));
        provider.Script["gpu.temp"] = _ => 40.0;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(Array.Empty<TelemetryBinding>());

        Run(engine, clock, 10000);

        Assert.Equal(0, provider.Reads("gpu.temp"));
    }

    [Fact]
    public void T23_AddedBindingIsPolledOnNextTick()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-cpu", new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = _ => 10.0;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(Array.Empty<TelemetryBinding>());
        Run(engine, clock, 1000);
        Assert.Equal(0, provider.Reads("cpu.load"));

        engine.SetDemand(new[] { new TelemetryBinding("cpu.load") });
        engine.Tick();

        Assert.Equal(1, provider.Reads("cpu.load"));
    }

    [Fact]
    public void T23_RemovedBindingStopsPollingAndBufferFreedAfter10s()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-fan", new ProviderKey("fan.case1", 0));
        provider.Script["fan.case1"] = _ => 10.0;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[] { new TelemetryBinding("fan.case1") });
        Run(engine, clock, 5000);
        Assert.Equal(5, provider.Reads("fan.case1"));

        engine.SetDemand(Array.Empty<TelemetryBinding>());
        Run(engine, clock, 4000);
        Assert.Equal(5, provider.Reads("fan.case1"));
        Assert.NotEmpty(engine.GetHistory("fan.case1", "", 10));

        Run(engine, clock, 6500);
        Assert.Equal(5, provider.Reads("fan.case1"));
        Assert.Empty(engine.GetHistory("fan.case1", "", 10));
    }

    // T24 staleness: provider stops publishing -> null after max(3 x interval, 3000 ms).
    // Scenario: value 42 published at t=0; later reads hang (never complete), so nothing new is published.
    [Fact]
    public void T24_ValueBecomesNullAfterStalenessLimit()
    {
        var clock = new FakeClock();
        var scheduler = new FakeScheduler(clock);
        var provider = new FakeProvider("p-cpu", new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = i => i == 0 ? 42.0 : null;
        var engine = Build(clock, scheduler, provider);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load") });
        Run(engine, clock, 250);
        Assert.Equal(42.0, Num(engine.Get("cpu.load").Value));

        scheduler.LatencyByKey["cpu.load"] = long.MaxValue / 4;

        // Limit = max(3 x 1000, 3000) = 3000 ms after publish at t=0. Still served at t=2750.
        Run(engine, clock, 2500);
        Assert.Equal(2750, clock.MonotonicMs);
        var beforeLimit = engine.Get("cpu.load");
        Assert.Equal(42.0, Num(beforeLimit.Value));
        Assert.Equal(TelemetryStatus.Ok, beforeLimit.Status);

        // Past the limit at t=3250: null, and the status is no longer Ok.
        Run(engine, clock, 500);
        Assert.Equal(3250, clock.MonotonicMs);
        var afterLimit = engine.Get("cpu.load");
        Assert.Null(afterLimit.Value);
        Assert.NotEqual(TelemetryStatus.Ok, afterLimit.Status);
    }

    // T25 history ring: capacity = max history over bindings (60), newest kept, oldest first.
    [Fact]
    public void T25_RingKeepsNewestCapacityOldestFirst()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-fan", new ProviderKey("fan.case1", 0));
        provider.Script["fan.case1"] = i => (double)i;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[] { new TelemetryBinding("fan.case1", "", 10), new TelemetryBinding("fan.case1", "", 60) });

        Run(engine, clock, 100000);

        var all = Nums(engine.GetHistory("fan.case1", "", 1000));
        Assert.Equal(60, all.Count);
        Assert.Equal(40.0, all.First());
        Assert.Equal(99.0, all.Last());

        var newest10 = Nums(engine.GetHistory("fan.case1", "", 10));
        Assert.Equal(10, newest10.Count);
        Assert.Equal(90.0, newest10.First());
        Assert.Equal(99.0, newest10.Last());
    }

    [Fact]
    public void T25_RequestedMoreThanStoredReturnsWhatExists()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-fan", new ProviderKey("fan.case1", 0));
        provider.Script["fan.case1"] = i => (double)i;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[] { new TelemetryBinding("fan.case1", "", 10) });

        Run(engine, clock, 3000);

        var values = Nums(engine.GetHistory("fan.case1", "", 10));
        Assert.Equal(new double?[] { 0.0, 1.0, 2.0 }, values);
    }

    // T26 capacity change: grow keeps samples; shrink drops oldest; requests clamp to 2..512.
    [Fact]
    public void T26_GrowKeepsSamplesShrinkDropsOldest()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-fan", new ProviderKey("fan.case1", 0));
        provider.Script["fan.case1"] = i => (double)i;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[] { new TelemetryBinding("fan.case1", "", 10) });
        Run(engine, clock, 10000);
        Assert.Equal(10, engine.GetHistory("fan.case1", "", 100).Count);

        engine.SetDemand(new[] { new TelemetryBinding("fan.case1", "", 30) });
        Run(engine, clock, 10000);
        var grown = Nums(engine.GetHistory("fan.case1", "", 100));
        Assert.Equal(20, grown.Count);
        Assert.Equal(0.0, grown.First());

        engine.SetDemand(new[] { new TelemetryBinding("fan.case1", "", 5) });
        Run(engine, clock, 1000);
        var shrunk = Nums(engine.GetHistory("fan.case1", "", 100));
        Assert.Equal(5, shrunk.Count);
        Assert.Equal(16.0, shrunk.First());
        Assert.Equal(20.0, shrunk.Last());
    }

    [Fact]
    public void T26_RequestedCapacityClampedTo2And512()
    {
        var lowClock = new FakeClock();
        var lowProvider = new FakeProvider("p-low", new ProviderKey("cpu.load", 0));
        lowProvider.Script["cpu.load"] = i => (double)i;
        var low = Build(lowClock, new FakeScheduler(lowClock), lowProvider);
        low.SetDemand(new[] { new TelemetryBinding("cpu.load", "", 1) });
        Run(low, lowClock, 10000);
        Assert.Equal(2, low.GetHistory("cpu.load", "", 1000).Count);

        var highClock = new FakeClock();
        var highProvider = new FakeProvider("p-high", new ProviderKey("cpu.load", 0));
        highProvider.Script["cpu.load"] = i => (double)i;
        var high = Build(highClock, new FakeScheduler(highClock), highProvider);
        high.SetDemand(new[] { new TelemetryBinding("cpu.load", "", 600) });
        Run(high, highClock, 520000);
        Assert.Equal(512, high.GetHistory("cpu.load", "", 1000).Count);
    }

    // T27 resolution = key interval: 60 s -> 60 samples at 1000 ms, 12 at 5000 ms.
    [Fact]
    public void T27_ResolutionMatchesKeyInterval()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider(
            "p-all",
            new ProviderKey("cpu.load", 0),
            new ProviderKey("disk.volume.used", 0));
        provider.Script["cpu.load"] = _ => 10.0;
        provider.Script["disk.volume.used"] = _ => 50.0;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[]
        {
            new TelemetryBinding("cpu.load", "", 512),
            new TelemetryBinding("disk.volume.used", "", 512),
        });

        Run(engine, clock, 60000);

        Assert.Equal(240, engine.GetHistory("cpu.load", "", 512).Count);
        Assert.Equal(12, engine.GetHistory("disk.volume.used", "", 512).Count);
    }

    // T28 null samples are stored in position and returned as null, never zero.
    [Fact]
    public void T28_FailedReadStoredAsNullAtItsPosition()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-fan", new ProviderKey("fan.case1", 0));
        provider.Script["fan.case1"] = i => i == 0 ? 5.0 : i == 1 ? null : 7.0;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[] { new TelemetryBinding("fan.case1", "", 10) });

        Run(engine, clock, 2250);

        var values = Nums(engine.GetHistory("fan.case1", "", 10));
        Assert.Equal(new double?[] { 5.0, null, 7.0 }, values);
    }

    // T30 missing sensor: no provider serves fan.case1 -> null, NullNoSensor; other keys unaffected.
    [Fact]
    public void T30_MissingSensorReportsNullNoSensorAndOthersUnaffected()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-cpu", new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = _ => 10.0;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load"), new TelemetryBinding("fan.case1") });

        Run(engine, clock, 1000);

        var missing = engine.Get("fan.case1");
        Assert.Null(missing.Value);
        Assert.Equal(TelemetryStatus.NullNoSensor, missing.Status);

        var other = engine.Get("cpu.load");
        Assert.Equal(10.0, Num(other.Value));
        Assert.Equal(TelemetryStatus.Ok, other.Status);
    }

    // T40 startup: first rate sample is null-not-ready (not an error); second poll (1000 ms) gives the value.
    [Fact]
    public void T40_StartupRateKeyIsNullNotReadyThenValue()
    {
        var clock = new FakeClock();
        var provider = new FakeProvider("p-net", new ProviderKey("net.up", 0));
        provider.Script["net.up"] = i => i == 0 ? TelemetryReadSignal.NotReady : 12.5;
        var engine = Build(clock, new FakeScheduler(clock), provider);
        engine.SetDemand(new[] { new TelemetryBinding("net.up") });

        Run(engine, clock, 250);
        var first = engine.Get("net.up");
        Assert.Null(first.Value);
        Assert.Equal(TelemetryStatus.NullNotReady, first.Status);

        Run(engine, clock, 1000);
        var second = engine.Get("net.up");
        Assert.Equal(12.5, Num(second.Value));
        Assert.Equal(TelemetryStatus.Ok, second.Status);
    }

    // S24 hover tooltip data (RED guard): cpu.model.full is raw; ModelFilter only rewrites cpu.model / gpu.model / ram.model.
    [Fact]
    public void S24_CpuModelFull_IgnoresModelFilter_ReturnsRaw()
    {
        var clock = new FakeClock();
        const string raw = "AMD Ryzen 7 5800X";
        var provider = new FakeProvider("p-cpu-full", new ProviderKey("cpu.model.full", 0));
        provider.Script["cpu.model.full"] = _ => raw;
        var engine = BuildWithModelFilter(clock, provider, (key, det) => ModelNameResolver.Resolve(det, "My CPU  ", false));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.model.full") });
        Run(engine, clock, 1000);

        var reading = engine.Get("cpu.model.full");
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal(raw, reading.Value);
    }
}
