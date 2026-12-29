// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Text.RegularExpressions;

namespace OpenTurzx.Core.Telemetry;

// S22 sec 4: pure Short-names transform for CPU/GPU model strings.
public static class ModelNameShortener
{
    private static readonly Regex GenPrefix = new(@"^\s*\d+(st|nd|rd|th)\s+Gen\s+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Marks = new(@"\((R|TM)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Clock = new(@"@\s*[\d.]+\s*GHz", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CoreCount = new(@"\b\d+-Core\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Dropped = new(@"\b(Core|GeForce|Radeon|Processor|Graphics)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SeriesDash = new(@"\b([A-Za-z]+\d*)-(\d)", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    public static string Shorten(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return name ?? "";
        string s = Clock.Replace(Marks.Replace(GenPrefix.Replace(name, ""), ""), "");
        string clean = Spaces.Replace(s, " ").Trim();
        s = SeriesDash.Replace(CoreCount.Replace(s, ""), "$1 $2");
        s = Spaces.Replace(Dropped.Replace(s, ""), " ").Trim();
        // Vendor-only result (no model): keep the name minus (R)/(TM).
        return s.Contains(' ') ? s : clean;
    }
}
