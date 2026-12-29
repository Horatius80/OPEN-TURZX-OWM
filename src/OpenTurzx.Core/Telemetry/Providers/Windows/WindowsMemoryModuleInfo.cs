// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S24 Step 1: SMBIOS (RSMB firmware table) memory module reader. Read once lazily, cached, never throws.
public sealed partial class WindowsMemoryModuleInfo : IMemoryModuleInfo
{
    private const uint Rsmb = 0x52534D42; // 'RSMB'

    [LibraryImport("kernel32.dll", EntryPoint = "GetSystemFirmwareTable")]
    private static partial uint GetSystemFirmwareTable(uint signature, uint tableId, byte[]? buffer, uint size);

    private readonly object _gate = new();
    private IReadOnlyList<RamModule>? _modules;
    private bool _totalRead;
    private double? _total;

    public IReadOnlyList<RamModule> Modules
    {
        get
        {
            lock (_gate) return _modules ??= Load();
        }
    }

    public double? TotalGb
    {
        get
        {
            lock (_gate)
            {
                if (_totalRead) return _total;
                _totalRead = true;
                try
                {
                    long mb = new WindowsRamInfo().InstalledMb;
                    if (mb > 0) { _total = mb / 1024.0; return _total; }
                }
                catch { }
                var mods = _modules ??= Load();
                _total = mods.Count > 0 ? mods.Sum(m => m.CapacityGb) : null;
                return _total;
            }
        }
    }

    public int? SmbiosType => Modules.Count > 0 ? Modules[0].SmbiosType : null;

    public IReadOnlyList<int> SpeedsMts =>
        Modules.Where(m => m.SpeedMts.HasValue).Select(m => m.SpeedMts!.Value).ToList();

    private static IReadOnlyList<RamModule> Load()
    {
        try
        {
            uint size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
            if (size == 0) return Array.Empty<RamModule>();
            var buf = new byte[size];
            uint got = GetSystemFirmwareTable(Rsmb, 0, buf, size);
            if (got == 0 || got > size) return Array.Empty<RamModule>();
            if (got < size) Array.Resize(ref buf, (int)got);
            return SmbiosMemory.Parse(buf);
        }
        catch { return Array.Empty<RamModule>(); }
    }
}
