// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenTurzx.Core.Telemetry.Providers.Windows;

namespace OpenTurzx.Core.Telemetry.Providers;

// S25 sec 2 disk.info: "model|bus|totalBytes", sub = drive letter. Internal key (no catalogue row).
public sealed class DiskInfoProvider : ITelemetryProvider
{
    private readonly IDiskVolumes _source;
    private Dictionary<char, string>? _cache;
    private bool _readFailed;

    public DiskInfoProvider(IDiskVolumes source) => _source = source;

    public string Id => "P-DISK-INFO";
    public IReadOnlyList<ProviderKey> Keys { get; } = new[] { new ProviderKey("disk.info", 0) };
    public bool NeedsAdmin => false;
    public bool IsRing0 => false;
    public ProbeResult Probe() => new(true, string.Empty);
    public void Init() { }

    public object? Read(string key, string sub)
    {
        if (key != "disk.info" || string.IsNullOrWhiteSpace(sub)) return null;
        var letter = char.ToUpperInvariant(sub.Trim()[0]);
        try
        {
            _cache ??= Build();
            return _cache.TryGetValue(letter, out var v) ? v : null;
        }
        catch (Exception ex)
        {
            if (!_readFailed)
            {
                _readFailed = true;
                System.Diagnostics.Trace.TraceWarning("disk.info unavailable: " + ex.GetType().Name);
            }
            return null;
        }
    }

    private Dictionary<char, string> Build()
    {
        var map = new Dictionary<char, string>();
        foreach (var v in _source.Volumes)
        {
            if (string.IsNullOrEmpty(v.Letter)) continue;
            map[char.ToUpperInvariant(v.Letter[0])] = string.Join("|",
                v.Model?.Trim() ?? string.Empty, Token(v.Bus) ?? string.Empty,
                v.TotalBytes.ToString(CultureInfo.InvariantCulture),
                v.DiskNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                v.VolumeSerial?.Trim() ?? string.Empty);
        }
        return map;
    }

    private static string? Token(DiskBusType b) => b switch
    {
        DiskBusType.NVMe => "NVMe",
        DiskBusType.Sata => "SATA",
        DiskBusType.Ata => "ATA",
        DiskBusType.Sas => "SAS",
        DiskBusType.Scsi => "SCSI",
        DiskBusType.Raid => "RAID",
        _ => null,
    };

    public void Dispose() { }
}
