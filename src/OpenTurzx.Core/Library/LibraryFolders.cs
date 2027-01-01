// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenTurzx.Core.Library;

// S19 sec 1: library folder mode and create+probe validation.
public enum LibraryFolderMode { App, Appdata, Custom }

public sealed record FolderCheck(bool Ok, string? ErrorKey);

public static class LibraryFolders
{
    // The library used when settings name none. Settable so that tests never reach the user's own folder.
    public static string DefaultThemesDir { get; internal set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTURZX", "themes");

    private static string Norm(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));

    private static bool Inside(string child, string parent)
    {
        string c = Norm(child), p = Norm(parent);
        return c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Same(string a, string b) => string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);

    // Strictly nested either way (equal paths are the caller's no-op case).
    public static bool Nested(string a, string b) => Inside(a, b) || Inside(b, a);

    public static LibraryFolderMode Derive(string? libraryDir, string appThemes, string appdataThemes)
    {
        if (string.IsNullOrWhiteSpace(libraryDir)) return LibraryFolderMode.Appdata;
        string p = Norm(libraryDir);
        if (string.Equals(p, Norm(appThemes), StringComparison.OrdinalIgnoreCase)) return LibraryFolderMode.App;
        if (string.Equals(p, Norm(appdataThemes), StringComparison.OrdinalIgnoreCase)) return LibraryFolderMode.Appdata;
        return LibraryFolderMode.Custom;
    }

    // mustExist = Custom mode (never creates); otherwise the folder is created. Then a probe file is written and removed.
    // currentRoot: dest nested in it (or containing it) is rejected; reserved: vendor folders, dest may not be (inside) one. Checked before anything is created.
    public static FolderCheck Validate(string path, bool mustExist, string? currentRoot = null, IEnumerable<string>? reserved = null)
    {
        const string bad = "set.error.libdir";
        try
        {
            if (string.IsNullOrWhiteSpace(path) || File.Exists(path)) return new FolderCheck(false, bad);
            if (currentRoot is not null && Nested(path, currentRoot)) return new FolderCheck(false, bad);
            if (reserved is not null && reserved.Any(r => Same(path, r) || Inside(path, r))) return new FolderCheck(false, bad);
            if (!Directory.Exists(path))
            {
                if (mustExist) return new FolderCheck(false, bad);
                Directory.CreateDirectory(path);
            }
            string probe = Path.Combine(path, ".probe-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe)) { }
            File.Delete(probe);
            return new FolderCheck(true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new FolderCheck(false, bad);
        }
    }
}
