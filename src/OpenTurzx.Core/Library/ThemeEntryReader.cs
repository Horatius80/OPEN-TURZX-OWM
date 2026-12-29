// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace OpenTurzx.Core.Library;

// S19 sec 4: library entries (<id>/theme.json and <res>/<id>/theme.json) as ThemeListing input. Read-only; unreadable entries are left out.
public static class ThemeEntryReader
{
    public static IReadOnlyList<ThemeListEntry> Read(string root)
    {
        var list = new List<ThemeListEntry>();
        if (!Directory.Exists(root)) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string parent in ThemeLibrary.EnumerateSizedFolders(root).Prepend(root))
        {
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(parent); }
            catch (DirectoryNotFoundException) { continue; }
            foreach (string dir in dirs)
            {
                string id = Path.GetFileName(dir);
                string file = Path.Combine(dir, "theme.json");
                if (id.StartsWith('.') || !File.Exists(file) || !seen.Add(id)) continue;
                try
                {
                    JsonNode? n = JsonNode.Parse(File.ReadAllText(file));
                    int w = n?["canvas"]?["width"]?.GetValue<int>() ?? 0, h = n?["canvas"]?["height"]?.GetValue<int>() ?? 0;
                    string? name = n?["name"]?.GetValue<string>();
                    list.Add(new ThemeListEntry(id, string.IsNullOrWhiteSpace(name) ? id : name, file, w, h));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
            }
        }
        return list;
    }
}
