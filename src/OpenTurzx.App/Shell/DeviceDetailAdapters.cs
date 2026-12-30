// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.App.Shell;

// S08 4.3 / DD3: production IDeviceSettingsStore over the single devices.json reader/writer (Core SettingsStore).
// Unknown fields and other devices are preserved; writes are atomic (SettingsStore.Save).
// Schedule rows: {"from":"HH:mm","to":"HH:mm","action":"off"} or {"from":..,"to":..,"action":"dim","percent":N} (S02 sec 4).
internal sealed class DevicesJsonDeviceSettingsStore : IDeviceSettingsStore
{
    private readonly string _dir;
    private readonly object _gate = new();

    private readonly DeviceSessionConfigProvider? _provider;
    private readonly Dictionary<string, string?> _lastLoadedTheme = new();
    private readonly Dictionary<string, (bool Hide, bool Clock, bool Burn, bool Random)> _lastLoadedFlags = new();

    public DevicesJsonDeviceSettingsStore(string settingsDir, DeviceSessionConfigProvider? provider = null)
    {
        _dir = settingsDir;
        _provider = provider;
    }

    public DeviceSettingsDto Load(string stableId)
    {
        lock (_gate)
        {
            var s = new SettingsStore(_dir);
            s.Load();
            _lastLoadedTheme[stableId] = Str(s, stableId, "activeThemeId");
            bool hide = BoolOr(s, stableId, "hideData", false), clock = BoolOr(s, stableId, "offlineClock", true);
            bool burn = BoolOr(s, stableId, "burnPrevent", true), rnd = BoolOr(s, stableId, "randomThemeAtStart", false);
            _lastLoadedFlags[stableId] = (hide, clock, burn, rnd);
            return new DeviceSettingsDto(
                Str(s, stableId, "name") ?? "",
                Int(s, stableId, "brightness", 67),
                Bool(s, stableId, "sleepMode"),
                Int(s, stableId, "sleepDelayMin", 0),
                Int(s, stableId, "rotation", 0),
                Int(s, stableId, "flip", 0),
                Int(s, stableId, "startMode", 0),
                Int(s, stableId, "offlineMode", 0),
                Str(s, stableId, "activeThemeId"),
                ReadSchedule(s.GetDeviceField(stableId, "schedule")),
                hide, clock, burn, rnd);
        }
    }

    public void Save(string stableId, DeviceSettingsDto d)
    {
        lock (_gate)
        {
            var s = new SettingsStore(_dir);
            s.Load();
            s.SetDeviceField(stableId, "name", JsonValue.Create(d.Name));
            s.SetDeviceField(stableId, "brightness", JsonValue.Create(d.Brightness));
            s.SetDeviceField(stableId, "sleepMode", JsonValue.Create(d.SleepMode));
            s.SetDeviceField(stableId, "sleepDelayMin", JsonValue.Create(d.SleepDelayMin));
            s.SetDeviceField(stableId, "rotation", JsonValue.Create(d.Rotation));
            s.SetDeviceField(stableId, "flip", JsonValue.Create(d.Flip));
            s.SetDeviceField(stableId, "startMode", JsonValue.Create(d.StartMode));
            s.SetDeviceField(stableId, "offlineMode", JsonValue.Create(d.OfflineMode));
            _lastLoadedTheme.TryGetValue(stableId, out string? remembered);
            bool themeChanged = d.ActiveThemeId != remembered;
            if (themeChanged)
                s.SetDeviceField(stableId, "activeThemeId", d.ActiveThemeId is null ? null : JsonValue.Create(d.ActiveThemeId));
            bool known = _lastLoadedFlags.TryGetValue(stableId, out var rf);
            if (!known || rf.Hide != d.HideData) s.SetDeviceField(stableId, "hideData", JsonValue.Create(d.HideData));
            if (!known || rf.Clock != d.OfflineClock) s.SetDeviceField(stableId, "offlineClock", JsonValue.Create(d.OfflineClock));
            if (!known || rf.Burn != d.BurnPrevent) s.SetDeviceField(stableId, "burnPrevent", JsonValue.Create(d.BurnPrevent));
            if (!known || rf.Random != d.RandomThemeAtStart) s.SetDeviceField(stableId, "randomThemeAtStart", JsonValue.Create(d.RandomThemeAtStart));
            var rows = new JsonArray();
            foreach (ScheduleRowDto r in d.Schedule)
            {
                var o = new JsonObject
                {
                    ["from"] = Hhmm(r.FromMinute),
                    ["to"] = Hhmm(r.ToMinute),
                    ["action"] = r.DimPercent is null ? "off" : "dim",
                };
                if (r.DimPercent is int p) o["percent"] = p;
                rows.Add(o);
            }
            s.SetDeviceField(stableId, "schedule", rows);
            s.Save();
            _lastLoadedFlags[stableId] = (d.HideData, d.OfflineClock, d.BurnPrevent, d.RandomThemeAtStart);
            if (themeChanged)
            {
                _lastLoadedTheme[stableId] = d.ActiveThemeId;
                if (d.ActiveThemeId is not null) _provider?.NotifyManualApply(stableId, d.ActiveThemeId);
            }
        }
    }

    private static string Hhmm(int minute) => (minute / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minute % 60).ToString("00", CultureInfo.InvariantCulture);

    private static List<ScheduleRowDto> ReadSchedule(JsonNode? n)
        => ScheduleRows.Parse(n, out _).Select(r => new ScheduleRowDto(r.FromMinute, r.ToMinute, r.DimPercent)).ToList();

    private static string? Str(SettingsStore s, string id, string f)
        => s.GetDeviceField(id, f) is JsonValue v && v.TryGetValue(out string? r) ? r : null;

    private static bool Bool(SettingsStore s, string id, string f)
        => s.GetDeviceField(id, f) is JsonValue v && v.TryGetValue(out bool b) && b;

    private static bool BoolOr(SettingsStore s, string id, string f, bool def)
        => s.GetDeviceField(id, f) is JsonValue v && v.TryGetValue(out bool b) ? b : def;

    private static int Int(SettingsStore s, string id, string f, int def)
        => s.GetDeviceField(id, f) is JsonValue v && v.TryGetValue(out int n) ? n : def;
}

// S02 / S08 2.3 / DD3: production ILiveDeviceSink reaching the running DeviceSessionManager session for the stable id.
// brightness/rotation -> link ops; flip -> session re-render; modes -> config only (read at next connect/exit); theme -> switch.
internal sealed class SessionLiveDeviceSink : ILiveDeviceSink
{
    private readonly DeviceRuntime _runtime;
    private readonly DeviceSessionManager _sessions;
    private readonly string _settingsDir;
    private readonly OpenTurzx.Core.Logging.RollingLog? _log;
    // Concurrent: read by the reconnect hook on the runtime timer thread, written on the UI thread.
    private readonly ConcurrentDictionary<string,(string ThemeId, byte[] Png, string? VideoName, byte[]? Video)> _backgrounds = new();

    public SessionLiveDeviceSink(DeviceRuntime runtime, DeviceSessionManager sessions, string settingsDir, OpenTurzx.Core.Logging.RollingLog? log = null)
    {
        _runtime = runtime;
        _sessions = sessions;
        _settingsDir = settingsDir;
        _log = log;
        sessions.ThemeOverride = HeldTheme;
    }

    // T809: the override for a rebuilt session, overlaid on a fresh library load. null = use the config theme.
    private OpenThemeDocument? HeldTheme(string id)
    {
        if (!_backgrounds.TryGetValue(id, out var held)) return null;
        try
        {
            OpenThemeDocument theme = OpenThemeLoader.LoadFolder(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(LibraryPaths.Resolve(_settingsDir), held.ThemeId));
            return held.Video is null ? WithBackground(theme, held.Png) : WithVideoBackground(theme, held.VideoName!, held.Video, held.Png);
        }
        catch (Exception ex) { Warn(nameof(HeldTheme), ex); return null; }
    }

    // T795: the picked background is held in memory only (a stopped device has no session); library files stay untouched.
    public bool ApplyBackground(string id, string themeId, byte[] png)
    {
        if (string.IsNullOrEmpty(themeId) || png is not { Length: > 0 }) return false;
        if (!ApplyToLibraryTheme(id, themeId, theme => WithBackground(theme, png))) return false;
        _backgrounds[id] = (themeId, png, null, null);
        return true;
    }

    public byte[]? BackgroundOf(string id, string themeId)
        => _backgrounds.TryGetValue(id, out var held) && string.Equals(held.ThemeId, themeId, StringComparison.OrdinalIgnoreCase)
            ? held.Png : null;

    // T796a: video layer held for the session; still is the preview background.
    public bool ApplyBackgroundVideo(string id, string themeId, string fileName, byte[] video, byte[] still)
    {
        if (string.IsNullOrEmpty(themeId) || video is not { Length: > 0 } || still is not { Length: > 0 }) return false;
        if (string.IsNullOrEmpty(fileName) || fileName.IndexOfAny(new[] { '/', '\\' }) >= 0) return false;
        if (!ApplyToLibraryTheme(id, themeId, theme => WithVideoBackground(theme, fileName, video, still))) return false;
        _backgrounds[id] = (themeId, still, fileName, video);
        return true;
    }

    private bool ApplyToLibraryTheme(string id, string themeId, Func<OpenThemeDocument, OpenThemeDocument> overlay)
    {
        try
        {
            OpenThemeDocument theme = OpenThemeLoader.LoadFolder(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(LibraryPaths.Resolve(_settingsDir), themeId));
            _sessions.SetActiveTheme(id, overlay(theme));
        }
        catch (Exception ex) { Warn(nameof(ApplyToLibraryTheme), ex); return false; }
        return true;
    }

    // Copy of doc with video as the only video layer at the bottom; an image/video at index 0 is replaced (BackgroundTool.SetVideo).
    internal static OpenThemeDocument WithVideoBackground(OpenThemeDocument doc, string fileName, byte[] video, byte[] still)
    {
        string source = "assets/" + fileName;
        const string stillAsset = "assets/t796-still.png";
        var layer = (OpenVideoElement)OpenThemeLoader.CreateDefault("video", "t796-background")!;
        layer.Source = source;
        layer.Still = stillAsset;
        layer.Fit = "cover";
        layer.X = 0;
        layer.Y = 0;
        layer.Visible = true;
        List<OpenElement> elements = doc.Elements.ToList();
        if (elements.Count > 0 && elements[0] is OpenImageElement or OpenVideoElement) elements.RemoveAt(0);
        elements.RemoveAll(e => e is OpenVideoElement);
        elements.Insert(0, layer);
        var assets = new Dictionary<string, byte[]>(doc.Assets, StringComparer.Ordinal) { [source] = video, [stillAsset] = still };
        return CopyWith(doc, elements, assets);
    }

    // Copy of doc with png as the full-canvas bottom layer; an image/video at index 0 is replaced (BackgroundTool.SetImage).
    internal static OpenThemeDocument WithBackground(OpenThemeDocument doc, byte[] png)
    {
        const string asset = "assets/t795-background.png";
        var image = (OpenImageElement)OpenThemeLoader.CreateDefault("image", "t795-background")!;
        image.Source = asset;
        image.X = 0;
        image.Y = 0;
        image.Width = doc.Canvas.Width;
        image.Height = doc.Canvas.Height;
        image.Visible = true;
        List<OpenElement> elements = doc.Elements.ToList();
        if (elements.Count > 0 && elements[0] is OpenImageElement or OpenVideoElement) elements.RemoveAt(0);
        elements.Insert(0, image);
        return CopyWith(doc, elements, new Dictionary<string, byte[]>(doc.Assets, StringComparer.Ordinal) { [asset] = png });
    }

    private static OpenThemeDocument CopyWith(OpenThemeDocument doc, List<OpenElement> elements, Dictionary<string, byte[]> assets)
        => new()
        {
            SchemaVersion = doc.SchemaVersion,
            Name = doc.Name,
            Author = doc.Author,
            Canvas = doc.Canvas,
            Background = doc.Background,
            RefreshMs = doc.RefreshMs,
            VideoFrameRate = doc.VideoFrameRate,
            Preview = doc.Preview,
            Elements = elements,
            Meta = doc.Meta,
            Warnings = doc.Warnings,
            Raw = doc.Raw,
            Assets = assets,
        };

    public void ApplyBrightness(string id, int percent)
    {
        if (!_sessions.SetBrightness(id, percent)) _runtime.EnqueueBrightness(id, percent);
        BootServiceClient.SyncDisplayAsync(brightness: percent);
    }

    public void ApplyDisplay(string id, int rotation, int flip)
    {
        if (!_sessions.SetRotation(id, rotation)) _runtime.EnqueueRotation(id, rotation);
        _sessions.SetFlip(id, flip);
        BootServiceClient.SyncDisplayAsync(rotation: rotation);
    }

    public void ApplyModes(string id, int startMode, int offlineMode) { }

    // S20: S01 5.2 op 132 / op 125 through the link's maintenance seam; links without it (207, WCH) ignore both.
    public void Reboot(string id)
    {
        if (_runtime.TryGetLink(id, out IDeviceLink link)) LinkSeams.Find<IDeviceMaintenanceLink>(link)?.Reboot();
    }

    public bool ApplyPersistentConfig(string id, int brightness, int startMode, int flip, int sleepMin)
    {
        // T970: with a session the op 125 flip byte is the 180 degree video turn (T963).
        // T998: without a session the saved flip is sent as-is (limited to 0 or 1).
        if (_sessions.TryGetRotation(id, out int rotation))
            flip = rotation == 180 ? 1 : 0;
        else
            flip = flip == 1 ? 1 : 0;
        return _runtime.TryGetLink(id, out IDeviceLink link)
            && LinkSeams.Find<IDeviceMaintenanceLink>(link) is { } maintenance
            && maintenance.SaveConfig(brightness, startMode, flip, sleepMin);
    }

    public void ApplyHideData(string id, bool hideData) => _sessions.ApplyDisplayOptions(id, hideData, null);

    public void ApplyBurnPrevent(string id, bool burnPrevent) => _sessions.ApplyDisplayOptions(id, null, burnPrevent);

    public void ApplyTheme(string id, string? themeId)
    {
        if (string.IsNullOrEmpty(themeId)) return;
        _backgrounds.TryRemove(id, out _);
        try { _sessions.SetActiveTheme(id, OpenThemeLoader.LoadFolder(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(LibraryPaths.Resolve(_settingsDir), themeId))); }
        catch (Exception ex) { Warn(nameof(ApplyTheme), ex); }
    }

    public bool StartRun(string id)
    {
        try
        {
            if (!_sessions.SetRunState(id, true)) return false;
        }
        catch (Exception ex) { Warn(nameof(StartRun), ex); return false; }
        return true;
    }

    public void StopRun(string id)
    {
        try { _sessions.SetRunState(id, false); }
        catch (Exception ex) { Warn(nameof(StopRun), ex); }
    }

    public bool IsRunning(string id)
    {
        try { return _sessions.IsRunning(id); }
        catch (Exception ex) { Warn(nameof(IsRunning), ex); return false; }
    }

    private void Warn(string method, Exception ex)
        => _log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "device", method + " failed: " + ex.GetType().Name);
}

// Runs the callback after delayMs on the UI dispatcher that created it.
internal sealed class DispatcherDebounceScheduler : IDebounceScheduler
{
    private readonly System.Windows.Threading.Dispatcher _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;

    public void Schedule(int delayMs, Action callback)
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal, _dispatcher)
        { Interval = TimeSpan.FromMilliseconds(delayMs) };
        timer.Tick += (_, _) => { timer.Stop(); callback(); };
        timer.Start();
    }
}
