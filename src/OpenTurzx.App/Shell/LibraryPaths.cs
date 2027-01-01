// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.ViewModels;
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

    public static string Resolve(SettingsStore s) => OrDefault(s.Model.Get("themes.libraryDir")?.GetValue<string>());

    public static string Resolve(IAppSettingsStore? s) => OrDefault(s?.Read("themes.libraryDir"));

    private static string OrDefault(string? v) =>
        string.IsNullOrWhiteSpace(v) ? OpenTurzx.Core.Library.LibraryFolders.DefaultThemesDir : v;
}
