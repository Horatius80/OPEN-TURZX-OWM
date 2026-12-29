// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S25 net.adapters seam via System.Net.NetworkInformation (no WMI). Read lazily once, never throws.
// Shortcut (Ponytail): IsVirtual is a name/description keyword heuristic, not a driver-level check.
public sealed class WindowsNetAdapters : INetAdapters
{
    private static readonly string[] VirtualMarkers =
        { "Virtual", "Hyper-V", "VMware", "VirtualBox", "WAN Miniport", "Loopback", "Bluetooth" };

    private sealed record Adapter(string Name, string? Description, bool IsUp, bool IsLoopback, bool IsTunnel,
        bool IsVirtual, long SpeedBps, string? Id, string? Mac) : INetAdapter;

    private readonly Lazy<IReadOnlyList<INetAdapter>> _adapters = new(Read);

    public IReadOnlyList<INetAdapter> Adapters => _adapters.Value;

    private static bool Has(string? s, string m) => s != null && s.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0;

    private static IReadOnlyList<INetAdapter> Read()
    {
        var list = new List<INetAdapter>();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (Exception) { return list; }
        foreach (var n in nics)
        {
            try
            {
                string name = n.Name ?? "", desc = n.Description ?? "";
                bool loop = n.NetworkInterfaceType == NetworkInterfaceType.Loopback || Has(name, "Loopback") || Has(desc, "Loopback");
                bool virt = false;
                foreach (var m in VirtualMarkers) if (Has(desc, m) || Has(name, m)) { virt = true; break; }
                long speed = 0;
                try { speed = n.Speed; } catch (Exception) { }
                string? mac = null;
                try { var m = n.GetPhysicalAddress().ToString(); mac = m.Length == 0 ? null : m; } catch (Exception) { }
                string? id = string.IsNullOrEmpty(n.Id) ? null : n.Id;
                list.Add(new Adapter(name, string.IsNullOrWhiteSpace(desc) ? null : desc,
                    n.OperationalStatus == OperationalStatus.Up, loop,
                    n.NetworkInterfaceType == NetworkInterfaceType.Tunnel, virt, speed < 0 ? 0 : speed, id, mac));
            }
            catch (Exception) { }
        }
        return list;
    }
}
