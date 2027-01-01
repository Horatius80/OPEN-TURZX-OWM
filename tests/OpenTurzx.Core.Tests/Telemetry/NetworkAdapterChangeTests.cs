// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// T1241: the total speed is the sum of per-adapter differences, so an adapter that comes or goes makes no peak.
public sealed class NetworkAdapterChangeTests
{
    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; set; }
        public long DedicatedUsedMb => 0;
    }

    private sealed class Adapter : INetInterface
    {
        public Adapter(string name, long received)
        {
            Name = name;
            BytesReceived = received;
        }

        public string Name { get; }
        public bool IsUp => true;
        public bool IsLoopback => false;
        public bool IsTunnel => false;
        public long BytesReceived { get; set; }
        public long BytesSent => BytesReceived / 2;
    }

    private sealed class Adapters : INetInterfaces
    {
        public List<INetInterface> Items { get; } = new();
        public IReadOnlyList<INetInterface> Interfaces => Items;
    }

    private readonly Clock _clock = new();
    private readonly Adapters _adapters = new();
    private readonly Adapter _lan = new("LAN", 1_000_000);
    private readonly Adapter _wifi = new("Wi-Fi", 50_000_000_000);

    private double Next(NetProvider net, long lanBytes, string sub = "")
    {
        _clock.MonotonicMs += 1000;
        _lan.BytesReceived += lanBytes;
        return Assert.IsType<double>(net.Read("net.down", sub));
    }

    [Fact]
    public void AdapterWithLargeCounters_Appears_NoPeak()
    {
        _adapters.Items.Add(_lan);
        var net = new NetProvider(_clock, _adapters);
        net.Read("net.down", "");

        _adapters.Items.Add(_wifi);
        Assert.Equal(100.0, Next(net, 102_400), 3);

        _wifi.BytesReceived += 51_200;
        Assert.Equal(150.0, Next(net, 102_400), 3);
    }

    [Fact]
    public void Adapter_Disappears_OthersKeepTheirSpeed()
    {
        _adapters.Items.Add(_lan);
        _adapters.Items.Add(_wifi);
        var net = new NetProvider(_clock, _adapters);
        net.Read("net.down", "");

        _adapters.Items.Remove(_wifi);
        Assert.Equal(100.0, Next(net, 102_400), 3);
    }

    [Fact]
    public void Adapter_ComesBack_NoPeak()
    {
        _adapters.Items.Add(_lan);
        _adapters.Items.Add(_wifi);
        var net = new NetProvider(_clock, _adapters);
        net.Read("net.down", "");
        _adapters.Items.Remove(_wifi);
        Next(net, 0);

        _wifi.BytesReceived += 900_000_000;
        _adapters.Items.Add(_wifi);
        Assert.Equal(100.0, Next(net, 102_400), 3);
    }

    [Fact]
    public void CounterReset_DoesNotHideOtherAdapters()
    {
        _adapters.Items.Add(_lan);
        _adapters.Items.Add(_wifi);
        var net = new NetProvider(_clock, _adapters);
        net.Read("net.down", "");

        _wifi.BytesReceived = 0;
        Assert.Equal(100.0, Next(net, 102_400), 3);
    }

    [Fact]
    public void NamedAdapter_KeepsItsSpeed()
    {
        _adapters.Items.Add(_lan);
        _adapters.Items.Add(_wifi);
        var net = new NetProvider(_clock, _adapters);
        net.Read("net.down", "LAN");

        Assert.Equal(100.0, Next(net, 102_400, "LAN"), 3);
    }
}
