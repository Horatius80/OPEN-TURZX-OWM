// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// S08 sec 7 acceptance tests A09-A11 (S08 sec 4.4 migration, member table 4.4.2-4.4.4).
// Synthetic fixtures only, built with the S04 NRBF writer. Wire names are "<Name>k__BackingField" (sec 4.4.1).
// KNOWN FIXTURE GAP: NrbfWriter has no int[] / List<int> kind, so customColor and LikeList cannot be encoded yet.
// Preview_KeysMatchSpec_4_4_4 therefore fails for fixture reasons on the two array keys until NrbfWriter gets an Int32 array kind.
public sealed class LegacyImportTests : IDisposable
{
    private const string ShopLoginSentinel = "OTSENT-shop-login-9a2d03";
    private const string ShopPasswordSentinel = "OTSENT-shop-pass-5c1e77";
    private const string UserNameSentinel = "OTSENT-user-name-3b8f41";
    private const string AvatarSentinel = "OTSENT-user-avatar-7e05c2";

    private const string CityHintMarker = "weather city search";

    // sec 4.4.4 preview keys, global part (10; T021: Fahrenheit -> display.units; burnPrevent/hideData/offlineClock are per-device rows).
    private static readonly string[] GlobalPreviewKeys =
    {
        "language", "display.units", "update.checkEnabled",
        "telemetry.hideDisks", "telemetry.netcard", "telemetry.cpuTempSensor", "telemetry.cpuUsageSource",
        "shell.autostart", "shell.msgOnBoot", "shell.compatStart",
    };

    // sec 4.4.4 preview keys, per-device part (10; T021: no sleepMode row, SleepMode is shell.compatStart only).
    private static readonly string[] DevicePreviewKeys =
    {
        "brightness", "hideData", "burnPrevent", "offlineClock", "sleepDelayMin", "rotation", "flip", "startMode", "offlineMode", "activeThemeId",
    };

    private readonly string _dir;

    public LegacyImportTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-legacy-import-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string SettingsDir => Path.Combine(_dir, "app");

    private SettingsStore NewStore()
    {
        var store = new SettingsStore(SettingsDir);
        store.Load();
        store.Save();
        return store;
    }

    // Default member values of a synthetic AppConfig (sec 4.4.2 names; both files hold the same class).
    private static (string Name, object Value)[] Defaults() => new (string, object)[]
    {
        ("LangCode", 1), ("Fahrenheit", false), ("NoUpdate", false), ("Brightness", (byte)80),
        ("SleepMode", false), ("sleepDelay", (byte)5), ("rotateLcd", 0), ("imgFlip", (byte)0),
        ("startMode", (byte)0), ("offLineMode", (byte)0), ("LastSelectThemeName", ""), ("PrevSelectThemeName", ""),
        ("ThemeIndex", 0), ("LastSelectThemeIndex", 0), ("IsLoopPlay", false), ("IsRandomPlay", false),
        ("BurnPrevent", false), ("HideData", false), ("IsOfflineClock", false), ("IsUnReadHardDisk", false),
        ("netcardName", ""), ("CpuTempSensorSubName", ""), ("CpuUsedSubName", ""), ("AutoStart", false),
        ("MsgShowOnBoot", false), ("CityName", ""), ("CityWeatherCode", ""), ("RTSS", false),
        ("cpuModel", ""), ("gpuModel", ""), ("ddrModel", ""), ("delayTime", 0), ("hmName", ""),
        ("isFisrtLoad", false), ("isGlacierFisrtLoad", false),
        // sec 4.4.3 never-imported members, sentinel values.
        ("shopUserName", ShopLoginSentinel), ("shopUserPwd", ShopPasswordSentinel),
        ("userName", UserNameSentinel), ("userAvatar", Encoding.ASCII.GetBytes(AvatarSentinel)),
    };

    private static NrbfWriter.Mem ToMem(string name, object v)
    {
        string wire = "<" + name + ">k__BackingField";
        return v switch
        {
            bool b => NrbfWriter.Bo(wire, b),
            byte u => NrbfWriter.U8(wire, u),
            int i => NrbfWriter.I32(wire, i),
            string s => NrbfWriter.St(wire, s),
            byte[] a => NrbfWriter.BA(wire, a),
            _ => throw new ArgumentException("unsupported fixture type", name),
        };
    }

    // Synthetic AppConfig stream: defaults with the given overrides applied by member name.
    private static byte[] AppConfigBytes(params (string Name, object Value)[] overrides)
    {
        var values = new List<(string Name, object Value)>(Defaults());
        foreach (var o in overrides)
        {
            int i = values.FindIndex(v => v.Name == o.Name);
            if (i >= 0) values[i] = o; else values.Add(o);
        }
        using var ms = new MemoryStream();
        var c = new NrbfWriter(ms);
        c.Header();
        c.Library(2, "UsbMonitorL, Version=4.1.1.2, Culture=neutral, PublicKeyToken=null");
        c.Class("UsbMonitorL.AppConfig", 2, false, 1, values.Select(v => ToMem(v.Name, v.Value)).ToArray());
        c.Finish();
        return ms.ToArray();
    }

    // Synthetic manufacturer .turtheme bytes via the S04 NRBF builder of TurthemeReaderTests (used as a foreign file).
    private static byte[] ThemeBytes(string name)
    {
        const BindingFlags priv = BindingFlags.NonPublic | BindingFlags.Static;
        var t = typeof(TurthemeReaderTests);
        var full = (TurthemeItem[])t.GetMethod("FullItems", priv)!.Invoke(null, null)!;
        var strip = t.GetMethod("Strip", priv)!;
        TurthemeItem[] items = full.Select(i => (TurthemeItem)strip.Invoke(null, new object[] { i, "4.1.1.2" })!).ToArray();
        byte[] png = System.Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        foreach (TurthemeItem it in items)
            foreach (PropertyInfo p in it.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.PropertyType == typeof(byte[]) && p.Name.EndsWith("Bitmap", StringComparison.Ordinal) && p.GetValue(it) is byte[])
                    p.SetValue(it, png);
        return (byte[])t.GetMethod("BuildThemeFile", priv)!.Invoke(null, new object[] { "4.1.1.2", name, 960, 320, false, 30, items })!;
    }

    private static Dictionary<string, string> Snapshot(string dir) =>
        Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .ToDictionary(f => f, f => System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))))
            : new Dictionary<string, string>();

    private static bool SameSnapshot(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var h) && h == kv.Value);

    private static bool ContainsAscii(byte[] haystack, string text) =>
        haystack.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;

    // Word-boundary key match, so the device prefix in device rows does not need a pinned format (sec 4.4.4 leaves it open).
    private static bool KeyMatches(string field, string key) =>
        field == key || (field.EndsWith(key, StringComparison.Ordinal)
            && !char.IsLetterOrDigit(field[field.Length - key.Length - 1]));

    private static LegacyImportChange Row(LegacyImportPreview p, string key) =>
        Assert.Single(p.Changes, c => KeyMatches(c.Field, key));

    private static bool IsCityHint(LegacyImportChange c) =>
        c.Field.Contains(CityHintMarker, StringComparison.OrdinalIgnoreCase)
        || (c.New ?? string.Empty).Contains(CityHintMarker, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void A09_ImportMapsPrimitiveFieldsIntoPreview()
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("Fahrenheit", true), ("HideData", true), ("LangCode", 1)));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.True(preview.Readable);
        Assert.Equal("en", Row(preview, "language").New);
        Assert.Equal("imperial", Row(preview, "display.units").New);
        Assert.Equal("true", Row(preview, "hideData").New);
        Assert.Equal("false", Row(preview, "burnPrevent").New);
        Assert.Contains(preview.Changes, c => KeyMatches(c.Field, "update.checkEnabled"));
    }

    [Fact]
    public void A09_PreviewWritesNothing_ApplyWritesAfterConfirm()
    {
        SettingsStore store = NewStore();
        Dictionary<string, string> before = Snapshot(SettingsDir);
        Assert.NotEmpty(before);
        using var ms = new MemoryStream(AppConfigBytes(("LangCode", 3)));
        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);
        Assert.True(preview.Readable);
        Assert.True(SameSnapshot(before, Snapshot(SettingsDir)), "preview changed files on disk before confirm");

        LegacyImport.Apply(preview, store);

        Assert.False(SameSnapshot(before, Snapshot(SettingsDir)), "apply wrote nothing");
        JsonNode? saved = JsonNode.Parse(File.ReadAllText(Path.Combine(SettingsDir, "settings.json")));
        Assert.Equal("fr", saved?["language"]?.GetValue<string>());
    }

    // sec 4.4.2 NoUpdate: original true = updates OFF. Untrusted in the newest version, so the preview row stays unchanged (off).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A09_NoUpdatePolarity_CheckEnabledStaysOff(bool noUpdate)
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("NoUpdate", noUpdate)));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        LegacyImportChange row = Row(preview, "update.checkEnabled");
        Assert.Equal("false", row.New);
        Assert.Equal(row.Old, row.New);
    }

    [Fact]
    public void A09_NoUpdateTrue_ApplyKeepsCheckEnabledOff()
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("NoUpdate", true)));
        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        LegacyImport.Apply(preview, store);

        JsonNode? saved = JsonNode.Parse(File.ReadAllText(Path.Combine(SettingsDir, "settings.json")));
        Assert.False(saved?["update"]?["checkEnabled"]?.GetValue<bool>());
    }

    // sec 4.4.2 LangCode: 0 zh-Hans, 1 en, 2 ja, 3 fr, 4 ko, 5 zh-Hant. Anything else (cs/sk/hu/de unreachable) is skipped.
    [Theory]
    [InlineData(0, "zh-Hans")]
    [InlineData(1, "en")]
    [InlineData(2, "ja")]
    [InlineData(3, "fr")]
    [InlineData(4, "ko")]
    [InlineData(5, "zh-Hant")]
    public void A09_LangCodeMapping_MapsEnumOrder(int langCode, string expected)
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("LangCode", langCode)));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.Equal(expected, Row(preview, "language").New);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(9)]
    public void A09_LangCodeOutOfRange_SkippedLanguageUnchanged(int langCode)
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("LangCode", langCode)));
        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        LegacyImport.Apply(preview, store);

        JsonNode? saved = JsonNode.Parse(File.ReadAllText(Path.Combine(SettingsDir, "settings.json")));
        Assert.Equal("auto", saved?["language"]?.GetValue<string>());
    }

    // sec 4.4.2 rotateLcd: 0,1,2,3 -> 0,90,180,270 (per-device file member).
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "90")]
    [InlineData(2, "180")]
    [InlineData(3, "270")]
    public void A09_PerDeviceFile_RotationMapping(int rotateLcd, string expected)
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("rotateLcd", rotateLcd)));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.Equal(expected, Row(preview, "rotation").New);
    }

    // S21g: legacy SleepMode imports to shell.compatStart (same pattern as MsgShowOnBoot -> shell.msgOnBoot).
    [Fact]
    public void S21g_LegacySleepMode_PreviewsAs_ShellCompatStart_True()
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("SleepMode", true)));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.True(preview.Readable);
        Assert.Equal("true", Row(preview, "shell.compatStart").New);
    }

    // sec 4.4.2 per-device members (config_<id>.data): direct / clamped values carried into device rows.
    [Fact]
    public void A09_PerDeviceFile_MembersMappedIntoDeviceRows()
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(
            ("Brightness", (byte)40), ("SleepMode", true), ("sleepDelay", (byte)15),
            ("startMode", (byte)1), ("offLineMode", (byte)2)));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.True(preview.Readable);
        Assert.Equal("16", Row(preview, "brightness").New);
        Assert.DoesNotContain(preview.Changes, c => KeyMatches(c.Field, "sleepMode"));
        Assert.Equal("15", Row(preview, "sleepDelayMin").New);
        Assert.Equal("1", Row(preview, "startMode").New);
        Assert.Equal("2", Row(preview, "offlineMode").New);
    }

    // sec 4.4.3 + A10: shop/account members never appear in preview, log names, or any written file.
    [Fact]
    public void A10_ShopCredentials_NeverPreviewedOrWritten()
    {
        SettingsStore store = NewStore();
        byte[] data = AppConfigBytes();
        string[] sentinels = { ShopLoginSentinel, ShopPasswordSentinel, UserNameSentinel, AvatarSentinel };
        foreach (string s in sentinels)
            Assert.True(ContainsAscii(data, s), "precondition: fixture carries sentinel " + s);
        using var ms = new MemoryStream(data);
        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        LegacyImport.Apply(preview, store);

        string previewText = preview.Message + "\n" + string.Join("\n", preview.Changes.Select(c => c.Field + "|" + c.Old + "|" + c.New))
            + "\n" + string.Join("\n", preview.LoggedTypeNames);
        foreach (string s in sentinels)
            Assert.DoesNotContain(s, previewText);
        string[] files = Directory.GetFiles(SettingsDir, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (string f in files)
        {
            byte[] bytes = File.ReadAllBytes(f);
            foreach (string s in sentinels)
                Assert.False(ContainsAscii(bytes, s), $"sentinel {s} written to {Path.GetFileName(f)}");
        }
    }

    // sec 4.4.4: preview keys equal the spec list exactly; the city hint row is the only extra row and writes no key.
    [Fact]
    public void Preview_KeysMatchSpec_4_4_4()
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("CityName", "Berlin / DE")));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.True(preview.Readable);
        string[] allowed = GlobalPreviewKeys.Concat(DevicePreviewKeys).ToArray();
        Assert.Equal(20, allowed.Length);
        foreach (string key in allowed)
            Assert.Contains(preview.Changes, c => KeyMatches(c.Field, key));
        List<string> unexpected = preview.Changes
            .Where(c => !IsCityHint(c) && !allowed.Any(k => KeyMatches(c.Field, k)))
            .Select(c => c.Field).ToList();
        Assert.Empty(unexpected);
    }

    // S08 SCOPE4 / A46: IsLoopPlay/IsRandomPlay are dropped: never previewed, never imported.
    [Fact]
    public void A46_IsLoopPlayIsRandomPlay_NotPreviewed_NotImported()
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("IsLoopPlay", true), ("IsRandomPlay", true), ("Fahrenheit", true)));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.True(preview.Readable);
        Assert.Contains(preview.Changes, c => KeyMatches(c.Field, "display.units"));
        Assert.DoesNotContain(preview.Changes, c => KeyMatches(c.Field, "themes.loop"));
        Assert.DoesNotContain(preview.Changes, c => KeyMatches(c.Field, "themes.random"));
        LegacyImport.Apply(preview, store);
        Assert.Null(store.Model.Get("themes.loop"));
        Assert.Null(store.Model.Get("themes.random"));
    }

    // sec 4.4.4 hint row: text before the first " / " is prefilled; no settings key is written for it.
    [Fact]
    public void A09_CityHint_PrefillsTextBeforeSlash_NoKeyWritten()
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream(AppConfigBytes(("CityName", "Berlin / DE")));
        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        LegacyImportChange hint = Assert.Single(preview.Changes, IsCityHint);
        string text = (hint.New ?? string.Empty) + hint.Field;
        Assert.Contains("Berlin", text);
        Assert.DoesNotContain(" / ", text);

        LegacyImport.Apply(preview, store);
        string json = File.ReadAllText(Path.Combine(SettingsDir, "settings.json"));
        Assert.DoesNotContain("Berlin", json);
    }

    [Fact]
    public void A11_UnreadableFile_CouldNotImport_SettingsUnchanged()
    {
        SettingsStore store = NewStore();
        Dictionary<string, string> before = Snapshot(SettingsDir);
        using var ms = new MemoryStream(new byte[] { 0x13, 0x37, 0x00, 0x42, 0xFF, 0x00 });

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.False(preview.Readable);
        Assert.Equal("could not import", preview.Message);
        Assert.Empty(preview.Changes);
        Assert.True(SameSnapshot(before, Snapshot(SettingsDir)), "settings changed by failed import");
    }

    [Fact]
    public void A11_ForeignNrbfFile_CouldNotImport()
    {
        SettingsStore store = NewStore();
        Dictionary<string, string> before = Snapshot(SettingsDir);
        using var ms = new MemoryStream(ThemeBytes("Foreign Layout"));

        LegacyImportPreview preview = LegacyImport.Preview(ms, store.Model);

        Assert.False(preview.Readable);
        Assert.Equal("could not import", preview.Message);
        Assert.Empty(preview.Changes);
        Assert.True(SameSnapshot(before, Snapshot(SettingsDir)), "settings changed by failed import");
    }

    // sec 4.4.1: the only type check is the root class name UsbMonitorL.AppConfig.
    [Fact]
    public void A11_WrongRootClassName_CouldNotImport()
    {
        SettingsStore store = NewStore();
        using var ms = new MemoryStream();
        var c = new NrbfWriter(ms);
        c.Header();
        c.Library(1, "UsbMonitorL, Version=4.1.1.2, Culture=neutral, PublicKeyToken=null");
        c.Class("UsbMonitorL.SomethingElse", 1, false, null, NrbfWriter.Bo("<LangCode>k__BackingField", true));
        c.Finish();
        using var input = new MemoryStream(ms.ToArray());

        LegacyImportPreview preview = LegacyImport.Preview(input, store.Model);

        Assert.False(preview.Readable);
        Assert.Equal("could not import", preview.Message);
        Assert.Empty(preview.Changes);
    }

    // Header root id 1 names the library record (not the class record). No re-pointing: the file is not readable.
    [Fact]
    public void A11_RootIdPointsAtLibraryRecord_CouldNotImport()
    {
        SettingsStore store = NewStore();
        Dictionary<string, string> before = Snapshot(SettingsDir);
        using var ms = new MemoryStream();
        var c = new NrbfWriter(ms);
        c.Header();
        c.Library(1, "UsbMonitorL, Version=4.1.1.2, Culture=neutral, PublicKeyToken=null");
        c.Class("UsbMonitorL.AppConfig", 1, false, null, NrbfWriter.Bo("<LangCode>k__BackingField", true));
        c.Finish();
        using var input = new MemoryStream(ms.ToArray());

        LegacyImportPreview preview = LegacyImport.Preview(input, store.Model);

        Assert.False(preview.Readable);
        Assert.Equal("could not import", preview.Message);
        Assert.Empty(preview.Changes);
        Assert.True(SameSnapshot(before, Snapshot(SettingsDir)), "settings changed by failed import");
    }

    // ---- T021: scope-correct Apply (global vs devices.json rows) ----
    private static readonly string[] TwoIds = { "Serial:AAA111", "Serial:BBB222" };

    private LegacyImportPreview PreviewOf(SettingsStore store, params (string Name, object Value)[] overrides)
    {
        using var ms = new MemoryStream(AppConfigBytes(overrides));
        LegacyImportPreview p = LegacyImport.Preview(ms, store.Model);
        Assert.True(p.Readable);
        return p;
    }

    private string DevicesPath => Path.Combine(SettingsDir, "devices.json");

    private JsonNode SettingsJson() => JsonNode.Parse(File.ReadAllText(Path.Combine(SettingsDir, "settings.json")))!;

    private JsonNode Rec(string id)
    {
        JsonNode? r = DeviceRec(id);
        Assert.NotNull(r);
        return r!;
    }

    private JsonNode? DeviceRec(string id) =>
        File.Exists(DevicesPath) ? JsonNode.Parse(File.ReadAllText(DevicesPath))?["devices"]?[id] : null;

    [Theory]
    [InlineData(true, "imperial")]
    [InlineData(false, "metric")]
    public void Apply_Fahrenheit_WritesDisplayUnits(bool fahrenheit, string expected)
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("Fahrenheit", fahrenheit));

        LegacyImport.Apply(p, store, TwoIds);

        JsonNode saved = SettingsJson();
        Assert.Equal(expected, saved["display"]?["units"]?.GetValue<string>());
        Assert.Null(saved["display"]?["fahrenheit"]);
    }

    [Fact]
    public void Apply_FahrenheitMissing_UnitsRowSkipped_UnitsUnchanged()
    {
        SettingsStore store = NewStore();
        using var raw = new MemoryStream();
        var c = new NrbfWriter(raw);
        c.Header();
        c.Library(2, "UsbMonitorL, Version=4.1.1.2, Culture=neutral, PublicKeyToken=null");
        c.Class("UsbMonitorL.AppConfig", 2, false, 1, NrbfWriter.I32("<LangCode>k__BackingField", 1));
        c.Finish();
        using var input = new MemoryStream(raw.ToArray());

        LegacyImportPreview p = LegacyImport.Preview(input, store.Model);
        LegacyImport.Apply(p, store, TwoIds);

        Assert.NotNull(Row(p, "display.units").SkipReason);
        Assert.Equal("metric", SettingsJson()["display"]?["units"]?.GetValue<string>());
    }

    [Fact]
    public void Apply_NoRemovedGlobalKeysWritten()
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("Fahrenheit", true), ("BurnPrevent", true), ("HideData", true), ("IsOfflineClock", true));

        LegacyImport.Apply(p, store, TwoIds);

        string json = File.ReadAllText(Path.Combine(SettingsDir, "settings.json"));
        foreach (string k in new[] { "hideData", "burnPrevent", "offlineClock", "fahrenheit" })
            Assert.DoesNotContain("\"" + k + "\"", json);
    }

    [Fact]
    public void Apply_DeviceRows_PersistedForEveryKnownId()
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("BurnPrevent", true), ("HideData", true), ("IsOfflineClock", true),
            ("Brightness", (byte)40), ("sleepDelay", (byte)15), ("rotateLcd", 2), ("imgFlip", (byte)1),
            ("startMode", (byte)1), ("offLineMode", (byte)2));

        LegacyImport.Apply(p, store, TwoIds);

        foreach (string id in TwoIds)
        {
            JsonNode? rec = DeviceRec(id);
            Assert.NotNull(rec);
            Assert.True(rec!["burnPrevent"]!.GetValue<bool>());
            Assert.True(rec["hideData"]!.GetValue<bool>());
            Assert.True(rec["offlineClock"]!.GetValue<bool>());
            Assert.Equal(16, rec["brightness"]!.GetValue<int>());
            Assert.Equal(15, rec["sleepDelayMin"]!.GetValue<int>());
            Assert.Equal(180, rec["rotation"]!.GetValue<int>());
            Assert.Equal(1, rec["flip"]!.GetValue<int>());
            Assert.Equal(1, rec["startMode"]!.GetValue<int>());
            Assert.Equal(2, rec["offlineMode"]!.GetValue<int>());
            Assert.Null(rec["sleepMode"]);
        }
        Assert.Equal(2, ((JsonObject)JsonNode.Parse(File.ReadAllText(DevicesPath))!["devices"]!).Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Apply_NoKnownDevices_NoDeviceRowsNoOrphans(int mode)
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("LangCode", 3), ("Brightness", (byte)40), ("HideData", true));

        if (mode == 0) LegacyImport.Apply(p, store, Array.Empty<string>());
        else LegacyImport.Apply(p, store);

        Assert.False(File.Exists(DevicesPath), "devices.json must not be created without known ids");
        Assert.Equal("fr", SettingsJson()["language"]?.GetValue<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Apply_SleepMode_OnlyShellCompatStart(bool sleep)
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("SleepMode", sleep), ("Brightness", (byte)50));

        LegacyImport.Apply(p, store, TwoIds);

        Assert.Equal(sleep, SettingsJson()["shell"]?["compatStart"]?.GetValue<bool>());
        foreach (string id in TwoIds)
        {
            Assert.NotNull(DeviceRec(id));
            Assert.Null(DeviceRec(id)!["sleepMode"]);
        }
    }

    [Fact]
    public void Apply_GlobalsStayGlobal_NotInDeviceRecords()
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("LangCode", 2), ("IsUnReadHardDisk", true), ("netcardName", "Eth0"),
            ("MsgShowOnBoot", true), ("Brightness", (byte)50));

        LegacyImport.Apply(p, store, TwoIds);

        JsonNode saved = SettingsJson();
        Assert.Equal("ja", saved["language"]?.GetValue<string>());
        Assert.True(saved["telemetry"]?["hideDisks"]?.GetValue<bool>());
        Assert.Equal("Eth0", saved["telemetry"]?["netcard"]?.GetValue<string>());
        Assert.True(saved["shell"]?["msgOnBoot"]?.GetValue<bool>());
        foreach (string id in TwoIds)
        {
            JsonNode? rec = DeviceRec(id);
            Assert.NotNull(rec);
            foreach (string k in new[] { "language", "telemetry", "msgOnBoot", "autostart", "hideDisks", "netcard" })
                Assert.Null(rec![k]);
        }
    }

    [Fact]
    public void Apply_Idempotent_SecondApplyLeavesFilesIdentical()
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("Fahrenheit", true), ("HideData", true), ("Brightness", (byte)55), ("SleepMode", true));
        LegacyImport.Apply(p, store, TwoIds);
        Assert.True(File.Exists(DevicesPath), "first apply must write devices.json");
        Dictionary<string, string> first = Snapshot(SettingsDir);

        LegacyImport.Apply(p, store, TwoIds);

        Assert.True(SameSnapshot(first, Snapshot(SettingsDir)), "second apply changed files");
    }

    [Fact]
    public void Apply_PreservesExistingDeviceFields_OverwritesImportedOnes()
    {
        SettingsStore store = NewStore();
        string id = TwoIds[0];
        store.SetDeviceField(id, "name", JsonValue.Create("Desk panel"));
        store.SetDeviceField(id, "activeThemeId", JsonValue.Create("theme-7"));
        store.SetDeviceField(id, "brightness", JsonValue.Create(10));
        store.Save();
        LegacyImportPreview p = PreviewOf(store, ("Brightness", (byte)60));

        LegacyImport.Apply(p, store, TwoIds);

        JsonNode? rec = DeviceRec(id);
        Assert.Equal("Desk panel", rec!["name"]!.GetValue<string>());
        Assert.Equal("theme-7", rec["activeThemeId"]!.GetValue<string>());
        Assert.Equal(24, rec["brightness"]!.GetValue<int>());
    }

    [Fact]
    public void Apply_UntickedDeviceRow_NotWritten()
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("Brightness", (byte)60), ("rotateLcd", 1));
        var changes = p.Changes.Select(c => KeyMatches(c.Field, "brightness") ? c with { Selected = false } : c).ToList();

        LegacyImport.Apply(p with { Changes = changes }, store, TwoIds);

        JsonNode? rec = DeviceRec(TwoIds[0]);
        Assert.NotNull(rec);
        Assert.Null(rec!["brightness"]);
        Assert.Equal(90, rec["rotation"]!.GetValue<int>());
    }

    [Theory]
    [InlineData((byte)0, 0)]
    [InlineData((byte)1, 1)]
    [InlineData((byte)20, 8)]
    [InlineData((byte)40, 16)]
    [InlineData((byte)60, 24)]
    [InlineData((byte)80, 31)]
    [InlineData((byte)101, 40)]
    [InlineData((byte)170, 67)]
    [InlineData((byte)255, 100)]
    public void Apply_BrightnessPercent(byte legacy, int expected)
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("Brightness", legacy));

        LegacyImport.Apply(p, store, TwoIds);

        Assert.Equal(expected, Rec(TwoIds[0])["brightness"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(4)]
    [InlineData(-1)]
    public void Apply_RotateLcdOutOfRange_Skipped(int value)
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("rotateLcd", value), ("Brightness", (byte)50));

        LegacyImport.Apply(p, store, TwoIds);

        Assert.NotNull(Row(p, "rotation").SkipReason);
        Assert.NotNull(DeviceRec(TwoIds[0]));
        Assert.Null(Rec(TwoIds[0])["rotation"]);
    }

    [Theory]
    [InlineData("imgFlip", "flip")]
    [InlineData("startMode", "startMode")]
    [InlineData("offLineMode", "offlineMode")]
    public void Apply_ByteOutOfRange_Skipped(string member, string field)
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, (member, (byte)4), ("Brightness", (byte)50));

        LegacyImport.Apply(p, store, TwoIds);

        Assert.NotNull(Row(p, field).SkipReason);
        Assert.NotNull(DeviceRec(TwoIds[0]));
        Assert.Null(Rec(TwoIds[0])[field]);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)255)]
    public void Apply_SleepDelayBoundary_ImportedAsIs(byte legacy)
    {
        SettingsStore store = NewStore();
        LegacyImportPreview p = PreviewOf(store, ("sleepDelay", legacy));

        LegacyImport.Apply(p, store, TwoIds);

        Assert.Equal((int)legacy, Rec(TwoIds[0])["sleepDelayMin"]!.GetValue<int>());
    }

    [Fact]
    public void Apply_CorruptFile_NoWrites()
    {
        SettingsStore store = NewStore();
        Dictionary<string, string> before = Snapshot(SettingsDir);
        using var ms = new MemoryStream(new byte[] { 0x13, 0x37, 0x00, 0x42, 0xFF, 0x00 });
        LegacyImportPreview p = LegacyImport.Preview(ms, store.Model);

        LegacyImport.Apply(p, store, TwoIds);

        Assert.False(p.Readable);
        Assert.False(File.Exists(DevicesPath));
        Assert.True(SameSnapshot(before, Snapshot(SettingsDir)));
    }
}
