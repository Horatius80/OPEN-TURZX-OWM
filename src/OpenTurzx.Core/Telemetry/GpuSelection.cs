// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.Globalization;
using OpenTurzx.Core.Telemetry.Providers;

namespace OpenTurzx.Core.Telemetry;

// S30: user-selected GPU. SelectedIndex null = Automatic.
public interface IGpuSelection
{
    int? SelectedIndex { get; }
}

public sealed class AutomaticGpuSelection : IGpuSelection
{
    public static readonly AutomaticGpuSelection Instance = new();
    public int? SelectedIndex => null;
}

// S30 shared resolver: numeric sub wins; empty sub = selected index, else first PCIe, else first integrated.
// Returns null for a non-numeric sub or when there are no adapters.
public static class GpuIndexResolver
{
    public static int? Resolve(string sub, IReadOnlyList<IGpuAdapter> adapters, IGpuSelection? selection)
    {
        if (sub.Length > 0)
            return int.TryParse(sub, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;
        if (adapters.Count == 0) return null;
        if (selection?.SelectedIndex is int s && s >= 0 && s < adapters.Count) return s;
        for (var i = 0; i < adapters.Count; i++)
            if (!adapters[i].IsIntegrated) return i;
        return 0;
    }
}
