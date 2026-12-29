// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// T11e2 RED: the Settings netcard list must contain only adapters the reader can match (Up, IPv4-capable, not loopback/tunnel).
// Read-only OS enumeration, no side effects.
public sealed class NetcardListMatchableTests
{
    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; set; }
        public long DedicatedUsedMb { get; }
    }

    private sealed class Nic : INetInterface
    {
        private readonly Clock _clock;
        private readonly double _rxPerMs;
        public Nic(Clock clock, string name, bool up, double rxPerMs) { _clock = clock; Name = name; IsUp = up; _rxPerMs = rxPerMs; }
        public string Name { get; }
        public bool IsUp { get; }
        public bool IsLoopback => false;
        public bool IsTunnel => false;
        public long BytesReceived => (long)(_rxPerMs * _clock.MonotonicMs);
        public long BytesSent => BytesReceived / 2;
    }

    private sealed class Ifs : INetInterfaces
    {
        public List<INetInterface> Items { get; } = new();
        public IReadOnlyList<INetInterface> Interfaces => Items;
    }

    // Same predicate as the Adapters.cs combo source after T11e2 (Up && !Loopback && !Tunnel) over the production seam.
    private static string[] ComboNames() => new WindowsNetInterfaces().Interfaces
        .Where(i => i.IsUp && !i.IsLoopback && !i.IsTunnel).Select(i => i.Name).ToArray();

    [Fact]
    public void ComboNames_AreAllUpAndIPv4Capable_OnRealOs()
    {
        if (!OperatingSystem.IsWindows()) return;
        var os = NetworkInterface.GetAllNetworkInterfaces();
        var offenders = new List<string>();
        int checkedCount = 0;
        foreach (string name in ComboNames())
        {
            checkedCount++;
            var matches = os.Where(n => string.Equals(n.Name, name, StringComparison.Ordinal)).ToList();
            // A name is acceptable only if every OS entry carrying it is Up and IPv4-capable (no filter-binding twin).
            foreach (var n in matches)
            {
                bool up = n.OperationalStatus == OperationalStatus.Up;
                bool v4 = n.Supports(NetworkInterfaceComponent.IPv4);
                if (!up || !v4) offenders.Add($"{name} (Up={up}, IPv4={v4})");
            }
            if (matches.Count == 0) offenders.Add($"{name} (not found in OS list)");
        }
        Assert.True(checkedCount > 0, "no combo names enumerated on this PC");
        Assert.True(offenders.Count == 0, "combo lists non-matchable adapters: " + string.Join("; ", offenders));
    }

    [Fact]
    public void Seam_ListsOnlyIPv4CapableAdapters_OnRealOs()
    {
        if (!OperatingSystem.IsWindows()) return;
        var v4Names = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.Supports(NetworkInterfaceComponent.IPv4)).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var all = new WindowsNetInterfaces().Interfaces.Select(i => i.Name).ToList();
        Assert.NotEmpty(all);
        var bad = all.Where(n => !v4Names.Contains(n)).ToList();
        Assert.True(bad.Count == 0, "seam returns entries without IPv4 stack: " + string.Join("; ", bad));
    }

    [Fact]
    public void NetProvider_SelectedDownAdapter_FallsBackToAuto()
    {
        var clock = new Clock();
        var ifs = new Ifs();
        ifs.Items.Add(new Nic(clock, "Ethernet", true, 1024));
        ifs.Items.Add(new Nic(clock, "Wi-Fi", false, 8192));
        var p = new NetProvider(clock, ifs, _ => "Wi-Fi");
        p.Read("net.down", "");
        clock.MonotonicMs = 1000;
        var v = Assert.IsType<double>(p.Read("net.down", ""));
        Assert.Equal(1000.0, v, 1);
    }
}
