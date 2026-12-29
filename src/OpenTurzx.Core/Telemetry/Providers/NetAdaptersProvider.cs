// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenTurzx.Core.Telemetry.Providers;

// S25 sec 2 net.adapters: one "Name · Description · SpeedBps" line per UP physical adapter. Internal key (no catalogue row).
public sealed class NetAdaptersProvider : ITelemetryProvider
{
    private readonly INetAdapters _source;
    private bool _loaded;
    private string? _cache;

    public NetAdaptersProvider(INetAdapters source) => _source = source;

    public string Id => "P-NET-ADAPTERS";
    public IReadOnlyList<ProviderKey> Keys { get; } = new[] { new ProviderKey("net.adapters", 0) };
    public bool NeedsAdmin => false;
    public bool IsRing0 => false;
    public ProbeResult Probe() => new(true, string.Empty);
    public void Init() { }

    public object? Read(string key, string sub)
    {
        if (key != "net.adapters") return null;
        if (!_loaded)
        {
            try { _cache = Build(); } catch { _cache = null; }
            _loaded = true;
        }
        return _cache;
    }

    private string? Build()
    {
        var lines = _source.Adapters
            .Where(a => a.IsUp && !a.IsLoopback && !a.IsTunnel && !a.IsVirtual)
            .Select(a =>
            {
                return string.Join("|", a.Name, a.Description?.Trim() ?? string.Empty,
                    a.SpeedBps > 0 ? a.SpeedBps.ToString(CultureInfo.InvariantCulture) : string.Empty,
                    a.Id?.Trim() ?? string.Empty, a.Mac?.Trim() ?? string.Empty);
            }).ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    public void Dispose() { }
}
