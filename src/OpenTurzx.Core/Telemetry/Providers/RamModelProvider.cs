// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Telemetry.Providers;

// S24 RAM header design (CEO 2026-11-18). Serves ram.model.
// Target: ram.model = RamModelText.Format(TotalGb, SmbiosType, SpeedsMts), seam read once and cached.
public interface IMemoryModuleInfo
{
    // installed physical RAM in GB (null = unknown)
    double? TotalGb { get; }
    // SMBIOS memory type code (null = unknown)
    int? SmbiosType { get; }
    // ConfiguredClockSpeed / Speed values in MT/s
    IReadOnlyList<int> SpeedsMts { get; }
    // SMBIOS Type 17 modules (default empty so simple fakes compile)
    IReadOnlyList<RamModule> Modules => Array.Empty<RamModule>();
}

public sealed class RamModelProvider : ITelemetryProvider
{
    private readonly IMemoryModuleInfo _info;

    public RamModelProvider(IMemoryModuleInfo info) => _info = info;

    public string Id => "P-WMI-RAM";
    public IReadOnlyList<ProviderKey> Keys { get; } = new[] { new ProviderKey("ram.model", 0), new ProviderKey("ram.modules", 0), new ProviderKey("ram.parts", 0) };
    public bool NeedsAdmin => false;
    public bool IsRing0 => false;
    public ProbeResult Probe() => new(true, string.Empty);
    public void Init() { }

    private string? _text;
    private string? _modules;
    private string? _parts;
    private bool _read;

    public object? Read(string key, string sub)
    {
        if (key != "ram.model" && key != "ram.modules" && key != "ram.parts") return null;
        if (!_read)
        {
            _text = RamModelText.Format(_info.TotalGb, _info.SmbiosType, _info.SpeedsMts);
            var lines = RamModuleLines.Lines(_info.Modules);
            _modules = lines.Count == 0 ? null : string.Join("\n", lines);
            var parts = new List<string>();
            foreach (var m in _info.Modules)
                if (m.PartNumber is string pn && !parts.Contains(pn)) parts.Add(pn);
            _parts = parts.Count == 0 ? null : string.Join("\n", parts);
            _read = true;
        }
        return key == "ram.modules" ? _modules : key == "ram.parts" ? _parts : _text;
    }

    public void Dispose() { }
}
