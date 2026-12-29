// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Text;

namespace OpenTurzx.Core.Telemetry;

// S24 Step 1: pure parser of a RawSMBIOSData blob (GetSystemFirmwareTable 'RSMB') -> Type 17 modules.
public static class SmbiosMemory
{
    public static IReadOnlyList<RamModule> Parse(byte[]? rsmb)
    {
        var result = new List<RamModule>();
        if (rsmb is null) return result;
        var pos = 8; // skip RawSMBIOSData header
        while (pos + 4 <= rsmb.Length)
        {
            int type = rsmb[pos], len = rsmb[pos + 1];
            if (len < 4 || pos + len > rsmb.Length) break; // garbage or truncated formatted area
            var strStart = pos + len;
            var end = strStart; // string set ends with 00 00
            while (end + 1 < rsmb.Length && !(rsmb[end] == 0 && rsmb[end + 1] == 0)) end++;
            if (end + 1 >= rsmb.Length) end = rsmb.Length; // unterminated: parse what exists
            if (type == 17 && ReadModule(rsmb, pos, len, strStart, end) is { } m) result.Add(m);
            if (type == 127) break;
            pos = end + 2;
        }
        return result;
    }

    private static RamModule? ReadModule(byte[] b, int pos, int len, int strStart, int strEnd)
    {
        if (len < 0x13) return null;
        int size = U16(b, pos, len, 0x0C);
        if (size == 0) return null; // empty slot
        double mb = size == 0x7FFF ? U32(b, pos, len, 0x1C)
            : (size & 0x8000) != 0 ? (size & 0x7FFF) / 1024.0 : size;
        int speed = U16(b, pos, len, 0x20);
        if (speed == 0) speed = U16(b, pos, len, 0x15);
        var maker = Str(b, strStart, strEnd, len > 0x17 ? b[pos + 0x17] : 0);
        if (maker is not null && maker.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) maker = null;
        var pn = Str(b, strStart, strEnd, len > 0x1A ? b[pos + 0x1A] : 0);
        return new RamModule(maker, mb / 1024.0, b[pos + 0x12], speed > 0 ? speed : null, pn);
    }

    private static int U16(byte[] b, int pos, int len, int off) =>
        off + 2 <= len ? b[pos + off] | b[pos + off + 1] << 8 : 0;

    private static long U32(byte[] b, int pos, int len, int off) =>
        off + 4 <= len ? BitConverter.ToUInt32(b, pos + off) : 0;

    // 1-based string index into the 00-separated set; blank -> null.
    private static string? Str(byte[] b, int start, int end, int index)
    {
        if (index == 0) return null;
        var p = start;
        for (var i = 1; p < end; i++)
        {
            var e = p;
            while (e < end && b[e] != 0) e++;
            if (i == index)
            {
                var s = Encoding.ASCII.GetString(b, p, e - p).Trim();
                return s.Length == 0 ? null : s;
            }
            p = e + 1;
        }
        return null;
    }
}
