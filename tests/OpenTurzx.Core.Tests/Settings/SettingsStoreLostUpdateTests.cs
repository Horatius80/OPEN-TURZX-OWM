// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

// S08 sec 4.1 atomic save + SCOPE3 (one change never touches other records/fields). Headless: temp dir only.
// RED: two SettingsStore instances on one folder must not revert each other's writes (lost updates).
public sealed class SettingsStoreLostUpdateTests : IDisposable
{
    private const string DeviceId = "dev-x";

    private readonly string _dir;

    public SettingsStoreLostUpdateTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-settings-lostupdate-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string SettingsFile => Path.Combine(_dir, "settings.json");

    private string DevicesFile => Path.Combine(_dir, "devices.json");

    private static JsonNode? ParseFile(string path) => JsonNode.Parse(File.ReadAllText(path));

    private static JsonNode? DeviceRecord(JsonNode? devicesRoot, string id)
        => devicesRoot is JsonObject root && root["devices"] is JsonObject devs ? devs[id] : null;

    // Seeds devices.json with one device record (active theme t1) and settings.json with language en.
    private void Seed()
    {
        var seed = new SettingsStore(_dir);
        seed.Load();
        seed.Model.Set("language", JsonValue.Create("en"));
        seed.SetDeviceField(DeviceId, "activeThemeId", JsonValue.Create("t1"));
        seed.Save();
    }

    // Lost update 1 (S08 sec 4.1): a device change saved by store B must survive a later app-key save by store A.
    [Fact]
    public void LostUpdate_StaleStoreAppSave_DoesNotRevertDeviceChangeFromOtherStore()
    {
        Seed();
        var storeA = new SettingsStore(_dir); // long-lived app store, loaded at startup
        storeA.Load();
        var storeB = new SettingsStore(_dir); // Device page store
        storeB.Load();

        storeB.SetDeviceField(DeviceId, "activeThemeId", JsonValue.Create("t2"));
        storeB.Save();

        storeA.Model.Set("language", JsonValue.Create("cs"));
        storeA.Save();

        JsonNode? devices = ParseFile(DevicesFile);
        Assert.NotNull(devices);
        JsonNode? rec = DeviceRecord(devices, DeviceId);
        Assert.NotNull(rec);
        Assert.Equal("\"t2\"", rec!["activeThemeId"]?.ToJsonString());
    }

    // Lost update 2 (SCOPE3): a device-only save must not rewrite settings.json.
    [Fact]
    public void LostUpdate_DeviceOnlySave_LeavesSettingsJsonByteIdentical()
    {
        Seed();
        var storeA = new SettingsStore(_dir);
        storeA.Load();
        var storeB = new SettingsStore(_dir);
        storeB.Load();

        storeA.Model.Set("language", JsonValue.Create("cs"));
        storeA.Save();
        byte[] before = File.ReadAllBytes(SettingsFile);

        storeB.SetDeviceField(DeviceId, "activeThemeId", JsonValue.Create("t3"));
        storeB.Save();
        byte[] after = File.ReadAllBytes(SettingsFile);

        Assert.NotEmpty(before);
        Assert.Equal(before, after);
        Assert.Equal("\"cs\"", ParseFile(SettingsFile)?["language"]?.ToJsonString());
    }

    // Lost update 3 (S08 sec 4.1): two store instances saving concurrently must not throw, corrupt JSON or drop the last writer's values.
    [Fact]
    public async Task LostUpdate_ParallelSavesFromTwoStores_NoExceptionValidJsonLastWriterWins()
    {
        Seed();
        var storeA = new SettingsStore(_dir);
        storeA.Load();
        var storeB = new SettingsStore(_dir);
        storeB.Load();

        const int iterations = 100;
        var errors = new ConcurrentBag<Exception>();
        using var start = new ManualResetEventSlim(false);

        Task ta = Task.Run(() =>
        {
            start.Wait();
            for (int i = 0; i < iterations; i++)
            {
                try
                {
                    storeA.Model.Set("language", JsonValue.Create(i % 2 == 0 ? "cs" : "sk"));
                    storeA.Save();
                }
                catch (Exception e) { errors.Add(e); }
            }
        });
        Task tb = Task.Run(() =>
        {
            start.Wait();
            for (int i = 0; i < iterations; i++)
            {
                try
                {
                    storeB.SetDeviceField(DeviceId, "activeThemeId", JsonValue.Create("t-" + i));
                    storeB.Save();
                }
                catch (Exception e) { errors.Add(e); }
            }
        });
        start.Set();
        await Task.WhenAll(ta, tb);

        Assert.Empty(errors);

        JsonNode? settings = ParseFile(SettingsFile);
        JsonNode? devices = ParseFile(DevicesFile);
        Assert.NotNull(settings);
        Assert.NotNull(devices);
        // Last writer values: language from A's final iteration (99 -> "sk"), device theme from B's final iteration (99 -> "t-99").
        Assert.Equal("\"sk\"", settings!["language"]?.ToJsonString());
        Assert.Equal("\"t-99\"", DeviceRecord(devices, DeviceId)?["activeThemeId"]?.ToJsonString());
    }

    // Lost update 4 (S08 sec 4.1, app-key merge): an fps.* save by store F (FpsSettingsAdapter's long-lived store) must survive a later language save by store A.
    [Fact]
    public void LostUpdate_AppKeySaveFromStoreA_DoesNotRevertFpsKeyFromOtherStore()
    {
        Seed();
        var storeA = new SettingsStore(_dir); // long-lived app store, loaded at startup
        storeA.Load();
        var storeF = new SettingsStore(_dir); // FpsSettingsAdapter store
        storeF.Load();

        storeF.Model.Set("fps.mode", JsonValue.Create("pinned"));
        storeF.Save();

        storeA.Model.Set("language", JsonValue.Create("cs"));
        storeA.Save();

        JsonNode? settings = ParseFile(SettingsFile);
        Assert.NotNull(settings);
        Assert.Equal("\"cs\"", settings!["language"]?.ToJsonString());
        Assert.Equal("\"pinned\"", settings["fps"]?["mode"]?.ToJsonString());
    }

    // Guard (A40/A41 existing behaviour): v1 -> v2 migration still writes both devices.json and settings.json on load.
    [Fact]
    public void Migration_V1Load_StillWritesBothDevicesJsonAndSettingsJson()
    {
        const string v1Settings = """
        {
          "schemaVersion": 1,
          "language": "en",
          "display": { "fahrenheit": true, "hideData": true, "offlineClock": false, "burnPrevent": false, "customColors": [] },
          "themes": { "loop": true, "random": true, "cycleSeconds": 30, "likes": [], "libraryDir": "lib-x" }
        }
        """;
        File.WriteAllText(SettingsFile, v1Settings, new UTF8Encoding(false));
        Assert.False(File.Exists(DevicesFile));

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.True(File.Exists(DevicesFile), "migration must write devices.json");
        Assert.Equal("2", ParseFile(SettingsFile)?["schemaVersion"]?.ToJsonString());
        Assert.Equal("2", store.Model.Get("schemaVersion")?.ToJsonString());
        Assert.NotNull(ParseFile(DevicesFile)?["devices"]);
    }
}
