// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenTurzx.Core.Library;

public sealed record ThemeListEntry(string ThemeId, string Name, string FilePath, int Width, int Height);
public sealed record DevicePanel(int Width, int Height, int RotationDegrees);
public sealed record ThemeListItem(string ThemeId, string Name, int Number, string Label);
public sealed record RememberedTheme(int? Index, string? Name);
public sealed record ThemeSelectionResult(ThemeListItem? Selected, bool IsEmpty, bool WriteBack);

// S19 sec 4: exact-fit filter (after rotation swap), natural sort, 1-based numbering, prune of missing files.
public static class ThemeListing
{
    public static IReadOnlyList<ThemeListItem> Build(IEnumerable<ThemeListEntry> entries, DevicePanel panel)
    {
        // Match both landscape (W x H) and portrait (H x W) themes for the same physical display resolution.
        int pw = panel.Width, ph = panel.Height;
        var kept = entries
            .Where(e => ((e.Width == pw && e.Height == ph) || (e.Width == ph && e.Height == pw)) && File.Exists(e.FilePath))
            .OrderBy(e => e.Name, NaturalComparer.Instance)
            .ThenBy(e => e.ThemeId, StringComparer.Ordinal)
            .ToList();
        var result = new List<ThemeListItem>(kept.Count);
        for (int i = 0; i < kept.Count; i++)
            result.Add(new ThemeListItem(kept[i].ThemeId, kept[i].Name, i + 1, $"{i + 1}.{kept[i].Name}"));
        return result;
    }

    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? a, string? b)
        {
            a ??= ""; b ??= "";
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    string da = a[si..i].TrimStart('0'), db = b[sj..j].TrimStart('0');
                    int c = da.Length != db.Length ? da.Length.CompareTo(db.Length) : string.CompareOrdinal(da, db);
                    if (c != 0) return c;
                }
                else
                {
                    int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }
}

// S18 sec 8 / S19 4.6: name match first (index disambiguates duplicates), then index, else first + write-back.
public static class ThemeSelection
{
    public static ThemeSelectionResult Resolve(IReadOnlyList<ThemeListItem> list, RememberedTheme? remembered)
    {
        if (list.Count == 0) return new ThemeSelectionResult(null, true, false);
        if (remembered is not null)
        {
            if (remembered.Name is not null)
            {
                var named = list.Where(i => i.Name == remembered.Name).ToList();
                var hit = named.FirstOrDefault(i => i.Number == remembered.Index) ?? named.FirstOrDefault();
                if (hit is not null) return new ThemeSelectionResult(hit, false, false);
            }
            var byIndex = list.FirstOrDefault(i => i.Number == remembered.Index);
            if (byIndex is not null) return new ThemeSelectionResult(byIndex, false, true);
        }
        return new ThemeSelectionResult(list[0], false, true);
    }
}
