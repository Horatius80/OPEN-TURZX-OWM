// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers.Windows;

namespace OpenTurzx.Core.Telemetry.Providers;

// S06 3.2 cpu.model, 3.3 safe-mode list. Registry processor name, trimmed, interior space runs collapsed to one space.
// No admin, no ring-0, serves in safe mode.
public sealed class CpuModelProvider : ITelemetryProvider
{
    private readonly IProcessorName _name;

    public CpuModelProvider(IProcessorName name) => _name = name;

    public string Id => "P-REG-CPU";
    public IReadOnlyList<ProviderKey> Keys { get; } = new[] { new ProviderKey("cpu.model", 0), new ProviderKey("cpu.model.full", 0) };
    public bool NeedsAdmin => false;
    public bool IsRing0 => false;
    public ProbeResult Probe() => new(true, string.Empty);
    public void Init() { }

    public object? Read(string key, string sub)
    {
        string? raw;
        try { raw = _name.Read(); } catch { return null; }
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return string.Join(" ", raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public void Dispose() { }
}
