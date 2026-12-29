// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Text.RegularExpressions;

namespace OpenTurzx.App.ViewModels;

// Splits a full CPU/GPU model string onto 2 readable lines for the Long-name Info header (keeps full model details).
public static partial class ModelNameLines
{
    [GeneratedRegex(@"\((R|TM)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Marks();

    // e.g. "AMD Ryzen 9 9950X 16-Core Processor" -> ("AMD Ryzen 9 9950X", "16-Core Processor")
    // e.g. "Intel Core i7-12700K CPU @ 3.60GHz" -> ("Intel Core i7-12700K", "CPU @ 3.60GHz")
    [GeneratedRegex(@"^(.+?)\s+(\d+-Core(?:\s+Processor)?|CPU\s*@.*|Processor)$", RegexOptions.IgnoreCase)]
    private static partial Regex CpuSuffix();

    [GeneratedRegex(@"^(.*?\b(?:Core(?:\s+Ultra)?\s+(?:i?\d)|Ryzen (?:Threadripper |PRO )?\d|Radeon|GeForce|Arc))[ -](.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Family();

    [GeneratedRegex(@"^(NVIDIA|Nvidia|AMD|Intel) (.+)$")]
    private static partial Regex Vendor();

    public static (string L1, string L2) Split(string? name)
    {
        var s = string.Join(' ', Marks().Replace(name ?? string.Empty, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        var m = CpuSuffix().Match(s);
        if (!m.Success)
        {
            m = Family().Match(s);
        }

        if (!m.Success)
        {
            m = Vendor().Match(s);
        }

        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : (s, string.Empty);
    }
}
