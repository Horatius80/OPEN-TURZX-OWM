// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenTurzx.Core.Telemetry;

// S24 RAM details popup: "<count>× <maker> <cap> GiB <type> <speed>" per identical module group.
public sealed record RamModule(string? Maker, double CapacityGb, int? SmbiosType, int? SpeedMts, string? PartNumber = null);

public static class RamModuleLines
{
    // JEDEC manufacturer id: continuation byte + id byte (first 4 hex chars of the SMBIOS value).
    private static readonly Dictionary<string, string> Jedec = new(StringComparer.OrdinalIgnoreCase)
    {
        ["04CD"] = "G.SKILL", ["029E"] = "Corsair", ["0198"] = "Kingston", ["00CE"] = "Samsung",
        ["80AD"] = "SK hynix", ["802C"] = "Micron", ["859B"] = "Crucial", ["04EF"] = "TeamGroup",
        ["04CB"] = "ADATA", ["8502"] = "Patriot",
    };

    public static IReadOnlyList<string> Lines(IReadOnlyList<RamModule> modules) =>
        modules
            .GroupBy(m => (MakerName(m.Maker), m.CapacityGb, m.SmbiosType, m.SpeedMts, Rated(m)))
            .Select(g =>
            {
                var (maker, cap, type, speed, rated) = g.Key;
                var parts = new List<string> { g.Count().ToString(CultureInfo.InvariantCulture) + "×" };
                if (maker is not null) parts.Add(maker);
                // Type name comes from RamModelText's map: "0G DDR5" -> "DDR5".
                var typeName = RamModelText.Format(0, type, null)!.Split(' ').Skip(1).FirstOrDefault();
                parts.Add(Math.Round(cap, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + " GiB");
                if (typeName is not null) parts.Add(typeName);
                if (speed is > 0) parts.Add(speed.Value.ToString(CultureInfo.InvariantCulture));
                if (rated is not null) parts.Add("{rated:" + rated.Value.ToString(CultureInfo.InvariantCulture) + "}");
                return string.Join(' ', parts);
            })
            .ToList();

    private static int? Rated(RamModule m) =>
        RamRatedSpeed.FromPartNumber(m.PartNumber) is int r && r > (m.SpeedMts ?? 0) ? r : null;

    public static string? MakerName(string? raw)
    {
        var s = raw?.Trim();
        if (string.IsNullOrEmpty(s) || s.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Undefined", StringComparison.OrdinalIgnoreCase)) return null;
        var hex = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s[2..] : s;
        if ((hex.Length is >= 4 and <= 16 && hex.Length % 2 == 0) && hex.All(Uri.IsHexDigit))
            return Jedec.TryGetValue(hex[..4], out var name) ? name : null;
        return s;
    }
}
