// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.App.Shell;

// S19 1.2: the library root is the absolute path in themes.libraryDir (seeded to the Appdata default).
internal static class LibraryPaths
{
    public static string Resolve(string settingsDir)
    {
        var s = new SettingsStore(settingsDir);
        s.Load();
        return Resolve(s);
    }

    public static string Resolve(SettingsStore s)
    {
        string? v = s.Model.Get("themes.libraryDir")?.GetValue<string>();
        return string.IsNullOrWhiteSpace(v)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTURZX", "themes")
            : v;
    }
}
