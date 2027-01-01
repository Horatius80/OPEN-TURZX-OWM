// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S25 sec 2 (RED): net.adapters, multi-line text, one line per UP adapter, in seam order.
// Line = "name|description|bitsPerSecond" (CEO 2026-11-19). Empty part = unknown (description null/blank, speed 0).
// bitsPerSecond = invariant integer bits/s; VM formats "2,5 Gb/s".
// Excluded: down, loopback, tunnel, virtual. No up adapter -> null (row hidden).
// The adapter list is read again at most every 5 s. Fakes only, no hardware, headless.
public sealed class NetAdaptersProviderTests
{
    private sealed class FakeAdapter : INetAdapter
    {
        public FakeAdapter(string name, string? description, bool up, bool loopback, bool tunnel, bool virt, long speedBps)
        {
            Name = name;
            Description = description;
            IsUp = up;
            IsLoopback = loopback;
            IsTunnel = tunnel;
            IsVirtual = virt;
            SpeedBps = speedBps;
        }

        public string Name { get; }
        public string? Description { get; }
        public bool IsUp { get; }
        public bool IsLoopback { get; }
        public bool IsTunnel { get; }
        public bool IsVirtual { get; }
        public long SpeedBps { get; }
        public string? Id => null;
        public string? Mac => null;
    }

    private sealed class FakeAdapters : INetAdapters
    {
        public List<INetAdapter> Items { get; } = new();
        public int Reads { get; private set; }
        public bool Throws { get; set; }
        public IReadOnlyList<INetAdapter> Adapters
        {
            get
            {
                Reads++;
                return Throws ? throw new InvalidOperationException("adapter read failed") : Items;
            }
        }
    }

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    // Completes every read at once.
    private sealed class InlineScheduler : IReadScheduler
    {
        private sealed record Ticket(object? Value) : IReadTicket
        {
            public bool IsCompleted => true;
            public Exception? Fault => null;
        }

        public IReadTicket Start(ITelemetryProvider provider, string key, string sub) => new Ticket(provider.Read(key, sub));
    }

    private static FakeAdapter Up(string name) => new(name, name + " card", true, false, false, false, 1000000000L);

    private static (NetAdaptersProvider Provider, FakeAdapters Source) Make(params INetAdapter[] adapters)
    {
        var source = new FakeAdapters();
        source.Items.AddRange(adapters);
        return (new NetAdaptersProvider(source), source);
    }

    [Fact]
    public void Read_ReturnsOneLinePerUpAdapter_SeparatedByNewline()
    {
        var (provider, _) = Make(
            new FakeAdapter("Ethernet", "Intel(R) Ethernet Controller (3) I225-V", true, false, false, false, 2500000000L),
            new FakeAdapter("Wi-Fi", "Intel(R) Wi-Fi 6E AX211", true, false, false, false, 1200000000L));

        var value = provider.Read("net.adapters", "");

        Assert.Equal(
            "Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000||\nWi-Fi|Intel(R) Wi-Fi 6E AX211|1200000000||",
            value);
    }

    [Fact]
    public void Read_ExcludesDownLoopbackTunnelAndVirtualAdapters()
    {
        var (provider, _) = Make(
            new FakeAdapter("Ethernet", "Intel(R) Ethernet Controller (3) I225-V", true, false, false, false, 2500000000L),
            new FakeAdapter("Ethernet 2", "Realtek Gaming 2.5GbE", false, false, false, false, 2500000000L),
            new FakeAdapter("Loopback Pseudo-Interface 1", "Software Loopback", true, true, false, false, 1073741824L),
            new FakeAdapter("Teredo", "Teredo Tunneling Pseudo-Interface", true, false, true, false, 0L),
            new FakeAdapter("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", true, false, false, true, 10000000000L));

        var value = provider.Read("net.adapters", "");

        Assert.Equal("Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000||", value);
    }

    [Fact]
    public void Read_EmptyDescriptionPart_WhenDescriptionMissing()
    {
        var (provider, _) = Make(new FakeAdapter("Ethernet", null, true, false, false, false, 2500000000L));

        var value = provider.Read("net.adapters", "");

        Assert.Equal("Ethernet||2500000000||", value);
    }

    [Fact]
    public void Read_EmptySpeedPart_WhenSpeedUnknown()
    {
        var (provider, _) = Make(new FakeAdapter("Ethernet", "Intel(R) Ethernet Controller (3) I225-V", true, false, false, false, 0L));

        var value = provider.Read("net.adapters", "");

        Assert.Equal("Ethernet|Intel(R) Ethernet Controller (3) I225-V|||", value);
    }

    [Fact]
    public void Read_ReturnsNull_WhenNoUpAdapter()
    {
        var (provider, _) = Make(
            new FakeAdapter("Ethernet", "Intel(R) Ethernet Controller (3) I225-V", false, false, false, false, 2500000000L));

        var value = provider.Read("net.adapters", "");

        Assert.Null(value);
    }

    [Fact]
    public void Read_ReturnsNull_ForOtherKeys()
    {
        var (provider, _) = Make(new FakeAdapter("Ethernet", "Intel(R) Ethernet Controller (3) I225-V", true, false, false, false, 2500000000L));

        var value = provider.Read("net.up", "");

        Assert.Null(value);
    }

    [Fact]
    public void Read_ReadsAgainOnlyAfterFiveSeconds()
    {
        var clock = new FakeClock();
        var source = new FakeAdapters();
        source.Items.Add(Up("Ethernet"));
        var provider = new NetAdaptersProvider(source, clock);
        var first = provider.Read("net.adapters", "");

        source.Items.Add(Up("Wi-Fi"));
        clock.MonotonicMs = 4999;
        Assert.Equal(first, provider.Read("net.adapters", ""));
        Assert.Equal(1, source.Reads);

        clock.MonotonicMs = 5000;
        Assert.Equal("Ethernet|Ethernet card|1000000000||\nWi-Fi|Wi-Fi card|1000000000||", provider.Read("net.adapters", ""));
        Assert.Equal(2, source.Reads);
    }

    [Fact]
    public void Read_ReturnsEmptyText_WhenLastUpAdapterGoesDown()
    {
        var clock = new FakeClock();
        var source = new FakeAdapters();
        source.Items.Add(Up("Wi-Fi"));
        var provider = new NetAdaptersProvider(source, clock);
        provider.Read("net.adapters", "");

        source.Items.Clear();
        clock.MonotonicMs = 5000;

        Assert.Equal(string.Empty, provider.Read("net.adapters", ""));
    }

    [Fact]
    public void Read_KeepsLastList_WhenReadThrows()
    {
        var clock = new FakeClock();
        var source = new FakeAdapters();
        source.Items.Add(Up("Ethernet"));
        var provider = new NetAdaptersProvider(source, clock);
        var first = provider.Read("net.adapters", "");

        source.Throws = true;
        clock.MonotonicMs = 5000;

        Assert.Equal(first, provider.Read("net.adapters", ""));
        Assert.Equal(2, source.Reads);
    }

    [Fact]
    public void Engine_PublishesNewAdapterAndRemovedAdapter_WithoutRestart()
    {
        var clock = new FakeClock();
        var source = new FakeAdapters();
        source.Items.Add(Up("Ethernet"));
        using var engine = new TelemetryEngine(clock, new InlineScheduler(),
            new ITelemetryProvider[] { new NetAdaptersProvider(source, clock) }, new TelemetryEngineOptions());
        engine.SetDemand(new[] { new TelemetryBinding("net.adapters") });

        void Run(int ms)
        {
            for (var t = 0; t < ms; t += 250)
            {
                clock.MonotonicMs += 250;
                engine.Tick();
            }
        }

        Run(1000);
        source.Items.Add(Up("Wi-Fi"));
        Run(6000);
        Assert.Contains("Wi-Fi|", Assert.IsType<string>(engine.Get("net.adapters").Value));
        Assert.InRange(source.Reads, 2, 3);

        source.Items.Clear();
        Run(6000);
        Assert.Equal(string.Empty, engine.Get("net.adapters").Value);
    }
}
