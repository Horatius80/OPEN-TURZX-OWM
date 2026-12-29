// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenTurzx.Core.Telemetry;

// shortcut: vendor part-number heuristics, extend map when users report other makers
public static class RamRatedSpeed
{
    private static readonly Regex GSkill = new(@"^F\d-(\d{4})", RegexOptions.CultureInvariant);
    private static readonly Regex Corsair = new(@"^CM\w+?(\d{4})C\d{2}", RegexOptions.CultureInvariant);
    private static readonly Regex Kingston = new(@"^KF(\d{3})C", RegexOptions.CultureInvariant);

    public static int? FromPartNumber(string? pn)
    {
        if (string.IsNullOrWhiteSpace(pn)) return null;
        pn = pn.Trim();
        if (GSkill.Match(pn) is { Success: true } g) return Parse(g);
        if (Corsair.Match(pn) is { Success: true } c) return Parse(c);
        if (Kingston.Match(pn) is { Success: true } k) return Parse(k) % 100 * 100; // KF548 -> 4800, KF560 -> 6000
        return null;
    }

    private static int Parse(Match m) => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
}
