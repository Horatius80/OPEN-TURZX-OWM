// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

// S08 sec 4.5 SCOPE1-10, acceptance tests A40, A41, A42. Headless: temp dir only, no UI, no input.
public sealed class SettingsScopeTests : IDisposable
{
    private const string V1Settings = """
    {
      "schemaVersion": 1,
      "language": "en",
      "display": { "fahrenheit": true, "hideData": true, "offlineClock": false, "burnPrevent": false, "customColors": [] },
      "themes": { "loop": true, "random": true, "cycleSeconds": 30, "likes": [], "libraryDir": "lib-x" },
      "unknownTop": { "keep": "me" }
    }
    """;

    private const string V1Devices = """
    {
      "devices": {
        "dev-a": { "id": "dev-a", "brightness": 50, "activeThemeId": "t1", "futureField": 7 },
        "dev-b": { "id": "dev-b", "brightness": 80, "themeOrder": ["t1", "t2"] }
      }
    }
    """;

    private readonly string _dir;

    public SettingsScopeTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-settings-scope-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string SettingsFile => Path.Combine(_dir, "settings.json");

    private string DevicesFile => Path.Combine(_dir, "devices.json");

    private void WriteV1Fixture()
    {
        File.WriteAllText(SettingsFile, V1Settings);
        File.WriteAllText(DevicesFile, V1Devices);
    }

    private static JsonObject ReadObj(string path) => (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;

    private static int SchemaOf(string path)
        => ReadObj(path)["schemaVersion"] is JsonValue v && v.TryGetValue(out int sv) ? sv : 1;

    private static JsonNode Need(JsonNode? n)
    {
        Assert.NotNull(n);
        return n!;
    }

    private static JsonObject Device(string devicesPath, string id)
        => (JsonObject)Need(ReadObj(devicesPath)["devices"]?[id]);

    private static bool HasPath(JsonObject root, string dotted)
    {
        JsonNode? cur = root;
        foreach (string part in dotted.Split('.'))
        {
            if (cur is not JsonObject o) return false;
            if (!o.TryGetPropertyValue(part, out JsonNode? next)) return false;
            cur = next;
        }
        return true;
    }

    // Final state required by SCOPE6 / A40, checked on disk and in both files.
    private void AssertMigratedFinal()
    {
        JsonObject s = ReadObj(SettingsFile);
        Assert.Equal(2, SchemaOf(SettingsFile));
        Assert.Equal(2, SchemaOf(DevicesFile));
        Assert.Equal("imperial", Need(s["display"]!["units"]).GetValue<string>());
        Assert.False(HasPath(s, "display.fahrenheit"), "SCOPE6.2: display.fahrenheit deleted after migration");
        foreach (string removed in new[] { "display.hideData", "display.offlineClock", "display.burnPrevent", "themes.loop", "themes.random", "themes.cycleSeconds" })
        {
            Assert.False(HasPath(s, removed), removed);
        }
        foreach (string id in new[] { "dev-a", "dev-b" })
        {
            JsonObject d = Device(DevicesFile, id);
            Assert.True(Need(d["hideData"]).GetValue<bool>(), id);
            Assert.False(Need(d["offlineClock"]).GetValue<bool>(), id);
            Assert.False(Need(d["burnPrevent"]).GetValue<bool>(), id);
            Assert.False(d.ContainsKey("themeOrder"), id);
        }
    }

    // ---------- SCOPE11 units: migration (SCOPE6.2), first-run region default, invalid values (RED) ----------

    [Fact]
    public void SCOPE11_Migration_WeatherUnitsImperial_WithFahrenheitFalse_BecomesDisplayUnitsImperial()
    {
        File.WriteAllText(SettingsFile, """{"schemaVersion":1,"display":{"fahrenheit":false,"hideData":false,"offlineClock":true,"burnPrevent":true}}""");
        File.WriteAllText(Path.Combine(_dir, "weather-settings.json"), """{"units":"imperial"}""");
        var store = new SettingsStore(_dir, new SettingsStoreOptions { RegionCode = () => "CZ" });
        store.Load();

        JsonObject s = ReadObj(SettingsFile);
        Assert.Equal(2, SchemaOf(SettingsFile));
        Assert.Equal("imperial", Need(s["display"]!["units"]).GetValue<string>());
        Assert.False(HasPath(s, "display.fahrenheit"));
    }

    [Theory]
    [InlineData("US", "imperial")]
    [InlineData("CZ", "metric")]
    public void SCOPE11_Migration_NeitherUnitKeyPresent_UsesRegionDefault(string region, string expected)
    {
        File.WriteAllText(SettingsFile, """{"schemaVersion":1,"display":{"hideData":true,"offlineClock":false,"burnPrevent":false}}""");
        var store = new SettingsStore(_dir, new SettingsStoreOptions { RegionCode = () => region });
        store.Load();

        JsonObject s = ReadObj(SettingsFile);
        Assert.Equal(expected, Need(s["display"]!["units"]).GetValue<string>());
        Assert.False(HasPath(s, "display.fahrenheit"));
    }

    [Theory]
    [InlineData("US", "imperial")]
    [InlineData("LR", "imperial")]
    [InlineData("CZ", "metric")]
    [InlineData("DE", "metric")]
    [InlineData(null, "metric")]
    public void SCOPE11_FirstRun_DisplayUnits_FromInjectedRegionSeam(string? region, string expected)
    {
        var store = new SettingsStore(_dir, new SettingsStoreOptions { RegionCode = () => region });
        store.Load();

        Assert.Equal(expected, Need(store.Model.Get("display.units")).GetValue<string>());
    }

    [Fact]
    public void SCOPE11_ValidDisplayUnitsImperial_ReadsAsImperial()
    {
        Assert.Equal("imperial", SettingsScope.ReadUnits(JsonValue.Create("imperial")));
    }

    [Theory]
    [InlineData("kelvin")]
    [InlineData("")]
    [InlineData("fahrenheit")]
    public void SCOPE11_InvalidDisplayUnits_ReadsAsMetric(string raw)
    {
        Assert.Equal("metric", SettingsScope.ReadUnits(JsonValue.Create(raw)));
    }

    [Fact]
    public void SCOPE11_NonStringDisplayUnits_ReadsAsMetric()
    {
        Assert.Equal("metric", SettingsScope.ReadUnits(JsonValue.Create(5)));
    }

    // ---------- A42: schema, device record defaults, resolver, scope table ----------

    [Fact]
    public void A42_FreshDefaults_SchemaVersionIs2()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.Equal(2, Need(store.Model.Get("schemaVersion")).GetValue<int>());
    }

    [Fact]
    public void A42_FreshDefaults_OmitSixRemovedGlobalKeys()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.Null(store.Model.Get("display.fahrenheit"));
        Assert.Null(store.Model.Get("display.hideData"));
        Assert.Null(store.Model.Get("display.offlineClock"));
        Assert.Null(store.Model.Get("display.burnPrevent"));
        Assert.Null(store.Model.Get("themes.loop"));
        Assert.Null(store.Model.Get("themes.random"));
        Assert.Null(store.Model.Get("themes.cycleSeconds"));
    }

    // SCOPE11: a record `fahrenheit` field (written by older builds) is dropped on the next save; other fields survive.
    [Fact]
    public void A42_RecordFahrenheit_IsDroppedOnSave_OtherFieldsKept()
    {
        File.WriteAllText(SettingsFile, """{"schemaVersion":2,"display":{"units":"imperial"}}""");
        File.WriteAllText(DevicesFile, """{"schemaVersion":2,"devices":{"dev-a":{"id":"dev-a","brightness":50,"fahrenheit":false}}}""");
        var store = new SettingsStore(_dir);
        store.Load();
        store.Save();

        JsonObject d = Device(DevicesFile, "dev-a");
        Assert.False(d.ContainsKey("fahrenheit"), "record fahrenheit must be removed on save (SCOPE11)");
        Assert.Equal(50, Need(d["brightness"]).GetValue<int>());
        Assert.Equal("imperial", Need(ReadObj(SettingsFile)["display"]!["units"]).GetValue<string>());
    }

    // ---------- A40: migration content and first-seen device ----------

    [Fact]
    public void A40_Migration_CopiesGlobalsIntoDevicesDropsOldKeysSetsSchema2()
    {
        WriteV1Fixture();
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.Equal(2, Need(store.Model.Get("schemaVersion")).GetValue<int>());
        AssertMigratedFinal();
    }

    // ---------- A41: once, ordering, crash safety, unknown keys, newer schema ----------

    [Fact]
    public void A41_Migration_SecondLoadChangesNothing()
    {
        WriteV1Fixture();
        new SettingsStore(_dir).Load();
        Assert.Equal(2, SchemaOf(SettingsFile));
        string settingsAfterFirst = File.ReadAllText(SettingsFile);
        string devicesAfterFirst = File.ReadAllText(DevicesFile);

        var second = new SettingsStore(_dir);
        second.Load();
        Assert.Equal(settingsAfterFirst, File.ReadAllText(SettingsFile));
        Assert.Equal(devicesAfterFirst, File.ReadAllText(DevicesFile));
        Assert.Equal(2, Need(second.Model.Get("schemaVersion")).GetValue<int>());
    }

    [Fact]
    public void A41_Migration_WritesDevicesJsonBeforeSettingsJson()
    {
        WriteV1Fixture();
        var seen = new List<(int Devices, int Settings)>();
        var opts = new SettingsStoreOptions
        {
            BeforeReplaceHook = () => seen.Add((SchemaOf(DevicesFile), SchemaOf(SettingsFile))),
        };
        new SettingsStore(_dir, opts).Load();
        Assert.True(seen.Count >= 2, $"expected two atomic replaces, saw {seen.Count}");
        Assert.Equal((1, 1), seen[0]); // devices.json replace first: nothing migrated on disk yet
        Assert.Equal((2, 1), seen[1]); // settings.json replace second: devices.json already schemaVersion 2
    }

    [Fact]
    public void A41_Migration_CrashAfterDevicesWrite_RerunReachesSameFinalState()
    {
        WriteV1Fixture();
        int replaces = 0;
        var opts = new SettingsStoreOptions
        {
            BeforeReplaceHook = () =>
            {
                if (++replaces == 2) throw new IOException("simulated crash after devices.json write");
            },
        };
        Assert.Throws<IOException>(() => new SettingsStore(_dir, opts).Load());
        Assert.Equal(2, SchemaOf(DevicesFile)); // intermediate: devices.json migrated
        Assert.Equal(1, SchemaOf(SettingsFile)); // intermediate: settings.json still old

        var rerun = new SettingsStore(_dir);
        rerun.Load();
        AssertMigratedFinal();
    }

    [Fact]
    public void A41_Migration_KeepsUnknownKeys()
    {
        WriteV1Fixture();
        new SettingsStore(_dir).Load();
        JsonObject s = ReadObj(SettingsFile);
        Assert.Equal("en", Need(s["language"]).GetValue<string>());
        Assert.Equal("me", Need(s["unknownTop"]!["keep"]).GetValue<string>());
        Assert.Equal(7, Need(Device(DevicesFile, "dev-a")["futureField"]).GetValue<int>());
    }

    [Fact]
    public void A41_NewerSchema_SkipsMigrationAndLeavesFilesUntouched()
    {
        const string v3 = """
        { "schemaVersion": 3, "display": { "hideData": true, "fahrenheit": true }, "themes": { "loop": true } }
        """;
        File.WriteAllText(SettingsFile, v3);
        string before = File.ReadAllText(SettingsFile);
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.Equal(before, File.ReadAllText(SettingsFile));
        Assert.True(HasPath(ReadObj(SettingsFile), "display.hideData"));
        Assert.False(File.Exists(DevicesFile));
    }
}
