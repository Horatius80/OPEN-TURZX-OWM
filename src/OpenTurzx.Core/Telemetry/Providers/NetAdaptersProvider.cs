// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenTurzx.Core.Telemetry.Providers;

// S25 sec 2 net.adapters: one "Name · Description · SpeedBps" line per UP physical adapter. Internal key (no catalogue row).
public sealed class NetAdaptersProvider : ITelemetryProvider
{
    private const long RefreshMs = 5000;
    private readonly INetAdapters _source;
    private readonly ITimeSource? _time;
    private long? _readAt;
    private string? _cache;

    public NetAdaptersProvider(INetAdapters source, ITimeSource? time = null)
    {
        _source = source;
        _time = time;
    }

    public string Id => "P-NET-ADAPTERS";
    public IReadOnlyList<ProviderKey> Keys { get; } = new[] { new ProviderKey("net.adapters", 0) };
    public bool NeedsAdmin => false;
    public bool IsRing0 => false;
    public ProbeResult Probe() => new(true, string.Empty);
    public void Init() { }

    public object? Read(string key, string sub)
    {
        if (key != "net.adapters") return null;
        long now = _time?.MonotonicMs ?? Environment.TickCount64;
        if (_readAt is not { } at || now - at >= RefreshMs)
        {
            _readAt = now;
            // A failed read leaves the last good list; the next attempt is 5 s later.
            try { _cache = Build(); }
            catch (Exception) { return _cache; }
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
        // "" after a list existed: null would keep the removed adapters shown until the engine calls them stale.
        if (lines.Count == 0) return _cache is null ? null : string.Empty;
        return string.Join("\n", lines);
    }

    public void Dispose() { }
}
