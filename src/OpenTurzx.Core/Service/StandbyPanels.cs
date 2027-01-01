// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.Core.Service;

// Panels held open by the standby service. Not thread safe: the caller serializes access.
public sealed class StandbyPanels : IDelay
{
    private const int SliceMs = 100;
    private readonly Dictionary<string, (IDeviceLink Link, string PanelName)> _links = new(StringComparer.Ordinal);
    private readonly HashSet<string> _proven = new(StringComparer.Ordinal);
    private readonly int _brightness;
    private readonly Action<int> _sleep;
    private Func<bool>? _stop;
    private int _expected;
    private bool _failed;

    public StandbyPanels(int brightnessPercent, Action<int>? sleep = null)
    {
        _brightness = brightnessPercent;
        _sleep = sleep ?? Thread.Sleep;
    }

    public IReadOnlyDictionary<string, (IDeviceLink Link, string PanelName)> Links => _links;

    // Scans only when a panel is missing. True = opened something.
    public bool Refresh(Func<IReadOnlyList<DeviceCandidate>> scan, Func<DeviceCandidate, IDeviceLink> create, Func<bool> stop)
    {
        if (_links.Count > 0 && !_failed && _proven.Count >= _expected) return false;

        var found = scan();
        _failed = false;
        bool opened = false;
        _stop = stop;
        try
        {
            foreach (var cand in found)
            {
                string key = $"{cand.Transport}:{cand.Address}";
                if (_links.ContainsKey(key)) continue;
                if (stop()) break;

                IDeviceLink? link = null;
                try
                {
                    link = create(cand);
                    if (link.Open())
                    {
                        link.SetBrightness(_brightness);
                        _links[key] = (link, (link as IDeviceIdentity)?.PanelName ?? "88inch");
                        opened = true;
                        continue;
                    }
                }
                catch { }

                // A failed open may still hold the port.
                Close(link);
                _failed = true;
            }
        }
        finally
        {
            _stop = null;
        }
        return opened;
    }

    // A frame reached the panel, so it is expected to stay.
    public void Sent(string key)
    {
        if (!_links.ContainsKey(key)) return;
        _proven.Add(key);
        _expected = Math.Max(_expected, _proven.Count);
    }

    public void Drop(string key)
    {
        _proven.Remove(key);
        if (_links.Remove(key, out var entry)) Close(entry.Link);
    }

    public void CloseAll()
    {
        foreach (var entry in _links.Values) Close(entry.Link);
        _links.Clear();
        _proven.Clear();
        _expected = 0;
        _failed = false;
    }

    // While opening, long transport pauses end soon after a claim or service stop.
    public void Sleep(int ms)
    {
        var stop = _stop;
        if (stop is null)
        {
            _sleep(ms);
            return;
        }

        do
        {
            if (stop()) throw new OperationCanceledException();
            int slice = Math.Min(ms, SliceMs);
            _sleep(slice);
            ms -= slice;
        }
        while (ms > 0);
    }

    private static void Close(IDeviceLink? link)
    {
        try { link?.Close(); } catch { }
    }
}
