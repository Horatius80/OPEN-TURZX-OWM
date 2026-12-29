// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Formats.Nrbf;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace OpenTurzx.Core.Settings;

// S08 sec 4.4 best-effort settings import. The stream is read as a plain NRBF class-member tree; no type is instantiated.
// Members of sec 4.4.3 (shop / account) are never accessed.

// Selected = checkbox default (sec 4.4.4); SkipReason non-null = greyed row, never applied.
// OptInValue: value written only when the user ticks the row (update.checkEnabled, sec 4.4.2 NoUpdate).
public sealed record LegacyImportChange(string Field, string? Old, string? New,
    bool Selected = true, string? SkipReason = null, string? OptInValue = null);

public sealed record LegacyImportPreview(bool Readable, string Message, IReadOnlyList<LegacyImportChange> Changes, IReadOnlyList<string> LoggedTypeNames);

public static class LegacyImport
{
    public const string CouldNotImport = "could not import";
    private const string RootClass = "UsbMonitorL.AppConfig";
    private const string CityHintField = "weather city search";
    private static readonly string[] Langs = { "zh-Hans", "en", "ja", "fr", "ko", "zh-Hant" };
    private static readonly HashSet<string> BoolKeys = new()
    {
        "update.checkEnabled", "telemetry.hideDisks", "shell.autostart", "shell.msgOnBoot", "shell.compatStart",
    };
    private static readonly HashSet<string> StringKeys = new() { "language", "display.units", "telemetry.netcard", "telemetry.cpuTempSensor", "telemetry.cpuUsageSource" };
    private static readonly HashSet<string> DeviceBoolKeys = new() { "hideData", "burnPrevent", "offlineClock" };
    private static readonly HashSet<string> DeviceIntKeys = new() { "brightness", "sleepDelayMin", "rotation", "flip", "startMode", "offlineMode" };

    private static LegacyImportPreview Fail(IReadOnlyList<string>? names = null) =>
        new(false, CouldNotImport, Array.Empty<LegacyImportChange>(), names ?? Array.Empty<string>());

    public static LegacyImportPreview Preview(Stream nrbf, SettingsModel current)
    {
        ClassRecord root;
        try
        {
            byte[] data = ReadAll(nrbf);
            SerializationRecord rec = NrbfDecoder.Decode(new MemoryStream(data), new PayloadOptions(), leaveOpen: false);
            if (rec is not ClassRecord rc) return Fail();
            if (rc.TypeName.FullName != RootClass) return Fail(new[] { rc.TypeName.FullName });
            root = rc;
        }
        catch (Exception)
        {
            return Fail();
        }

        var rows = new List<LegacyImportChange>();
        string? Old(string key) => Fmt(current.Get(key));
        void Add(string key, string? value, bool selected = true, string? optIn = null) =>
            rows.Add(new LegacyImportChange(key, Old(key), value, selected, null, optIn));
        void Skip(string key, string reason) => rows.Add(new LegacyImportChange(key, Old(key), Old(key), false, reason));

        // Global members.
        if (TryInt(root, "LangCode", out int lang) && lang >= 0 && lang < Langs.Length) Add("language", Langs[lang]);
        else Skip("language", "unsupported or missing LangCode");

        if (TryBool(root, "Fahrenheit", out bool fahrenheit)) Add("display.units", fahrenheit ? "imperial" : "metric");
        else Skip("display.units", "missing Fahrenheit");

        // NoUpdate: untrusted (unused in the newest original version); row stays unchanged unless the user ticks it.
        string? cur = Old("update.checkEnabled") ?? "false";
        rows.Add(TryBool(root, "NoUpdate", out bool noUpdate)
            ? new LegacyImportChange("update.checkEnabled", cur, cur, false, null, (!noUpdate) ? "true" : "false")
            : new LegacyImportChange("update.checkEnabled", cur, cur, false, "missing NoUpdate"));

        AddBool(root, "IsUnReadHardDisk", "telemetry.hideDisks", Add, Skip);
        AddString(root, "netcardName", "telemetry.netcard", Add, Skip);
        AddString(root, "CpuTempSensorSubName", "telemetry.cpuTempSensor", Add, Skip);
        AddString(root, "CpuUsedSubName", "telemetry.cpuUsageSource", Add, Skip);

        if (TryBool(root, "AutoStart", out bool auto)) Add("shell.autostart", Bool(auto), selected: false);
        else Skip("shell.autostart", "missing AutoStart");
        AddBool(root, "MsgShowOnBoot", "shell.msgOnBoot", Add, Skip);
        AddBool(root, "SleepMode", "shell.compatStart", Add, Skip);

        // Per-device members (rows carry the bare key; device mapping is done by the caller).
        if (TryByte(root, "Brightness", out byte br)) Add("brightness", BrightnessPercent(br).ToString(CultureInfo.InvariantCulture));
        else Skip("brightness", "missing Brightness");
        AddDevBool(root, "BurnPrevent", "burnPrevent", rows);
        AddDevBool(root, "HideData", "hideData", rows);
        AddDevBool(root, "IsOfflineClock", "offlineClock", rows);
        if (TryByte(root, "sleepDelay", out byte sd)) Add("sleepDelayMin", sd.ToString(CultureInfo.InvariantCulture));
        else Skip("sleepDelayMin", "missing sleepDelay");
        if (TryInt(root, "rotateLcd", out int rot) && rot is >= 0 and <= 3) Add("rotation", (rot * 90).ToString(CultureInfo.InvariantCulture));
        else Skip("rotation", "unsupported rotateLcd");
        if (TryByte(root, "imgFlip", out byte flip) && flip <= 3) Add("flip", flip.ToString(CultureInfo.InvariantCulture));
        else Skip("flip", "unsupported imgFlip");
        if (TryByte(root, "startMode", out byte sm) && sm <= 2) Add("startMode", sm.ToString(CultureInfo.InvariantCulture));
        else Skip("startMode", "unsupported startMode");
        if (TryByte(root, "offLineMode", out byte om) && om <= 2) Add("offlineMode", om.ToString(CultureInfo.InvariantCulture));
        else Skip("offlineMode", "unsupported offLineMode");
        // Theme name match needs the library; unmatched -> skipped (sec 4.4.2).
        rows.Add(new LegacyImportChange("activeThemeId", null, null, false, "no matching theme"));

        if (TryString(root, "CityName", out string city) && city.Length > 0)
        {
            int cut = city.IndexOf(" / ", StringComparison.Ordinal);
            string text = (cut >= 0 ? city[..cut] : city).Trim();
            if (text.Length > 0) rows.Add(new LegacyImportChange(CityHintField, null, text, false));
        }

        return new LegacyImportPreview(true, string.Empty, rows, Array.Empty<string>());
    }

    // Writes the selected, non-skipped global rows and, for every id in deviceIds, the device rows; saves once. The city hint is not written here.
    public static void Apply(LegacyImportPreview preview, SettingsStore store, IReadOnlyCollection<string>? deviceIds = null)
    {
        if (!preview.Readable) return;
        foreach (LegacyImportChange c in preview.Changes)
        {
            if (!c.Selected || c.SkipReason is not null) continue;
            string? value = c.OptInValue ?? c.New;
            if (value is null) continue;
            if (BoolKeys.Contains(c.Field) && bool.TryParse(value, out bool b)) store.Model.Set(c.Field, JsonValue.Create(b));
            else if (StringKeys.Contains(c.Field)) store.Model.Set(c.Field, JsonValue.Create(value));
            else if (deviceIds is null) continue;
            else if (DeviceBoolKeys.Contains(c.Field) && bool.TryParse(value, out bool db))
                foreach (string id in deviceIds) store.SetDeviceField(id, c.Field, JsonValue.Create(db));
            else if (DeviceIntKeys.Contains(c.Field) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int di))
                foreach (string id in deviceIds) store.SetDeviceField(id, c.Field, JsonValue.Create(di));
        }
        store.Save();
    }

    private static byte[] ReadAll(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string? Fmt(JsonNode? n) =>
        n is null ? null : n is JsonValue v && v.TryGetValue(out string? s) ? s : n.ToJsonString();

    private static string Bool(bool b) => b ? "true" : "false";

    // sec 4.4.2 Brightness: legacy byte 1-255 becomes percent 0-100; byte 0 stays 0.
    private static int BrightnessPercent(byte br) =>
        br == 0 ? 0 : Math.Max(1, (int)Math.Round(br * 100 / 255.0, MidpointRounding.AwayFromZero));

    private static void AddBool(ClassRecord r, string member, string key, Action<string, string?, bool, string?> add, Action<string, string> skip)
    {
        if (TryBool(r, member, out bool v)) add(key, Bool(v), true, null);
        else skip(key, "missing " + member);
    }

    private static void AddString(ClassRecord r, string member, string key, Action<string, string?, bool, string?> add, Action<string, string> skip)
    {
        if (TryString(r, member, out string v) && v.Length > 0) add(key, v, true, null);
        else skip(key, "missing " + member);
    }

    private static void AddDevBool(ClassRecord r, string member, string key, List<LegacyImportChange> rows)
    {
        rows.Add(TryBool(r, member, out bool v)
            ? new LegacyImportChange(key, null, Bool(v))
            : new LegacyImportChange(key, null, null, false, "missing " + member));
    }

    private static string Wire(string name) => "<" + name + ">k__BackingField";

    private static bool TryBool(ClassRecord r, string name, out bool v)
    {
        v = false;
        try { if (!r.HasMember(Wire(name)) || r.GetRawValue(Wire(name)) is not bool b) return false; v = b; return true; }
        catch (Exception) { return false; }
    }

    private static bool TryByte(ClassRecord r, string name, out byte v)
    {
        v = 0;
        try { if (!r.HasMember(Wire(name)) || r.GetRawValue(Wire(name)) is not byte b) return false; v = b; return true; }
        catch (Exception) { return false; }
    }

    private static bool TryInt(ClassRecord r, string name, out int v)
    {
        v = 0;
        try { if (!r.HasMember(Wire(name)) || r.GetRawValue(Wire(name)) is not int i) return false; v = i; return true; }
        catch (Exception) { return false; }
    }

    private static bool TryString(ClassRecord r, string name, out string v)
    {
        v = string.Empty;
        try
        {
            if (!r.HasMember(Wire(name))) return false;
            object? raw = r.GetRawValue(Wire(name));
            if (raw is string s) { v = s; return true; }
            if (raw is SerializationRecord sr && sr.RecordType == SerializationRecordType.BinaryObjectString) { v = r.GetString(Wire(name)) ?? string.Empty; return true; }
            return false;
        }
        catch (Exception) { return false; }
    }

}
