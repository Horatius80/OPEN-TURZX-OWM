// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenTurzx.Core.Settings;

// One valid schedule row: minutes since midnight; DimPercent null = action off (S02 sec 4).
public sealed record ScheduleRow(int FromMinute, int ToMinute, int? DimPercent);

// Single reader of devices.json `schedule` (S09 DD3): [{from:"HH:mm", to:"HH:mm", action:"off"|"dim", percent}].
// Invalid rows are skipped and counted.
public static class ScheduleRows
{
    public static List<ScheduleRow> Parse(JsonNode? node, out int invalid)
    {
        invalid = 0;
        var rows = new List<ScheduleRow>();
        if (node is not JsonArray arr) return rows;
        foreach (JsonNode? item in arr)
        {
            if (item is not JsonObject o || !TryMinute(o["from"], out int from) || !TryMinute(o["to"], out int to)) { invalid++; continue; }
            string? action = o["action"] is JsonValue a && a.TryGetValue(out string? av) ? av : null;
            if (string.Equals(action, "off", StringComparison.OrdinalIgnoreCase)) rows.Add(new ScheduleRow(from, to, null));
            else if (string.Equals(action, "dim", StringComparison.OrdinalIgnoreCase)
                && o["percent"] is JsonValue pv && pv.TryGetValue(out int pct) && pct >= 0 && pct <= 100)
                rows.Add(new ScheduleRow(from, to, pct));
            else invalid++;
        }
        return rows;
    }

    private static bool TryMinute(JsonNode? n, out int minute)
    {
        minute = 0;
        if (n is JsonValue v && v.TryGetValue(out string? t)
            && TimeSpan.TryParseExact(t, @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan ts) && ts < TimeSpan.FromHours(24))
        { minute = (int)ts.TotalMinutes; return true; }
        return false;
    }
}
