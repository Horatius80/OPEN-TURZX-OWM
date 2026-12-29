// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 2.2 gpu.load (P-PDH utilisation) and gpu.model (P-DXGI description, "GeForce" stripped) served by
// GpuProvider per adapter sub (sub index = position in IGpuAdapters list). RED. Fake OS data, headless.
public sealed class GpuProvidersTests
{
    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class ImmediateScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub)
        {
            try { return new Done(provider.Read(key, sub), null); }
            catch (Exception e) { return new Done(null, e); }
        }

        private sealed class Done : IReadTicket
        {
            public Done(object? value, Exception? fault) { Value = value; Fault = fault; }
            public bool IsCompleted => true;
            public object? Value { get; }
            public Exception? Fault { get; }
        }
    }

    private sealed class FakeGpu : IGpuAdapter
    {
        public FakeGpu(string id, string description, double? load)
        {
            HardwareId = id;
            Description = description;
            LoadPercent = load;
        }

        public string HardwareId { get; }
        public long DedicatedTotalMb => 8192;
        public long DedicatedUsedMb => 1024;
        public string Description { get; }
        public double? LoadPercent { get; }
    }

    private sealed class FakeGpus : IGpuAdapters
    {
        public List<IGpuAdapter> Items { get; } = new();
        public IReadOnlyList<IGpuAdapter> Adapters => Items;
    }

    // Ready-gated list source: IsReady false until the PDH second sample exists (S06 sec 4 startup).
    private sealed class ReadyGpus : IGpuAdapters, IReadyGate
    {
        public ReadyGpus(bool ready) => IsReady = ready;
        public bool IsReady { get; set; }
        public List<IGpuAdapter> Items { get; } = new();
        public IReadOnlyList<IGpuAdapter> Adapters => Items;
    }

    private static TelemetryEngine Engine(ITimeSource time, params ITelemetryProvider[] providers)
        => new(time, new ImmediateScheduler(), providers);

    private static void Demand(TelemetryEngine engine, params (string Key, string Sub)[] bindings)
    {
        var list = new TelemetryBinding[bindings.Length];
        for (int i = 0; i < bindings.Length; i++) list[i] = new TelemetryBinding(bindings[i].Key, bindings[i].Sub);
        engine.SetDemand(list);
    }

    private static TelemetryReading Read(TelemetryEngine engine, string key, string sub) => engine.Get(key, sub);

    // gpu.load sub empty = adapter 0 (LoadPercent 37.4 -> stored unrounded 37.4, clamp 0..100 only); sub "1" = adapter 1 (5).
    [Fact]
    public void GpuLoad_Subs_Index_Adapter_Order()
    {
        var time = new FakeClock();
        var gpus = new FakeGpus();
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_A", "NVIDIA GeForce RTX 4070", 37.4));
        gpus.Items.Add(new FakeGpu("PCI\\VEN_1002&DEV_B", "AMD Radeon RX 6600", 5.0));
        var engine = Engine(time, new GpuProvider(gpus));
        Demand(engine, ("gpu.load", ""), ("gpu.load", "1"));
        engine.Tick();

        var first = Read(engine, "gpu.load", "");
        var second = Read(engine, "gpu.load", "1");
        Assert.Equal(TelemetryStatus.Ok, first.Status);
        Assert.Equal(37.4, (double?)first.Value);
        Assert.Equal(TelemetryStatus.Ok, second.Status);
        Assert.Equal(5.0, (double?)second.Value);
    }

    // gpu.model sub empty = adapter 0 description with brand words kept.
    [Fact]
    public void GpuModel_Sub0_Keeps_GeForce_Brand_Word()
    {
        var time = new FakeClock();
        var gpus = new FakeGpus();
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_A", "NVIDIA GeForce RTX 4070", 37.4));
        var engine = Engine(time, new GpuProvider(gpus));
        Demand(engine, ("gpu.model", ""));
        engine.Tick();

        var reading = Read(engine, "gpu.model", "");
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal("NVIDIA GeForce RTX 4070", reading.Value as string);
    }

    // No adapters: gpu.load and gpu.model are null, never a placeholder value and never Ok.
    [Fact]
    public void GpuLoadAndModel_NoAdapters_ReturnNull()
    {
        var time = new FakeClock();
        var engine = Engine(time, new GpuProvider(new FakeGpus()));
        Demand(engine, ("gpu.load", ""), ("gpu.model", ""));
        engine.Tick();

        var load = Read(engine, "gpu.load", "");
        var model = Read(engine, "gpu.model", "");
        Assert.Null(load.Value);
        Assert.NotEqual(TelemetryStatus.Ok, load.Status);
        Assert.Null(model.Value);
        Assert.NotEqual(TelemetryStatus.Ok, model.Status);
    }

    // Seam not ready (PDH second sample missing): gpu.load null with status null-not-ready, never 0.
    [Fact]
    public void GpuLoad_SeamNotReady_IsNullNotReady_NotZero()
    {
        var time = new FakeClock();
        var gpus = new ReadyGpus(ready: false);
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_A", "NVIDIA GeForce RTX 4070", 0.0));
        var engine = Engine(time, new GpuProvider(gpus));
        Demand(engine, ("gpu.load", ""));
        engine.Tick();

        var reading = Read(engine, "gpu.load", "");
        Assert.Null(reading.Value);
        Assert.Equal(TelemetryStatus.NullNotReady, reading.Status);
    }

    // S24 hover tooltip data (RED): gpu.model.full = same Normalize as gpu.model for the same adapter sub.
    [Fact]
    public void GpuModelFull_Sub1_MatchesGpuModel_SameNormalize()
    {
        var gpus = new FakeGpus();
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_A", "NVIDIA GeForce RTX 4070", 37.4));
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_B", "NVIDIA GeForce RTX 3060", 5));
        var provider = new GpuProvider(gpus);

        var model = provider.Read("gpu.model", "1");
        Assert.NotNull(model);
        Assert.Equal(model, provider.Read("gpu.model.full", "1"));
    }

    [Fact]
    public void GpuModelFull_Sub0_ReturnsRawDescription()
    {
        var gpus = new FakeGpus();
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_A", "NVIDIA GeForce RTX 4070", 37.4));
        var provider = new GpuProvider(gpus);

        Assert.Equal("NVIDIA GeForce RTX 4070", provider.Read("gpu.model.full", ""));
    }

    // Ready gate: gpu.model.full reports NotReady like gpu.model until the PDH second sample exists.
    [Fact]
    public void GpuModelFull_SeamNotReady_ReturnsNotReadySignal()
    {
        var gpus = new ReadyGpus(false);
        gpus.Items.Add(new FakeGpu("PCI\\VEN_10DE&DEV_A", "NVIDIA GeForce RTX 4070", 37.4));
        var provider = new GpuProvider(gpus);

        Assert.Equal(TelemetryReadSignal.NotReady, provider.Read("gpu.model.full", ""));
    }
}
