// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Text;

namespace OpenTurzx.Core.Localization;

// S10 sec 4 item 3: pseudo-locale transform of English values.
internal static class PseudoLocale
{
    public const string Tag40 = "x-pseudo";
    public const string Tag100 = "x-pseudo-200";

    private const string From = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const string To = "ÀßÇÐÉFGHÍJKLMÑÖPQRŠTÜVWXÝŽàbçdéfghíjklmñöpqrštüvwxýž";

    public static bool IsPseudoTag(string tag) =>
        string.Equals(tag, Tag40, StringComparison.OrdinalIgnoreCase)
        || string.Equals(tag, Tag100, StringComparison.OrdinalIgnoreCase);

    public static string Canonical(string tag) =>
        string.Equals(tag, Tag100, StringComparison.OrdinalIgnoreCase) ? Tag100 : Tag40;

    public static string Transform(string tag, string value)
    {
        var pct = string.Equals(tag, Tag100, StringComparison.OrdinalIgnoreCase) ? 1.0 : 0.4;
        var pad = (int)Math.Ceiling(value.Length * pct);
        var sb = new StringBuilder(value.Length + pad + 2);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '{')
            {
                if (i + 1 < value.Length && value[i + 1] == '{') { sb.Append("{{"); i++; continue; }
                var end = value.IndexOf('}', i);
                if (end > i) { sb.Append(value, i, end - i + 1); i = end; continue; }
            }
            else if (c == '}' && i + 1 < value.Length && value[i + 1] == '}') { sb.Append("}}"); i++; continue; }
            else if (c == '&' && i + 1 < value.Length)
            {
                sb.Append(c).Append(value[i + 1]); i++; continue;
            }
            var idx = From.IndexOf(c);
            sb.Append(idx >= 0 ? To[idx] : c);
        }
        var s = sb.ToString();
        var cut = s.Length;
        while (cut > 0 && (s[cut - 1] == '.' || s[cut - 1] == '?' || s[cut - 1] == '!' || s[cut - 1] == '…' || s[cut - 1] == ':')) cut--;
        return "[" + s.Substring(0, cut) + new string('~', pad) + s.Substring(cut) + "]";
    }
}
