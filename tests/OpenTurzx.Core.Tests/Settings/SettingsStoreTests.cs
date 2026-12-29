// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

// S08 sec 7 acceptance tests A01-A08, A34, A35, A36. Headless: temp dir only, no UI, no input.
public sealed class SettingsStoreTests : IDisposable
{
    private const string Sentinel = "OTSENT-weather-key-7f3a91";

    private readonly string _dir;

    public SettingsStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string SettingsFile => Path.Combine(_dir, "settings.json");

    private string DevicesFile => Path.Combine(_dir, "devices.json");

    private string WeatherFile => Path.Combine(_dir, "weather.json");

    private static JsonNode? Parse(string json) => JsonNode.Parse(json);

    // A01 - S08 sec 4.2 defaults on a fresh, empty settings dir.
    [Fact]
    public void A01_FreshStart_EmptyDir_CreatesDefaults()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        store.Save();

        Assert.True(File.Exists(SettingsFile), "settings.json must be created on first save");
        SettingsModel m = store.Model;
        Assert.Equal("\"auto\"", m.Get("language")?.ToJsonString());
        // S35 DROP-KEY: telemetry.safeMode removed with the safe-mode feature.
        Assert.Null(m.Get("telemetry.safeMode"));
        Assert.Equal("false", m.Get("shell.autostart")?.ToJsonString());
        Assert.Equal("false", m.Get("update.checkEnabled")?.ToJsonString());
        // SCOPE2/SCOPE5: burnPrevent/offlineClock are per device; the global keys must not exist.
        Assert.Null(m.Get("display.burnPrevent"));
        Assert.Null(m.Get("display.offlineClock"));
    }

    // A02 - v2 (SCOPE) settings.json: every remaining field survives save + reload unchanged.
    // v1 -> v2 migration is covered by A40/A41 (SCOPE6), not here.
    [Fact]
    public void A02_RoundTrip_V2AllFields_DeepEqual()
    {
        const string nonDefault = """
        {
          "schemaVersion": 2,
          "language": "de",
          "ui": { "theme": "dark", "pseudoLocale": false },
          "window": { "x": 120, "y": 40, "monitor": "\\\\.\\DISPLAY2" },
          "shell": { "autostart": true, "autostartDelaySec": 45, "startMinimized": true, "closeExits": true, "msgOnBoot": true },
          "update": { "checkEnabled": true, "lastCheckUtc": "2026-11-01T10:00:00Z", "skipVersion": "1.2.3" },
          "display": { "units": "imperial" },
          "themes": { "likes": ["theme-a", "theme-b"], "libraryDir": "D:\\\\OTLib" },
          "telemetry": { "netcard": "Ethernet 2", "cpuTempSensor": "sensor-1", "cpuUsageSource": "perf", "hideDisks": true, "sensor": { "cpuVolt": "auto", "gpu": "auto", "cpuFan": "auto", "pump": "auto", "caseFan1": "auto", "caseFan2": "auto" }, "modelOverride": { "cpu": null, "gpu": null, "ram": null } },
          "fps": { "mode": "pinned", "pinExe": "game.exe", "ignoreBrowsers": false, "ignoreList": ["tool.exe"] },
          "editor": { "recoveryDir": "C:\\\\OT\\\\recovery" }
        }
        """;
        File.WriteAllText(SettingsFile, nonDefault);

        var first = new SettingsStore(_dir);
        first.Load();
        first.Save();
        Assert.Equal(Parse(nonDefault)!.ToJsonString(), Parse(File.ReadAllText(SettingsFile))!.ToJsonString());

        var reloaded = new SettingsStore(_dir);
        reloaded.Load();
        reloaded.Save();
        Assert.Equal(Parse(nonDefault)!.ToJsonString(), Parse(File.ReadAllText(SettingsFile))!.ToJsonString());
        Assert.Equal("\"dark\"", reloaded.Model.Get("ui.theme")?.ToJsonString());
    }

    // S21g - shell.compatStart is a bool, default false, and round-trips true through settings.json.
    [Fact]
    public void S21g_CompatStart_DefaultsFalse_RoundTripsTrue()
    {
        var fresh = new SettingsStore(_dir);
        fresh.Load();
        Assert.NotNull(fresh.Model.Get("shell.compatStart"));
        Assert.Equal("false", fresh.Model.Get("shell.compatStart")!.ToJsonString());

        File.WriteAllText(SettingsFile, "{ \"schemaVersion\": 2, \"shell\": { \"compatStart\": true } }");
        var reloaded = new SettingsStore(_dir);
        reloaded.Load();
        reloaded.Save();

        Assert.NotNull(reloaded.Model.Get("shell.compatStart"));
        Assert.Equal("true", reloaded.Model.Get("shell.compatStart")!.ToJsonString());
        Assert.Equal("true", Parse(File.ReadAllText(SettingsFile))!["shell"]!["compatStart"]!.ToJsonString());
    }

    // A03 - unknown keys in settings.json survive load + save unchanged.
    [Fact]
    public void A03_UnknownKeys_SurviveLoadAndSave()
    {
        File.WriteAllText(SettingsFile, """
        {
          "schemaVersion": 1,
          "futureFeature": { "enabled": true, "list": [1, 2, 3] },
          "shell": { "autostart": true, "customUnknown": "keep-me" }
        }
        """);

        var store = new SettingsStore(_dir);
        store.Load();
        store.Save();

        JsonNode? saved = Parse(File.ReadAllText(SettingsFile));
        Assert.Equal("{\"enabled\":true,\"list\":[1,2,3]}", saved?["futureFeature"]?.ToJsonString());
        Assert.Equal("\"keep-me\"", saved?["shell"]?["customUnknown"]?.ToJsonString());
    }

    // A04 - corrupt JSON loads defaults, keeps the bad file as settings.json.bad, raises one message flag.
    [Fact]
    public void A04_CorruptJson_LoadsDefaults_RenamesToBad_RaisesFlag()
    {
        const string corrupt = "{ \"schemaVersion\": 1, \"ui\": { \"theme\": ";
        File.WriteAllText(SettingsFile, corrupt);

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.True(File.Exists(SettingsFile + ".bad"), "corrupt file must be renamed to settings.json.bad");
        Assert.Equal(corrupt, File.ReadAllText(SettingsFile + ".bad"));
        Assert.Equal("\"system\"", store.Model.Get("ui.theme")?.ToJsonString());
        Assert.True(store.CorruptMessagePending, "one corrupt-file message flag must be raised");
    }

    // A05 - crash between temp write and replace leaves the previous settings.json byte-identical.
    [Fact]
    public void A05_AtomicSave_CrashBeforeReplace_KeepsPreviousFileIntact()
    {
        var first = new SettingsStore(_dir);
        first.Load();
        first.Model.Set("language", Parse("\"de\""));
        first.Save();
        byte[] before = File.ReadAllBytes(SettingsFile);

        var crashing = new SettingsStore(_dir, new SettingsStoreOptions
        {
            BeforeReplaceHook = () => throw new InvalidOperationException("simulated crash")
        });
        crashing.Load();
        crashing.Model.Set("language", Parse("\"fr\""));

        Assert.Throws<InvalidOperationException>(() => crashing.Save());
        Assert.Equal(before, File.ReadAllBytes(SettingsFile));
    }

    // A06 - out-of-range values are clamped on load (settings.json and devices.json).
    [Fact]
    public void A06_OutOfRangeValues_AreClamped()
    {
        File.WriteAllText(SettingsFile, """
        {
          "schemaVersion": 1,
          "shell": { "autostartDelaySec": 999 },
          "themes": { "cycleSeconds": 1 }
        }
        """);
        // SCOPE4: themes.cycleSeconds is removed; it must not be surfaced after load (migrated away, SCOPE6.3).
        File.WriteAllText(DevicesFile, """
        { "devices": { "dev-1": { "id": "dev-1", "rotation": 45 } } }
        """);

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.Equal("999", store.Model.Get("shell.autostartDelaySec")?.ToJsonString());
        Assert.Null(store.Model.Get("themes.cycleSeconds"));
        Assert.Equal("0", store.GetDeviceField("dev-1", "rotation")?.ToJsonString());
    }

    // A06 - start delay: any integer >= 0 is kept; negative, missing or invalid reads 0.
    [Theory]
    [InlineData("""{ "autostartDelaySec": 500 }""", "500")]
    [InlineData("""{ "autostartDelaySec": 2147483647 }""", "2147483647")]
    [InlineData("""{ "autostartDelaySec": -1 }""", "0")]
    [InlineData("""{ "autostartDelaySec": "x" }""", "0")]
    [InlineData("""{ "autostartDelaySec": null }""", "0")]
    [InlineData("""{ }""", "0")]
    public void A06_AutostartDelay_UnclampedAbove_DefaultZero(string shell, string expected)
    {
        File.WriteAllText(SettingsFile, $$"""{ "schemaVersion": 1, "shell": {{shell}} }""");

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.Equal(expected, store.Model.Get("shell.autostartDelaySec")?.ToJsonString());
    }

    // A07 - schemaVersion newer than known: loads, warns, unknown fields kept, number not downgraded.
    [Fact]
    public void A07_HigherSchemaVersion_LoadsWarns_NotDowngraded()
    {
        File.WriteAllText(SettingsFile, """
        {
          "schemaVersion": 3,
          "language": "de",
          "futureV3Block": { "keep": "yes" }
        }
        """);

        var store = new SettingsStore(_dir);
        store.Load();
        Assert.NotEmpty(store.Warnings);
        Assert.Equal("\"de\"", store.Model.Get("language")?.ToJsonString());

        store.Save();
        JsonNode? saved = Parse(File.ReadAllText(SettingsFile));
        Assert.Equal("3", saved?["schemaVersion"]?.ToJsonString());
        Assert.Equal("\"yes\"", saved?["futureV3Block"]?["keep"]?.ToJsonString());
    }

    // A08 - weather.json is byte-identical after settings saves; no plaintext key in any file of the dir.
    [Fact]
    public void A08_WeatherJsonUntouched_NoPlaintextKeyInAnyFile()
    {
        // Stand-in for the S07 DPAPI blob: opaque bytes, never the sentinel in clear.
        byte[] blob = Encoding.UTF8.GetBytes("{\"v\":1,\"blob\":\"AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA\"}");
        File.WriteAllBytes(WeatherFile, blob);
        byte[] weatherBefore = File.ReadAllBytes(WeatherFile);

        var store = new SettingsStore(_dir);
        store.Load();
        store.Model.Set("language", Parse("\"fr\""));
        store.Save();
        store.Model.Set("display.fahrenheit", Parse("true"));
        store.Save();

        Assert.Equal(weatherBefore, File.ReadAllBytes(WeatherFile));

        foreach (string file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            byte[] bytes = File.ReadAllBytes(file);
            Assert.DoesNotContain(Sentinel, Encoding.UTF8.GetString(bytes));
            Assert.DoesNotContain(Sentinel, Encoding.Unicode.GetString(bytes));
        }
    }

    // S09 WIN-FIX / S08 4.2 RED: window.width/height/maximized are never written; stored values ignored on load; position still saved.
    [Fact]
    public void WinFix_Save_NeverWritesWindowWidthHeightOrMaximized()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        store.Save();

        // S35 DROP-KEY: window.x/y/monitor are gone too, so the whole "window" section is absent from fresh defaults.
        JsonObject root = Parse(File.ReadAllText(SettingsFile))!.AsObject();
        Assert.False(root.ContainsKey("window"), "fresh settings must not write a window section (S35, S08 4.2).");
    }

    [Fact]
    public void WinFix_Load_IgnoresStoredSizeAndMaximized_PositionStillSaved()
    {
        const string stored = """
        {
          "schemaVersion": 2,
          "window": { "x": 120, "y": 40, "monitor": null }
        }
        """;
        File.WriteAllText(SettingsFile, stored);

        var store = new SettingsStore(_dir);
        store.Load();
        store.Save();

        JsonObject window = Parse(File.ReadAllText(SettingsFile))!["window"]!.AsObject();
        Assert.Equal("120", window["x"]?.ToJsonString());
        Assert.Equal("40", window["y"]?.ToJsonString());
        Assert.False(window.ContainsKey("width"), "stored window.width must be ignored and not written (S08 4.2.1).");
        Assert.False(window.ContainsKey("height"), "stored window.height must be ignored and not written (S08 4.2.1).");
        Assert.False(window.ContainsKey("maximized"), "stored window.maximized must be ignored and not written (S08 4.2.1).");
    }

    // A34 - fresh defaults for ui/window/fps/editor, and ui.theme "purple" loads as "system".
    [Fact]
    public void A34_Defaults_FreshSettings_MatchSpec()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        SettingsModel m = store.Model;

        Assert.Equal("\"system\"", m.Get("ui.theme")?.ToJsonString());
        // S35 DROP-KEY: window.x/y/monitor removed from defaults.
        Assert.Null(m.Get("window.x"));
        Assert.Null(m.Get("window.y"));
        Assert.Null(m.Get("window.monitor"));
        // S08 4.2 (S09 WIN-FIX): window.width/height/maximized REMOVED from defaults (replaces old maximized=false default).
        Assert.Null(m.Get("window.width"));
        Assert.Null(m.Get("window.height"));
        Assert.Null(m.Get("window.maximized"));
        // S35 DROP-KEY: fps pin/ignore settings and editor.recoveryDir removed; only fps.mode remains.
        Assert.Equal("\"auto\"", m.Get("fps.mode")?.ToJsonString());
        Assert.Null(m.Get("fps.ignoreBrowsers"));
        Assert.Null(m.Get("fps.ignoreList"));
        Assert.Null(m.Get("editor.recoveryDir"));
    }

    [Fact]
    public void A34_UiThemePurple_LoadsAsSystem()
    {
        File.WriteAllText(SettingsFile, "{ \"schemaVersion\": 1, \"ui\": { \"theme\": \"purple\" } }");

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.Equal("\"system\"", store.Model.Get("ui.theme")?.ToJsonString());
    }

    // T950 - ui.animations: default off, only JSON true/false accepted.
    [Fact]
    public void UiAnimations_Default_IsFalse_AlsoWhenFileHasOnlyTheme()
    {
        File.WriteAllText(SettingsFile, "{ \"schemaVersion\": 2, \"ui\": { \"theme\": \"dark\" } }");

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.Equal("false", store.Model.Get("ui.animations")?.ToJsonString());
        Assert.Equal("\"dark\"", store.Model.Get("ui.theme")?.ToJsonString());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("\"on\"")]
    [InlineData("{}")]
    public void UiAnimations_InvalidValue_LoadsAsFalse(string value)
    {
        File.WriteAllText(SettingsFile, "{ \"schemaVersion\": 2, \"ui\": { \"animations\": " + value + " } }");

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.Equal("false", store.Model.Get("ui.animations")?.ToJsonString());
    }

    [Fact]
    public void UiAnimations_SetTrue_SurvivesSaveAndReload()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        store.Model.Set("ui.animations", JsonValue.Create(true));
        store.Save();

        Assert.True(JsonNode.Parse(File.ReadAllText(SettingsFile))!["ui"]!["animations"]!.GetValue<bool>());
        var reloaded = new SettingsStore(_dir);
        reloaded.Load();
        Assert.Equal("true", reloaded.Model.Get("ui.animations")?.ToJsonString());
    }

    // A35 - geometry clamp against a fake monitor list (S08 sec 4.2.1).
    private static readonly IReadOnlyList<MonitorInfo> PrimaryOnly = new[]
    {
        new MonitorInfo(new WindowRect(0, 0, 1920, 1040), IsPrimary: true)
    };

    [Fact]
    public void A35_GeometryOnAbsentMonitor_CentredOnPrimary_WithinWorkArea()
    {
        var saved = new WindowRect(5000, 100, 1100, 700); // monitor no longer present

        WindowRect r = WindowGeometry.Clamp(saved, PrimaryOnly);

        Assert.True(r.Width >= 960 && r.Height >= 600, $"size below 960x600: {r}");
        Assert.True(r.Width <= 1920 && r.Height <= 1040, $"size exceeds work area: {r}");
        Assert.True(r.X >= 0 && r.X + r.Width <= 1920, $"x outside work area: {r}");
        Assert.True(r.Y >= 0 && r.Y + r.Height <= 1040, $"y outside work area: {r}");
        Assert.Equal((1920 - r.Width) / 2, r.X);
        Assert.Equal((1040 - r.Height) / 2, r.Y);
    }

    [Fact]
    public void A35_PartlyOffScreen_TitleBarStillVisible_IsKept()
    {
        var saved = new WindowRect(1500, 100, 1100, 700); // 420x80+ of title bar still on primary

        WindowRect r = WindowGeometry.Clamp(saved, PrimaryOnly);

        Assert.Equal(saved, r);
    }

    // A36 - pseudo-locale is accepted only with --pseudo.
    [Fact]
    public void A36_PseudoLanguage_WithoutFlag_CoercedToAuto_NotListed()
    {
        File.WriteAllText(SettingsFile, "{ \"schemaVersion\": 1, \"language\": \"x-pseudo\" }");

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.Equal("\"auto\"", store.Model.Get("language")?.ToJsonString());
        Assert.Contains("en", store.AvailableLanguages);
        Assert.DoesNotContain("x-pseudo", store.AvailableLanguages);
    }

    [Fact]
    public void A36_PseudoLanguage_WithPseudoFlag_IsHonoured()
    {
        File.WriteAllText(SettingsFile, "{ \"schemaVersion\": 1, \"language\": \"x-pseudo\" }");

        var store = new SettingsStore(_dir, new SettingsStoreOptions { Pseudo = true });
        store.Load();

        Assert.Equal("\"x-pseudo\"", store.Model.Get("language")?.ToJsonString());
        Assert.Contains("en", store.AvailableLanguages);
        Assert.DoesNotContain("x-pseudo", store.AvailableLanguages);
    }

    // ---- T020a: SettingsStore.MigrateDeviceId (legacy devices.json key -> new key, lossless) ----

    private const string Legacy = "Serial:COM3";
    private const string NewId = "Serial:1A86:5722@COM3";
    private string BakFile => DevicesFile + ".bak";

    private void WriteDevices(string json) => File.WriteAllText(DevicesFile, json);

    private SettingsStore Reload()
    {
        var s = new SettingsStore(_dir);
        s.Load();
        return s;
    }

    private const string TwoRows = """
        { "schemaVersion": 2, "devices": {
          "Serial:COM3": { "id": "Serial:COM3", "brightness": 55, "rotation": 90, "activeThemeId": "theme-a", "futureField": { "keep": 1 } },
          "Wch:OTHER":   { "id": "Wch:OTHER",   "brightness": 20, "rotation": 180, "activeThemeId": "theme-b" } } }
        """;

    [Fact]
    public void MigrateDeviceId_MovesLegacyRow_ToNewKey_AndWritesBak()
    {
        WriteDevices(TwoRows);
        byte[] before = File.ReadAllBytes(DevicesFile);

        bool moved = SettingsStore.MigrateDeviceId(_dir, Legacy, NewId);

        Assert.True(moved);
        SettingsStore s = Reload();
        Assert.Equal("55", s.GetDeviceField(NewId, "brightness")?.ToJsonString());
        Assert.Equal("90", s.GetDeviceField(NewId, "rotation")?.ToJsonString());
        Assert.Equal("\"theme-a\"", s.GetDeviceField(NewId, "activeThemeId")?.ToJsonString());
        Assert.Equal("{\"keep\":1}", s.GetDeviceField(NewId, "futureField")?.ToJsonString());
        Assert.Equal("\"" + NewId + "\"", s.GetDeviceField(NewId, "id")?.ToJsonString());
        Assert.Null(s.GetDeviceField(Legacy, "brightness"));
        Assert.True(File.Exists(BakFile), "devices.json.bak must be created");
        Assert.Equal(before, File.ReadAllBytes(BakFile));
        Assert.Equal("2", Parse(File.ReadAllText(DevicesFile))!["schemaVersion"]?.ToJsonString());
    }

    [Fact]
    public void MigrateDeviceId_IsIdempotent_SecondCallFalse()
    {
        WriteDevices(TwoRows);

        Assert.True(SettingsStore.MigrateDeviceId(_dir, Legacy, NewId));
        byte[] afterFirst = File.ReadAllBytes(DevicesFile);
        bool second = SettingsStore.MigrateDeviceId(_dir, Legacy, NewId);

        Assert.False(second);
        Assert.Equal(afterFirst, File.ReadAllBytes(DevicesFile));
        Assert.Equal("55", Reload().GetDeviceField(NewId, "brightness")?.ToJsonString());
    }

    [Fact]
    public void MigrateDeviceId_KeepsUnmatchedRows()
    {
        WriteDevices(TwoRows);

        Assert.True(SettingsStore.MigrateDeviceId(_dir, Legacy, NewId));

        SettingsStore s = Reload();
        Assert.Equal("20", s.GetDeviceField("Wch:OTHER", "brightness")?.ToJsonString());
        Assert.Equal("180", s.GetDeviceField("Wch:OTHER", "rotation")?.ToJsonString());
        Assert.Equal("\"theme-b\"", s.GetDeviceField("Wch:OTHER", "activeThemeId")?.ToJsonString());
        Assert.Equal("\"Wch:OTHER\"", s.GetDeviceField("Wch:OTHER", "id")?.ToJsonString());
    }

    [Fact]
    public void MigrateDeviceId_NewKeyExists_KeepsBothRows_ReturnsFalse()
    {
        WriteDevices("""
        { "schemaVersion": 2, "devices": {
          "Serial:COM3":            { "id": "Serial:COM3",            "brightness": 55 },
          "Serial:1A86:5722@COM3":  { "id": "Serial:1A86:5722@COM3",  "brightness": 11 } } }
        """);
        byte[] before = File.ReadAllBytes(DevicesFile);

        bool moved = SettingsStore.MigrateDeviceId(_dir, Legacy, NewId);

        Assert.False(moved);
        SettingsStore s = Reload();
        Assert.Equal("55", s.GetDeviceField(Legacy, "brightness")?.ToJsonString());
        Assert.Equal("11", s.GetDeviceField(NewId, "brightness")?.ToJsonString());
        Assert.Equal(before, File.ReadAllBytes(DevicesFile));
        Assert.False(File.Exists(BakFile), "no rewrite, so no .bak");
    }

    // T052 wiring order: a live store that already Load()ed (normalization marked the legacy row dirty) must not
    // re-create the legacy row on its next Save() after the static migration moved the row to the new key.
    [Fact]
    public void LiveStore_LoadThenMigrateThenSave_LeavesExactlyOneRow_NewKeyOnly()
    {
        WriteDevices("""
        { "schemaVersion": 2, "devices": {
          "Serial:COM3": { "id": "Serial:COM3", "brightness": 150, "fahrenheit": true, "rotation": 90 } } }
        """);
        var live = new SettingsStore(_dir);
        live.Load();

        bool moved = SettingsStore.MigrateDeviceId(_dir, Legacy, NewId);
        live.Save();

        Assert.True(moved);
        JsonNode? root = Parse(File.ReadAllText(DevicesFile));
        JsonObject devices = Assert.IsType<JsonObject>(root!["devices"]);
        Assert.Equal(new[] { NewId }, devices.Select(kv => kv.Key).ToArray());
        Assert.False(devices.ContainsKey(Legacy), "legacy row must not be re-created by the live store Save()");
        Assert.Equal("90", devices[NewId]!["rotation"]?.ToJsonString());
    }

    [Fact]
    public void MigrateDeviceId_BakExists_NotOverwritten()
    {
        WriteDevices(TwoRows);
        File.WriteAllText(BakFile, "OLDEST-PRE-MIGRATION-COPY");

        bool moved = SettingsStore.MigrateDeviceId(_dir, Legacy, NewId);

        Assert.True(moved);
        Assert.Equal("OLDEST-PRE-MIGRATION-COPY", File.ReadAllText(BakFile));
        Assert.Equal("55", Reload().GetDeviceField(NewId, "brightness")?.ToJsonString());
    }

    [Fact]
    public void MigrateDeviceId_CorruptDevicesJson_NoWrite_NoBak()
    {
        WriteDevices("{ \"devices\": { \"Serial:COM3\": { broken");
        byte[] before = File.ReadAllBytes(DevicesFile);

        bool moved = SettingsStore.MigrateDeviceId(_dir, Legacy, NewId);

        Assert.False(moved);
        Assert.Equal(before, File.ReadAllBytes(DevicesFile));
        Assert.False(File.Exists(BakFile), "corrupt file must not be backed up or rewritten");
    }

    [Fact]
    public void MigrateDeviceId_MissingDevicesJson_ReturnsFalse()
    {
        bool moved = SettingsStore.MigrateDeviceId(_dir, Legacy, NewId);

        Assert.False(moved);
        Assert.False(File.Exists(DevicesFile));
        Assert.False(File.Exists(BakFile));
    }

    [Theory]
    [InlineData("Serial:COM3", "Serial:COM3")]
    [InlineData("", "Serial:1A86:5722@COM3")]
    [InlineData("Serial:COM3", "")]
    [InlineData("", "")]
    public void MigrateDeviceId_EqualOrEmptyIds_ReturnsFalse(string legacy, string newId)
    {
        WriteDevices(TwoRows);
        byte[] before = File.ReadAllBytes(DevicesFile);

        bool moved = SettingsStore.MigrateDeviceId(_dir, legacy, newId);

        Assert.False(moved);
        Assert.Equal(before, File.ReadAllBytes(DevicesFile));
        Assert.False(File.Exists(BakFile));
    }

    [Fact]
    public void MigrateDeviceId_ArrayFormat_Migrates()
    {
        WriteDevices("""
        [ { "id": "Serial:COM3", "brightness": 55 }, { "id": "Wch:OTHER", "brightness": 20 } ]
        """);

        bool moved = SettingsStore.MigrateDeviceId(_dir, Legacy, NewId);

        Assert.True(moved);
        SettingsStore s = Reload();
        Assert.Equal("55", s.GetDeviceField(NewId, "brightness")?.ToJsonString());
        Assert.Null(s.GetDeviceField(Legacy, "brightness"));
        Assert.Equal("20", s.GetDeviceField("Wch:OTHER", "brightness")?.ToJsonString());
        Assert.True(File.Exists(BakFile));
    }
}
