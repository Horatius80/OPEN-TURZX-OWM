// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S25 sec 2 (RED): net.adapters, multi-line text, one line per UP adapter, in seam order.
// Line = "name|description|bitsPerSecond" (CEO 2026-11-19). Empty part = unknown (description null/blank, speed 0).
// bitsPerSecond = invariant integer bits/s; VM formats "2,5 Gb/s".
// Excluded: down, loopback, tunnel, virtual. No up adapter -> null (row hidden).
// Static: adapter list read once per provider lifetime. Fakes only, no hardware, headless.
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
        public IReadOnlyList<INetAdapter> Adapters
        {
            get
            {
                Reads++;
                return Items;
            }
        }
    }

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
    public void Read_ReadsAdaptersOnce_StaticPartsCached()
    {
        var (provider, source) = Make(new FakeAdapter("Ethernet", "Intel(R) Ethernet Controller (3) I225-V", true, false, false, false, 2500000000L));

        var first = provider.Read("net.adapters", "");
        var second = provider.Read("net.adapters", "");

        Assert.Equal("Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000||", first);
        Assert.Equal(first, second);
        Assert.Equal(1, source.Reads);
    }
}
