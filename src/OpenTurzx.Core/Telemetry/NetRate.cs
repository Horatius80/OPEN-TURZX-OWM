// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Core.Telemetry;

// S29: global network rate unit.
public enum NetUnitMode { Bytes, Bits, Bits1024, Bytes1000 }

public static class NetRate
{
    // Input is KiB/s. Bytes: KiB/MiB/GiB per second (1024 steps); Bits: kb/Mb/Gb per second (1000 steps).
    // Bits1024: Kib/Mib/Gib per second (1024 steps); Bytes1000: KB/MB/GB per second (1000 steps).
    public static (double Value, string Unit) Scale(double kib, NetUnitMode mode)
    {
        if (mode == NetUnitMode.Bits)
        {
            var kbit = kib * 8192.0 / 1000.0;
            if (kbit >= 1_000_000.0) return (kbit / 1_000_000.0, "Gb/s");
            if (kbit >= 1000.0) return (kbit / 1000.0, "Mb/s");
            return (kbit, "Kb/s");
        }
        if (mode == NetUnitMode.Bits1024)
        {
            var kibit = kib * 8.0;
            if (kibit > 1024.0 * 1024.0) return (kibit / (1024.0 * 1024.0), "Gib/s");
            if (kibit > 1024.0) return (kibit / 1024.0, "Mib/s");
            return (kibit, "Kib/s");
        }
        if (mode == NetUnitMode.Bytes1000)
        {
            var kb = kib * 1024.0 / 1000.0;
            if (kb >= 1_000_000.0) return (kb / 1_000_000.0, "GB/s");
            if (kb >= 1000.0) return (kb / 1000.0, "MB/s");
            return (kb, "KB/s");
        }
        if (kib > 1024.0 * 1024.0) return (kib / (1024.0 * 1024.0), "GiB/s");
        if (kib > 1024.0) return (kib / 1024.0, "MiB/s");
        return (kib, "KiB/s");
    }
}
