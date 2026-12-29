// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Telemetry;

// Fixed-capacity sample ring (S06 4 History). Not thread-safe; the engine locks around it.
internal sealed class HistoryRing
{
    private readonly List<object?> _items = new();

    public HistoryRing(int capacity) => Capacity = Clamp(capacity);

    public int Capacity { get; private set; }

    public static int Clamp(int capacity) => Math.Clamp(capacity, 2, 512);

    public void SetCapacity(int capacity)
    {
        Capacity = Clamp(capacity);
        Trim();
    }

    public void Add(object? sample)
    {
        _items.Add(sample);
        Trim();
    }

    // Min(n, stored) newest samples, oldest first.
    public IReadOnlyList<object?> Newest(int n)
    {
        int take = Math.Min(Math.Max(n, 0), _items.Count);
        return _items.GetRange(_items.Count - take, take);
    }

    private void Trim()
    {
        if (_items.Count > Capacity)
            _items.RemoveRange(0, _items.Count - Capacity);
    }
}
