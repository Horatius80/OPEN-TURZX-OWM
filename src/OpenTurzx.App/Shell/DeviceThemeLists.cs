// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using System.Text.Json.Nodes;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.App.Shell;

// S19 sec 4 / S18 sec 8: per-device Motivy list = ThemeListing.Build(entries, panel + rotation) + ThemeSelection.Resolve.
// The remembered theme is devices.json activeThemeId (name derived from the entry) plus lastSelectThemeIndex.
internal sealed class DeviceThemeLists : IDeviceThemeLists
{
    private readonly string _settingsDir;
    private readonly Func<string> _root;
    private readonly Func<string, (int Width, int Height)?> _panel;

    public DeviceThemeLists(string settingsDir, Func<string> libraryRoot, Func<string, (int Width, int Height)?> panelLookup)
    {
        _settingsDir = settingsDir;
        _root = libraryRoot;
        _panel = panelLookup;
    }

    public DeviceThemeList? Get(string deviceId)
    {
        (int Width, int Height)? size = _panel(deviceId);
        if (size is null) return null;
        var store = new SettingsStore(_settingsDir);
        store.Load();
        int rotation = store.GetDeviceField(deviceId, "rotation") is JsonValue rv && rv.TryGetValue(out int r) ? r : 0;
        var entries = ThemeEntryReader.Read(_root());
        var list = ThemeListing.Build(entries, new DevicePanel(size.Value.Width, size.Value.Height, rotation));
        string? active = Str(store, deviceId, "activeThemeId");
        int? index = store.GetDeviceField(deviceId, "lastSelectThemeIndex") is JsonValue iv && iv.TryGetValue(out int i) ? i : null;
        string? name = active is null ? null : entries.FirstOrDefault(e => e.ThemeId == active)?.Name;
        ThemeSelectionResult sel = ThemeSelection.Resolve(list, active is null ? null : new RememberedTheme(index, name));
        if (sel.Selected is { } s && (sel.WriteBack || active != s.ThemeId || index != s.Number)) Write(store, deviceId, s);
        return new DeviceThemeList(list.Select(x => new DeviceThemeItem(x.ThemeId, x.Name, x.Number, x.Label)).ToList(), sel.Selected?.ThemeId);
    }

    public void Remember(string deviceId, string themeKey)
    {
        var store = new SettingsStore(_settingsDir);
        store.Load();
        store.SetDeviceField(deviceId, "activeThemeId", JsonValue.Create(themeKey));
        store.Save();
        Get(deviceId); // re-resolves and stores the index
    }

    private static void Write(SettingsStore store, string deviceId, ThemeListItem s)
    {
        store.SetDeviceField(deviceId, "activeThemeId", JsonValue.Create(s.ThemeId));
        store.SetDeviceField(deviceId, "lastSelectThemeIndex", JsonValue.Create(s.Number));
        store.Save();
    }

    private static string? Str(SettingsStore s, string id, string f)
        => s.GetDeviceField(id, f) is JsonValue v && v.TryGetValue(out string? r) ? r : null;
}
