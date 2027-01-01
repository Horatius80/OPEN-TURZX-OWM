// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenTurzx.Core.Settings;

public sealed class SettingsStoreOptions
{
    // --pseudo: honour x-pseudo / x-pseudo-200 (S08 sec 4.2).
    public bool Pseudo { get; init; }

    // S08 SCOPE11 first-run region seam: ISO region code; null = unknown (metric). Tests inject; default = OS region (GREEN).
    public Func<string?>? RegionCode { get; init; }

    // Test hook for A05: invoked after the temp file is written, before replace.
    public Action? BeforeReplaceHook { get; init; }

    // Receives failed save / read messages; null = Trace.
    public Action<string>? Log { get; init; }
}

// Settings folder owner: settings.json (app) and devices.json (per device), atomic save (S08 sec 4.1).
public sealed class SettingsStore
{
    private const int KnownSchema = 2;
    private static readonly string[] Themes = { "system", "dark", "light" };
    private static readonly string[] Langs = { "en", "cs", "sk", "hu", "it", "pl", "ua", "fr", "de", "ja", "ko", "zh-Hans", "zh-Hant" };
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly string _dir;
    private readonly SettingsStoreOptions _options;
    private readonly List<string> _warnings = new();
    private readonly SettingsModel _model = new();
    private JsonObject _devices = new();
    private bool _devicesLoaded;
    private bool _corrupt;
    private bool _loading;
    private readonly HashSet<string> _dirtyApp = new();
    // Dead global keys: never read or written by the app, stripped from every loaded file (any schemaVersion, any value type).
    private static readonly string[] DeadKeys = { "logging.level", "telemetry.safeMode", "display.customColors", "shell.trayHintShown" };
    private readonly Dictionary<string, HashSet<string>> _dirtyDev = new();
    private static readonly ConcurrentDictionary<string, object> DirLocks = new(StringComparer.OrdinalIgnoreCase);

    // Legacy ids moved by MigrateDeviceId per settings dir; a live store must never write them back.
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> Migrated = new(StringComparer.OrdinalIgnoreCase);

    // Last good KnownDevices result per settings dir, used when devices.json cannot be read.
    private static readonly ConcurrentDictionary<string, IReadOnlyList<(string Id, string Name)>> LastKnown = new(StringComparer.OrdinalIgnoreCase);

    private void LogError(string message)
    {
        if (_options.Log is { } log) log(message);
        else System.Diagnostics.Trace.TraceError(message);
    }

    private string DirKey => Path.GetFullPath(_dir).TrimEnd('\\', '/');

    private object DirLock => DirLocks.GetOrAdd(DirKey, _ => new object());

    private void MarkApp(string path)
    {
        if (!_loading) _dirtyApp.Add(path);
    }

    private void MarkDev(string id, string field)
    {
        if (!_dirtyDev.TryGetValue(id, out HashSet<string>? f)) _dirtyDev[id] = f = new HashSet<string>();
        f.Add(field);
    }

    public SettingsStore(string settingsDir, SettingsStoreOptions? options = null)
    {
        _dir = settingsDir;
        _options = options ?? new SettingsStoreOptions();
        _model.Root = Defaults();
        _model.Changed = MarkApp;
    }

    public SettingsModel Model => _model;

    // Corrupt file message flag (S08 sec 4.1): true once after a corrupt load.
    public bool CorruptMessagePending => _corrupt;

    // Warnings raised by load (e.g. schemaVersion newer than known).
    public IReadOnlyList<string> Warnings => _warnings;

    // Language codes offered in Set.General.Language (never contains x-pseudo*).
    public IReadOnlyList<string> AvailableLanguages => Langs;

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    private string DevicesPath => Path.Combine(_dir, "devices.json");

    private JsonObject Defaults()
    {
        string lib = JsonSerializer.Serialize(OpenTurzx.Core.Library.LibraryFolders.DefaultThemesDir);
        string json = """
        {
          "schemaVersion": 2,
          "language": "auto",
          "ui": { "theme": "system", "animations": false },
          "shell": { "autostart": false, "autostartDelaySec": 0, "msgOnBoot": false, "compatStart": false },
          "update": { "checkEnabled": false },
          "info": { "shortNames": false },
          "display": { "units": @UNITS@ },
          "themes": { "libraryDir": @LIB@, "autoImportDone": false },
          "telemetry": { "netcard": "auto", "cpuTempSensor": "auto", "cpuUsageSource": "auto", "hideDisks": false,
            "sensor": { "cpuVolt": "auto", "gpu": "auto", "cpuFan": "auto", "pump": "auto", "caseFan1": "auto", "caseFan2": "auto" },
            "modelOverride": { "cpu": null, "gpu": null, "ram": null } },
          "fps": { "mode": "auto" }
        }
        """;
        return (JsonObject)JsonNode.Parse(json.Replace("@LIB@", lib).Replace("@UNITS@", JsonSerializer.Serialize(RegionUnits())))!;
    }

    // S08 SCOPE11 first-run default: non-metric regions -> imperial. Seam null = OS region.
    private string RegionUnits()
    {
        string? region;
        try
        {
            region = _options.RegionCode != null ? _options.RegionCode() : System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
        }
        catch (Exception) { region = null; }
        return region is { } r && (r.Equals("US", StringComparison.OrdinalIgnoreCase) || r.Equals("LR", StringComparison.OrdinalIgnoreCase)
            || r.Equals("MM", StringComparison.OrdinalIgnoreCase)) ? "imperial" : "metric";
    }

    // Weather config lives in the settings folder (WeatherStorage is composed on the same dir).
    private bool WeatherUnitsImperial()
    {
        try
        {
            string p = Path.Combine(_dir, "weather-settings.json");
            return File.Exists(p) && JsonNode.Parse(File.ReadAllText(p)) is JsonObject o
                && string.Equals(Str(o["units"]), "imperial", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return false; }
    }

    public void Load()
    {
        lock (DirLock)
        {
            _loading = true;
            try { SweepTmp(); LoadCore(); }
            finally { _loading = false; }
        }
    }

    private void LoadCore()
    {
        _dirtyApp.Clear();
        _dirtyDev.Clear();
        _warnings.Clear();
        _corrupt = false;
        JsonObject loaded = ReadSettings();
        LoadDevices();
        if (_settingsExisted && SchemaOf(loaded) < 2) MigrateToV2(loaded);
        // Keep file order and unknown keys; fill missing defaults at the end of each object.
        _model.Root = Merge(loaded, Defaults());
        var before = Leaves(_model.Root);
        Normalize();
        var after = Leaves(_model.Root);
        foreach (var kv in after)
        {
            if (!before.TryGetValue(kv.Key, out string? b) || b != kv.Value) _dirtyApp.Add(kv.Key);
        }
        foreach (string k in before.Keys)
        {
            if (!after.ContainsKey(k)) _dirtyApp.Add(k);
        }
    }

    // Dotted leaf path -> JSON text; arrays and scalars are leaves.
    private static Dictionary<string, string?> Leaves(JsonObject root)
    {
        var res = new Dictionary<string, string?>();
        void Walk(JsonObject o, string prefix)
        {
            foreach (var kv in o)
            {
                string p = prefix.Length == 0 ? kv.Key : prefix + "." + kv.Key;
                if (kv.Value is JsonObject c && c.Count > 0) Walk(c, p);
                else res[p] = kv.Value?.ToJsonString();
            }
        }
        Walk(root, "");
        return res;
    }

    // Removes orphan temp files of this store older than one minute.
    private void SweepTmp()
    {
        try
        {
            if (!Directory.Exists(_dir)) return;
            DateTime limit = DateTime.UtcNow.AddMinutes(-1);
            foreach (string f in Directory.EnumerateFiles(_dir, "*.tmp"))
            {
                string n = Path.GetFileName(f);
                if (!n.StartsWith("settings.json.", StringComparison.OrdinalIgnoreCase)
                    && !n.StartsWith("devices.json.", StringComparison.OrdinalIgnoreCase)) continue;
                try { if (File.GetLastWriteTimeUtc(f) < limit) File.Delete(f); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // True while changes failed to persist (e.g. locked file); the next Save retries.
    public bool HasPendingChanges
    {
        get { lock (DirLock) return _dirtyApp.Count > 0 || _dirtyDev.Count > 0; }
    }

    // Test seam: delay between Save retries.
    internal Action<int> RetryDelay { get; set; } = ms => System.Threading.Thread.Sleep(ms);

    private void MoveToBad(string path)
    {
        string bad = path + ".bad";
        if (File.Exists(bad)) File.Delete(bad);
        File.Move(path, bad);
        LogError($"{Path.GetFileName(path)} is not valid JSON; moved to {Path.GetFileName(bad)}");
    }

    private bool _settingsExisted;

    /// <summary>True only when settings.json was absent at the last Load (false for existing or corrupt files).</summary>
    public bool FirstRun { get; private set; }

    private static int SchemaOf(JsonObject o) => o["schemaVersion"] is JsonValue v && v.TryGetValue(out int sv) ? sv : 1;

    // S08 sec 4.5: copy old globals into device records (only where absent), drop them, write devices.json then settings.json.
    private void MigrateToV2(JsonObject s)
    {
        if (File.Exists(DevicesPath) && !_devicesLoaded) return; // unreadable devices.json: retry on a later load
        JsonObject? disp = s["display"] as JsonObject;
        JsonObject? th = s["themes"] as JsonObject;
        bool Old(string k, bool def) => disp?[k] is JsonValue v && v.TryGetValue(out bool b) ? b : def;
        bool hide = Old("hideData", false), clock = Old("offlineClock", true), burn = Old("burnPrevent", true);
        foreach (var kv in _devices)
        {
            if (kv.Value is not JsonObject d) continue;
            if (!d.ContainsKey("hideData")) d["hideData"] = hide;
            if (!d.ContainsKey("offlineClock")) d["offlineClock"] = clock;
            if (!d.ContainsKey("burnPrevent")) d["burnPrevent"] = burn;
            d.Remove("themeOrder");
        }
        foreach (string k in new[] { "hideData", "offlineClock", "burnPrevent" }) disp?.Remove(k);
        // SCOPE6.2 / SCOPE11: fahrenheit true OR weather units imperial -> imperial; neither present -> region default.
        bool hasF = disp?["fahrenheit"] is JsonValue fv && fv.TryGetValue(out bool _);
        bool fahr = Old("fahrenheit", false);
        string wxUnits = File.Exists(Path.Combine(_dir, "weather-settings.json")) ? (WeatherUnitsImperial() ? "imperial" : "metric") : "";
        string units = fahr || wxUnits == "imperial" ? "imperial" : (hasF || wxUnits.Length > 0 ? "metric" : RegionUnits());
        if (disp is null) { disp = new JsonObject(); s["display"] = disp; }
        disp["units"] = units;
        disp.Remove("fahrenheit");
        foreach (string k in new[] { "loop", "random", "cycleSeconds" }) th?.Remove(k);
        s["schemaVersion"] = 2;
        _devicesLoaded = true;
        Directory.CreateDirectory(_dir);
        WriteAtomic(DevicesPath, DevicesJson()); // devices first, settings second
        WriteAtomic(SettingsPath, s.ToJsonString(Indented));
    }

    private string DevicesJson()
    {
        var wrap = new JsonObject { ["schemaVersion"] = 2, ["devices"] = _devices.DeepClone() };
        return wrap.ToJsonString(Indented);
    }

    private JsonObject ReadSettings()
    {
        _settingsExisted = false;
        FirstRun = !File.Exists(SettingsPath);
        if (!File.Exists(SettingsPath)) return new JsonObject();
        try
        {
            if (JsonNode.Parse(File.ReadAllText(SettingsPath)) is JsonObject o) { _settingsExisted = true; return o; }
            throw new JsonException("root is not an object");
        }
        catch (JsonException)
        {
            _corrupt = true;
            string bad = SettingsPath + ".bad";
            if (File.Exists(bad)) File.Delete(bad);
            File.Move(SettingsPath, bad);
            return new JsonObject();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // T507 / VND4 row 31: locked or unreadable file -> defaults + warning; never quarantine as .bad.
            _warnings.Add("settings.json is unreadable and was ignored.");
            return new JsonObject();
        }
    }

    private static JsonObject Merge(JsonObject file, JsonObject defaults)
    {
        foreach (var kv in defaults.ToList())
        {
            if (!file.TryGetPropertyValue(kv.Key, out JsonNode? cur))
            {
                file[kv.Key] = kv.Value?.DeepClone();
            }
            else if (kv.Value is JsonObject dobj)
            {
                if (cur is JsonObject fobj) Merge(fobj, dobj);
                else file[kv.Key] = dobj.DeepClone();
            }
        }
        return file;
    }

    private void Normalize()
    {
        var m = _model;
        if (!InSet(m.Get("ui.theme"), Themes)) m.Set("ui.theme", JsonValue.Create("system"));
        if (m.Get("ui.animations") is not JsonValue anim || !anim.TryGetValue(out bool _)) m.Set("ui.animations", JsonValue.Create(false));

        if (m.Get("display") is JsonObject disp)
        {
            disp.Remove("fahrenheit");
            disp["units"] = SettingsScope.ReadUnits(disp["units"]);
        }

        foreach (string path in DeadKeys)
        {
            string[] parts = path.Split('.');
            if (m.Root[parts[0]] is not JsonObject parent) continue;
            // Dirty the key itself: an object value would otherwise leave "customColors": {} behind after the leaf-wise diff.
            if (parent.Remove(parts[1])) _dirtyApp.Add(path);
            // An emptied parent must go too, else Save leaves "logging": {} on disk.
            if (parent.Count == 0)
            {
                m.Root.Remove(parts[0]);
                _dirtyApp.Add(parts[0]);
            }
        }

        string lang = Str(m.Get("language")) ?? "auto";
        if (lang is "x-pseudo" or "x-pseudo-200" && !_options.Pseudo) m.Set("language", JsonValue.Create("auto"));

        ClampInt("shell.autostartDelaySec", 0, int.MaxValue, 0);
        // S08 4.2/4.2.1: window size keys removed; stored values ignored (dropped via dirty diff in LoadCore).
        if (m.Get("window") is JsonObject win)
        {
            win.Remove("width");
            win.Remove("height");
            win.Remove("maximized");
        }


        int ver = m.Get("schemaVersion") is JsonValue v && v.TryGetValue(out int sv) ? sv : KnownSchema;
        if (ver > KnownSchema)
        {
            _warnings.Add($"settings.json schemaVersion {ver} is newer than known {KnownSchema}; unknown fields are kept.");
        }
    }

    private static bool InSet(JsonNode? n, string[] allowed) => Str(n) is { } s && allowed.Contains(s);

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private void ClampInt(string path, int min, int max, int def)
    {
        JsonNode? n = _model.Get(path);
        int val = def;
        if (n is JsonValue v)
        {
            if (v.TryGetValue(out long l)) val = (int)Math.Clamp(l, min, max);
            else if (v.TryGetValue(out double d)) val = (int)Math.Clamp(d, min, max);
        }
        _model.Set(path, JsonValue.Create(val));
    }

    private void LoadDevices()
    {
        _devices = new JsonObject();
        _devicesLoaded = false;
        if (!File.Exists(DevicesPath)) return;
        JsonNode? root;
        try { root = JsonNode.Parse(File.ReadAllText(DevicesPath)); }
        catch (JsonException) { _warnings.Add("devices.json is unreadable and was ignored."); return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // T507 / VND4 row 31: locked or unreadable file -> no devices + warning; never quarantine as .bad.
            _warnings.Add("devices.json is unreadable and was ignored.");
            return;
        }

        JsonNode? list = root is JsonObject ro && ro.TryGetPropertyValue("devices", out JsonNode? d) ? d : root;
        if (list is JsonArray arr)
        {
            foreach (JsonNode? item in arr)
            {
                if (item is JsonObject rec && Str(rec["id"]) is { } id) _devices[id] = rec.DeepClone();
            }
        }
        else if (list is JsonObject map)
        {
            foreach (var kv in map)
            {
                if (kv.Value is not JsonObject rec) continue;
                JsonObject copy = (JsonObject)rec.DeepClone();
                if (Str(copy["id"]) is null) copy["id"] = kv.Key;
                _devices[kv.Key] = copy;
            }
        }
        foreach (var kv in _devices)
        {
            if (kv.Value is not JsonObject rec) continue;
            var before = rec.ToDictionary(f => f.Key, f => f.Value?.ToJsonString());
            NormalizeDevice(rec);
            foreach (string k in before.Keys.Union(rec.Select(f => f.Key)).ToList())
            {
                string? a = before.GetValueOrDefault(k);
                string? c = rec.TryGetPropertyValue(k, out JsonNode? n) ? n?.ToJsonString() : null;
                if (a != c || before.ContainsKey(k) != rec.ContainsKey(k)) MarkDev(kv.Key, k);
            }
        }
        _devicesLoaded = true;
    }

    private static void NormalizeDevice(JsonObject d)
    {
        d.Remove("fahrenheit"); // SCOPE11: units are global
        ClampField(d, "brightness", 0, 100);
        ClampField(d, "sleepDelayMin", 0, int.MaxValue);
        ClampField(d, "startMode", 0, 2);
        ClampField(d, "offlineMode", 0, 2);
        if (d.TryGetPropertyValue("rotation", out JsonNode? r) && r is JsonValue rv)
        {
            if (!rv.TryGetValue(out int deg) || deg is not (0 or 90 or 180 or 270)) d["rotation"] = 0;
        }
    }

    private static void ClampField(JsonObject d, string key, int min, int max)
    {
        if (d.TryGetPropertyValue(key, out JsonNode? n) && n is JsonValue v && v.TryGetValue(out long l))
        {
            d[key] = (int)Math.Clamp(l, min, max);
        }
    }

    // False when every try failed; the changes stay pending.
    public bool Save()
    {
        lock (DirLock)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { SaveCore(); return true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (attempt >= 5)
                    {
                        LogError($"Settings save failed in {_dir}: {e.Message}");
                        return false;
                    }
                    RetryDelay(20);
                }
            }
        }
    }

    private void SaveCore()
    {
        {
            if (Migrated.TryGetValue(DirKey, out var gone))
                foreach (string id in gone.Keys) { _dirtyDev.Remove(id); _devices.Remove(id); }
            Directory.CreateDirectory(_dir);
            bool writeSettings = _dirtyApp.Count > 0 || !File.Exists(SettingsPath);
            bool writeDevices = _dirtyDev.Count > 0 || (!File.Exists(DevicesPath) && (_devicesLoaded || _devices.Count > 0));

            JsonObject? mergedDevices = null;
            if (writeDevices)
            {
                JsonObject? disk = ReadDevicesFromDisk();
                if (disk is null) disk = (JsonObject)_devices.DeepClone();
                else
                {
                    foreach (var (id, fields) in _dirtyDev)
                    {
                        _devices.TryGetPropertyValue(id, out JsonNode? mine);
                        if (mine is not JsonObject mrec) { disk.Remove(id); continue; }
                        if (disk[id] is not JsonObject drec) { drec = new JsonObject { ["id"] = id }; disk[id] = drec; }
                        foreach (string f in fields)
                        {
                            if (mrec.TryGetPropertyValue(f, out JsonNode? v)) drec[f] = v?.DeepClone();
                            else drec.Remove(f);
                        }
                    }
                }
                mergedDevices = disk;
            }

            JsonObject? mergedSettings = null;
            if (writeSettings)
            {
                JsonObject? disk = ReadSettingsFromDisk();
                if (disk is null) disk = (JsonObject)_model.Root.DeepClone();
                else
                {
                    foreach (string path in _dirtyApp) ApplyPath(disk, path);
                    Merge(disk, Defaults());
                }
                mergedSettings = disk;
            }

            if (mergedDevices is not null)
            {
                var wrap = new JsonObject { ["schemaVersion"] = 2, ["devices"] = mergedDevices.DeepClone() };
                WriteAtomic(DevicesPath, wrap.ToJsonString(Indented));
                _devices = mergedDevices;
                _devicesLoaded = true;
            }
            if (mergedSettings is not null)
            {
                WriteAtomic(SettingsPath, mergedSettings.ToJsonString(Indented));
                _model.Root = mergedSettings;
            }
            _dirtyApp.Clear();
            _dirtyDev.Clear();
        }
    }

    // Copies one dotted path from this instance's model onto root (set or remove).
    private void ApplyPath(JsonObject root, string path)
    {
        string[] parts = path.Split('.');
        JsonNode? mine = _model.Root;
        bool exists = true;
        foreach (string part in parts)
        {
            if (mine is JsonObject o && o.TryGetPropertyValue(part, out mine)) continue;
            exists = false;
            break;
        }
        JsonObject parent = root;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (parent[parts[i]] is not JsonObject next)
            {
                if (!exists) return;
                next = new JsonObject();
                parent[parts[i]] = next;
            }
            parent = next;
        }
        if (exists) parent[parts[^1]] = mine?.DeepClone();
        else parent.Remove(parts[^1]);
    }

    private JsonObject? ReadSettingsFromDisk()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return null;
            return JsonNode.Parse(File.ReadAllText(SettingsPath)) as JsonObject;
        }
        catch (JsonException) { MoveToBad(SettingsPath); return null; }
    }

    // Device map (id -> record) from devices.json; null when missing or unreadable.
    private JsonObject? ReadDevicesFromDisk()
    {
        try
        {
            if (!File.Exists(DevicesPath)) return null;
            JsonNode? root = JsonNode.Parse(File.ReadAllText(DevicesPath));
            JsonNode? list = root is JsonObject ro && ro.TryGetPropertyValue("devices", out JsonNode? d) ? d : root;
            var map = new JsonObject();
            if (list is JsonArray arr)
            {
                foreach (JsonNode? item in arr)
                {
                    if (item is JsonObject rec && Str(rec["id"]) is { } id) map[id] = rec.DeepClone();
                }
            }
            else if (list is JsonObject m)
            {
                foreach (var kv in m)
                {
                    if (kv.Value is not JsonObject rec) continue;
                    JsonObject copy = (JsonObject)rec.DeepClone();
                    if (Str(copy["id"]) is null) copy["id"] = kv.Key;
                    map[kv.Key] = copy;
                }
            }
            else return null;
            return map;
        }
        catch (JsonException) { MoveToBad(DevicesPath); return null; }
    }

    private void WriteAtomic(string path, string content)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            _options.BeforeReplaceHook?.Invoke();
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }

    // Sets one devices.json field, creating the device record when absent; other fields stay untouched. Persist with Save().
    public void SetDeviceField(string deviceId, string field, JsonNode? value)
    {
        if (_devices[deviceId] is not JsonObject rec)
        {
            rec = new JsonObject { ["id"] = deviceId };
            _devices[deviceId] = rec;
        }
        rec[field] = value;
        _devicesLoaded = true;
        MarkDev(deviceId, field);
    }

    // Removes the device record and saves; false (nothing written) when the id has no record in memory nor on disk.
    public bool ForgetDevice(string deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return false;
        lock (DirLock)
        {
            if (!_devices.ContainsKey(deviceId))
            {
                try
                {
                    if (ReadDevicesFromDisk()?.ContainsKey(deviceId) != true) return false;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    LogError($"Cannot read {DevicesPath}: {e.Message}");
                    return false;
                }
            }
            _devices.Remove(deviceId);
            _dirtyDev[deviceId] = new HashSet<string>(); // dirty id without a memory record: SaveCore drops the disk row
            _devicesLoaded = true;
            Save();
            return true;
        }
    }

    // (id, name) pairs from devices.json read fresh on every call; Name = record name or id when missing/empty.
    public IReadOnlyList<(string Id, string Name)> KnownDevices()
    {
        lock (DirLock)
        {
            JsonObject? map;
            try { map = ReadDevicesFromDisk(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LogError($"Cannot read {DevicesPath}: {e.Message}");
                return LastKnown.TryGetValue(DirKey, out var last) ? last : Array.Empty<(string, string)>();
            }
            if (map is null) return LastKnown[DirKey] = Array.Empty<(string, string)>();
            var result = new List<(string, string)>();
            foreach (var kv in map)
            {
                string id = kv.Key;
                string? name = kv.Value is JsonObject rec ? Str(rec["name"]) : null;
                result.Add((id, string.IsNullOrEmpty(name) ? id : name));
            }
            return LastKnown[DirKey] = result;
        }
    }

    // devices.json field of a device record, null when absent.
    public JsonNode? GetDeviceField(string deviceId, string field)
        => _devices[deviceId] is JsonObject rec && rec.TryGetPropertyValue(field, out JsonNode? v) ? v : null;

    // Moves the legacy device row to the new key in place (other rows and unknown fields untouched); false = nothing written.
    // devices.json.bak keeps the oldest pre-migration copy and is never overwritten.
    public static bool MigrateDeviceId(string settingsDir, string legacyId, string newId)
    {
        if (string.IsNullOrEmpty(legacyId) || string.IsNullOrEmpty(newId) || legacyId == newId) return false;
        var s = new SettingsStore(settingsDir);
        lock (s.DirLock)
        {
            if (!File.Exists(s.DevicesPath)) return false;
            JsonNode? root;
            try { root = JsonNode.Parse(File.ReadAllText(s.DevicesPath)); }
            catch (JsonException) { return false; }

            JsonNode? list = root is JsonObject ro && ro.TryGetPropertyValue("devices", out JsonNode? d) ? d : root;
            if (list is JsonArray arr)
            {
                if (arr.Any(i => i is JsonObject r && Str(r["id"]) == newId)) return false;
                if (arr.FirstOrDefault(i => i is JsonObject r && Str(r["id"]) == legacyId) is not JsonObject legacyRec) return false;
                legacyRec["id"] = newId;
            }
            else if (list is JsonObject map)
            {
                if (map.ContainsKey(newId) || map[legacyId] is not JsonObject legacyRec) return false;
                map.Remove(legacyId);
                legacyRec["id"] = newId;
                map[newId] = legacyRec;
            }
            else return false;

            string bak = s.DevicesPath + ".bak";
            if (!File.Exists(bak)) File.Copy(s.DevicesPath, bak);
            s.WriteAtomic(s.DevicesPath, root!.ToJsonString(Indented));
            Migrated.GetOrAdd(s.DirKey, _ => new(StringComparer.Ordinal))[legacyId] = 0;
            return true;
        }
    }
}
