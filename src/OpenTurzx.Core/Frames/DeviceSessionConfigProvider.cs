// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Transports;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.Core.Frames;

// S02 sec 4 / S08 4.3, 5.1: builds DeviceSessionConfig per device id from devices.json and the theme library.
public sealed class DeviceSessionConfigProvider
{
    private readonly string _settingsDir;
    private readonly string _libraryRoot;

    private readonly OpenTurzx.Core.Logging.RollingLog? _log;

    public DeviceSessionConfigProvider(string settingsDir, string libraryRoot, OpenTurzx.Core.Logging.RollingLog? log = null)
    {
        _log = log;
        _settingsDir = settingsDir;
        _libraryRoot = libraryRoot;
    }

    // S08 SCOPE4 / A44: panel buffer size per device id (A8 model table); null when the panel is unknown.
    public Func<string, (int Width, int Height)?>? BufferSizeLookup { get; set; }

    private RandomThemeAtStartCoordinator? _randomStart;
    private readonly object _randomGate = new();

    private RandomThemeAtStartCoordinator GetCoordinator()
    {
        lock (_randomGate)
        {
            return _randomStart ??= new RandomThemeAtStartCoordinator(new RandomThemeAtStartPicker(new Random()), (id, theme) =>
            {
                SettingsStore? s = Open();
                if (s is null) return;
                s.SetDeviceField(id, "activeThemeId", JsonValue.Create(theme));
                s.Save();
            });
        }
    }

    public DeviceSessionConfig? Get(string deviceId)
    {
        SettingsStore? store = Open();
        if (store is null || store.Warnings.Any(w => w.StartsWith("devices.json", StringComparison.Ordinal)))
        {
            try { _log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "device", "devices.json unreadable: defaults are used"); } catch (Exception) { }
        }
        ApplyRandomThemeAtStart(store, deviceId);
        int rotation = IntField(store, deviceId, "rotation", int.MinValue);
        if (rotation == int.MinValue) rotation = 0;
        bool fahrenheit = AppImperial(store);
        FrameDeviceSettings settings = new(
            Mode(store, deviceId, "startMode"), Mode(store, deviceId, "offlineMode"),
            BoolField(store, deviceId, "sleepMode"),
            string.Equals(Str(store, deviceId, "rotationMode"), "host", StringComparison.OrdinalIgnoreCase) ? RotationMode.Host : RotationMode.Device,
            BoolField(store, deviceId, "realPowerOff"),
            BoolField(store, deviceId, "hideData"), BoolDef(store, deviceId, "offlineClock", true),
            BoolDef(store, deviceId, "burnPrevent", true));
        OpenThemeDocument? theme = null;
        string? themeId = Str(store, deviceId, "activeThemeId");
        if (!string.IsNullOrEmpty(themeId))
        {
            try { theme = OpenThemeLoader.LoadFolder(ThemeLibrary.ResolveFolder(_libraryRoot, themeId)); }
            catch (Exception ex)
            {
                try { _log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "device", $"theme {themeId}: {ex.GetType().Name}"); } catch (Exception) { }
                theme = null;
            }
        }
        var windows = new List<ScheduleWindow>();
        List<ScheduleRow> rows = ScheduleRows.Parse(Field(store, deviceId, "schedule"), out int invalid);
        foreach (ScheduleRow r in rows)
            windows.Add(new ScheduleWindow(TimeSpan.FromMinutes(r.FromMinute), TimeSpan.FromMinutes(r.ToMinute), r.DimPercent is null, r.DimPercent));
        if (invalid > 0)
        {
            try { _log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "device", $"schedule: {invalid} invalid row(s) ignored"); } catch (Exception) { }
        }
        int brightness = Math.Clamp(IntField(store, deviceId, "brightness", 67), 0, 100);
        return new DeviceSessionConfig(theme, rotation, settings, IntField(store, deviceId, "flip", 0) & 3, windows,
            brightness, new FrameRenderOptions(settings.HideData, fahrenheit, settings.OfflineClock, settings.BurnPrevent),
            SleepDelayMin: IntField(store, deviceId, "sleepDelayMin", 0));
    }

    // Runs before activeThemeId is read; the first connect per device per run may rewrite activeThemeId in devices.json.
    private void ApplyRandomThemeAtStart(SettingsStore? store, string deviceId)
    {
        if (store is null || BufferSizeLookup is null) return;
        try
        {
            if (!BoolField(store, deviceId, "randomThemeAtStart")) return;
            (int Width, int Height)? size = BufferSizeLookup(deviceId);
            if (size is null) return;
            RandomThemeAtStartCoordinator coordinator = GetCoordinator();
            // S19 4: same per-device list as the Motivy combo (exact fit after rotation swap); the items already fit, so the
            // candidates carry the buffer size.
            int rotation = IntField(store, deviceId, "rotation", 0);
            var themes = ThemeListing.Build(ThemeEntryReader.Read(_libraryRoot), new DevicePanel(size.Value.Width, size.Value.Height, rotation))
                .Select(i => new StartThemeCandidate(i.ThemeId, size.Value.Width, size.Value.Height, true)).ToList();
            string? current = Str(store, deviceId, "activeThemeId");
            string? applied = coordinator.OnDeviceConnected(deviceId, true, current, themes, size.Value.Width, size.Value.Height);
            if (applied is not null && !string.Equals(applied, current, StringComparison.Ordinal))
                store.SetDeviceField(deviceId, "activeThemeId", JsonValue.Create(applied));
        }
        catch (Exception ex)
        {
            try { _log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "device", $"random theme at start: {ex.GetType().Name}"); } catch (Exception) { }
        }
    }

    // S08 SCOPE4 / A44: a manual Apply (Device page or Theme library, device scope) must call this so the
    // random-at-start pick never overrides it.
    public void NotifyManualApply(string deviceId)
    {
        GetCoordinator().NotifyManualApply(deviceId);
    }

    public bool SleepModeLookup(string deviceId) => BoolField(Open(), deviceId, "sleepMode");

    // T999: stored brightness clamped to 0..100; null when not stored. Read only.
    public int? BrightnessLookup(string deviceId)
        => Field(Open(), deviceId, "brightness") is JsonValue v && v.TryGetValue(out int n) ? Math.Clamp(n, 0, 100) : null;

    private SettingsStore? Open()
    {
        try { var s = new SettingsStore(_settingsDir); s.Load(); return s; }
        catch (Exception) { return null; }
    }

    private static JsonNode? Field(SettingsStore? s, string id, string f)
    {
        try { return s?.GetDeviceField(id, f); } catch (Exception) { return null; }
    }

    private static string? Str(SettingsStore? s, string id, string f)
        => Field(s, id, f) is JsonValue v && v.TryGetValue(out string? r) ? r : null;

    // S08 SCOPE3: current global units (true = imperial), read fresh from settings.
    public bool GlobalImperial() => AppImperial(Open());

    private static bool AppImperial(SettingsStore? s)
    {
        try { return s is not null && SettingsScope.ReadUnits(s.Model.Get("display.units")) == "imperial"; } catch (Exception) { return false; }
    }

    private static bool BoolDef(SettingsStore? s, string id, string f, bool def)
        => Field(s, id, f) is JsonValue v && v.TryGetValue(out bool b) ? b : def;

    private static bool BoolField(SettingsStore? s, string id, string f)
        => Field(s, id, f) is JsonValue v && v.TryGetValue(out bool b) && b;

    private static int IntField(SettingsStore? s, string id, string f, int def)
        => Field(s, id, f) is JsonValue v && v.TryGetValue(out int n) ? n : def;

    private static int Mode(SettingsStore? s, string id, string f)
    {
        int n = IntField(s, id, f, 0);
        return n >= 0 && n <= 2 ? n : 0;
    }
}
