// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenTurzx.Core.Telemetry;

// S24 RAM header design step 1: pure formatter for "<n>G[ <type>][ <speed>]".
// Rules: n = rounded totalGb (null -> null); SMBIOS 24 DDR3, 26 DDR4, 30 LPDDR4, 34 DDR5, 35 LPDDR5,
// other/0/null -> omitted; speed = min of positive speeds, none -> omitted; joined by single spaces.
public static class RamModelText
{
    public static string? Format(double? totalGb, int? smbiosType, IReadOnlyList<int>? speedsMts)
    {
        if (totalGb is null) return null;
        var parts = new List<string>
        {
            Math.Round(totalGb.Value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "G",
        };
        var type = smbiosType switch { 24 => "DDR3", 26 => "DDR4", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => null };
        if (type is not null) parts.Add(type);
        var positive = speedsMts?.Where(v => v > 0).ToList();
        if (positive is { Count: > 0 }) parts.Add(positive.Min().ToString(CultureInfo.InvariantCulture));
        return string.Join(' ', parts);
    }
}
