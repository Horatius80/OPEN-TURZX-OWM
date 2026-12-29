// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.Text;

namespace OpenTurzx.Core.Render;

/// <summary>S03 sec 3.8 value formatting.</summary>
public static class ValueFormatter
{
    public const string Placeholder = "--";

    // decimals null = 0 until S06 defines per-key defaults.
    public static string Format(double? value, int? decimals, string? unit, bool showUnit, bool fahrenheit)
    {
        if (value is null) return Placeholder;
        var v = value.Value;
        if (fahrenheit)
        {
            v = v * 9.0 / 5.0 + 32.0;
            if (showUnit) unit = "\u00B0F";
        }
        var d = Math.Clamp(decimals ?? 0, 0, 15);
        var rounded = Math.Round(v, d, MidpointRounding.AwayFromZero);
        var text = rounded.ToString("F" + d, CultureInfo.InvariantCulture);
        if (text.StartsWith("-", StringComparison.Ordinal) && rounded == 0) text = text.Substring(1);
        return showUnit && !string.IsNullOrEmpty(unit) ? text + unit : text;
    }
}

/// <summary>S03 sec 3.9 date/time patterns.</summary>
public static class DateFormatter
{
    public static string Format(string pattern, DateTime time, CultureInfo culture)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var i = 0;
        while (i < pattern.Length)
        {
            var c = pattern[i];
            if (c == '\'')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '\'') { sb.Append('\''); i += 2; continue; }
                i++;
                while (i < pattern.Length && pattern[i] != '\'')
                {
                    sb.Append(pattern[i]);
                    i++;
                }
                i++; // closing quote (or end)
                continue;
            }
            var n = 1;
            while (i + n < pattern.Length && pattern[i + n] == c) n++;
            string? token = c switch
            {
                'y' when n >= 4 => time.Year.ToString("D4", inv),
                'y' when n >= 2 => (time.Year % 100).ToString("D2", inv),
                'M' when n >= 4 => culture.DateTimeFormat.GetMonthName(time.Month),
                'M' when n == 3 => culture.DateTimeFormat.GetAbbreviatedMonthName(time.Month),
                'M' when n == 2 => time.Month.ToString("D2", inv),
                'M' => time.Month.ToString(inv),
                'd' when n >= 4 => culture.DateTimeFormat.GetDayName(time.DayOfWeek),
                'd' when n == 3 => culture.DateTimeFormat.GetAbbreviatedDayName(time.DayOfWeek),
                'd' when n == 2 => time.Day.ToString("D2", inv),
                'd' => time.Day.ToString(inv),
                'H' when n >= 2 => time.Hour.ToString("D2", inv),
                'H' => time.Hour.ToString(inv),
                'h' when n >= 2 => Hour12(time).ToString("D2", inv),
                'h' => Hour12(time).ToString(inv),
                'm' when n >= 2 => time.Minute.ToString("D2", inv),
                'm' => time.Minute.ToString(inv),
                's' when n >= 2 => time.Second.ToString("D2", inv),
                's' => time.Second.ToString(inv),
                't' when n >= 2 => time.Hour < 12 ? "AM" : "PM",
                'w' when n == 1 => ((int)time.DayOfWeek).ToString(inv),
                'f' when n == 3 => time.Millisecond.ToString("D3", inv),
                _ => null,
            };
            if (token is null) { sb.Append(c, n); }
            else { sb.Append(token); }
            i += n;
        }
        return sb.ToString();
    }

    private static int Hour12(DateTime t) => t.Hour % 12 == 0 ? 12 : t.Hour % 12;
}
