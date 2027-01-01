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

// S08 sec 4.1 store robustness + SCOPE3 per-leaf normalize. Headless: temp dir only, no sleeps.
// RED: corrupt files must be preserved as *.bad before overwrite, locked devices.json must not throw,
// per-leaf normalize must not rewrite whole sections, orphan *.tmp files older than 1 minute must be removed on Load.
public sealed class SettingsStoreRobustnessTests : IDisposable
{
    private const string DeviceId = "dev-x";
    private const string OtherDeviceId = "dev-y";

    private readonly string _dir;

    public SettingsStoreRobustnessTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-settings-robustness-tests", Guid.NewGuid().ToString("N"));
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

    // Seeds devices.json with two device records (dev-x t1, dev-y "other") and settings.json with language en.
    private void Seed()
    {
        var seed = new SettingsStore(_dir);
        seed.Load();
        seed.Model.Set("language", JsonValue.Create("en"));
        seed.SetDeviceField(DeviceId, "activeThemeId", JsonValue.Create("t1"));
        seed.SetDeviceField(OtherDeviceId, "activeThemeId", JsonValue.Create("other"));
        seed.Save();
    }

    // Case 1a (S08 sec 4.1): corrupt devices.json is preserved as devices.json.bad BEFORE the new file is written; Save does not throw.
    [Fact]
    public void Corrupt_DevicesJson_IsPreservedAsBadBeforeReplace_AndSaveDoesNotThrow()
    {
        Seed();
        var badExistedAtReplace = new List<bool>();
        var store = new SettingsStore(_dir, new SettingsStoreOptions
        {
            BeforeReplaceHook = () => badExistedAtReplace.Add(File.Exists(DevicesFile + ".bad")),
        });
        store.Load();

        const string corrupt = "{ \"schemaVersion\": 2, \"devices\": { broken";
        File.WriteAllText(DevicesFile, corrupt, new UTF8Encoding(false));

        store.SetDeviceField(DeviceId, "activeThemeId", JsonValue.Create("t7"));
        var ex = Record.Exception(() => store.Save());

        Assert.Null(ex);
        Assert.NotEmpty(badExistedAtReplace);
        Assert.True(badExistedAtReplace[0], "devices.json.bad must exist before devices.json is replaced");
        Assert.True(File.Exists(DevicesFile + ".bad"));
        Assert.Equal(corrupt, File.ReadAllText(DevicesFile + ".bad"));
        Assert.Equal("\"t7\"", DeviceRecord(ParseFile(DevicesFile), DeviceId)?["activeThemeId"]?.ToJsonString());
    }

    // Case 1b (S08 sec 4.1): corrupt settings.json (after Load) is preserved as settings.json.bad holding the corrupt bytes.
    [Fact]
    public void Corrupt_SettingsJson_AfterLoad_IsPreservedAsBad_AndSaveDoesNotThrow()
    {
        Seed();
        var store = new SettingsStore(_dir);
        store.Load();

        const string corrupt = "{ \"language\": \"cs\", broken";
        File.WriteAllText(SettingsFile, corrupt, new UTF8Encoding(false));

        store.Model.Set("language", JsonValue.Create("sk"));
        var ex = Record.Exception(() => store.Save());

        Assert.Null(ex);
        Assert.True(File.Exists(SettingsFile + ".bad"));
        Assert.Equal(corrupt, File.ReadAllText(SettingsFile + ".bad"));
        Assert.Equal("\"sk\"", ParseFile(SettingsFile)?["language"]?.ToJsonString());
    }

    // Case 1c (S08 sec 4.1): devices.json locked by another handle during Save: no throw, no partial/stale write;
    // after release the next Save writes the pending change and keeps the other record.
    [Fact]
    public void Locked_DevicesJson_DuringSave_DoesNotThrow_NoStaleWrite_NextSaveWritesPendingChange()
    {
        Seed();
        var store = new SettingsStore(_dir);
        store.Load();
        byte[] before = File.ReadAllBytes(DevicesFile);

        store.SetDeviceField(DeviceId, "activeThemeId", JsonValue.Create("t9"));
        Exception? firstEx;
        using (var locker = new FileStream(DevicesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            firstEx = Record.Exception(() => store.Save());
        }

        Assert.Null(firstEx);
        Assert.Equal(before, File.ReadAllBytes(DevicesFile));

        store.Save();

        JsonNode? devices = ParseFile(DevicesFile);
        Assert.Equal("\"t9\"", DeviceRecord(devices, DeviceId)?["activeThemeId"]?.ToJsonString());
        Assert.Equal("\"other\"", DeviceRecord(devices, OtherDeviceId)?["activeThemeId"]?.ToJsonString());
    }

    // T507 / VND4 row 31: a locked or unreadable settings.json must fall back to defaults with a warning;
    // only corrupt JSON is quarantined, so the file must NOT be renamed to .bad and must be readable again after unlock.
    [Fact]
    public void Locked_SettingsJson_DuringLoad_ReturnsDefaultsWithWarning_NoBadRename_ValuesBackAfterUnlock()
    {
        Seed();
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.Equal("\"en\"", store.Model.Get("language")?.ToJsonString());
        store.Model.Set("language", JsonValue.Create("cs"));
        store.Save();

        var lockedStore = new SettingsStore(_dir);
        Exception? loadEx;
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            loadEx = Record.Exception(() => lockedStore.Load());
        }

        Assert.Null(loadEx);
        Assert.Equal("\"auto\"", lockedStore.Model.Get("language")?.ToJsonString());
        Assert.NotEmpty(lockedStore.Warnings);
        Assert.False(File.Exists(SettingsFile + ".bad"), "locked settings.json must not be quarantined as .bad");
        Assert.True(File.Exists(SettingsFile));

        var afterUnlock = new SettingsStore(_dir);
        afterUnlock.Load();
        Assert.Equal("\"cs\"", afterUnlock.Model.Get("language")?.ToJsonString());
    }

    // T507 / VND4 row 31: same for devices.json: locked file -> no throw, no devices, warning, no .bad rename;
    // after unlock the next Load returns the real stored device values.
    [Fact]
    public void Locked_DevicesJson_DuringLoad_ReturnsNoDevicesWithWarning_NoBadRename_ValuesBackAfterUnlock()
    {
        Seed();
        var store = new SettingsStore(_dir);
        store.Load();
        Assert.Equal("\"t1\"", DeviceRecord(ParseFile(DevicesFile), DeviceId)?["activeThemeId"]?.ToJsonString());

        var lockedStore = new SettingsStore(_dir);
        Exception? loadEx;
        using (new FileStream(DevicesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            loadEx = Record.Exception(() => lockedStore.Load());
        }

        Assert.Null(loadEx);
        Assert.Null(lockedStore.GetDeviceField(DeviceId, "activeThemeId"));
        Assert.NotEmpty(lockedStore.Warnings);
        Assert.False(File.Exists(DevicesFile + ".bad"), "locked devices.json must not be quarantined as .bad");
        Assert.True(File.Exists(DevicesFile));

        var afterUnlock = new SettingsStore(_dir);
        afterUnlock.Load();
        Assert.Equal("\"t1\"", afterUnlock.GetDeviceField(DeviceId, "activeThemeId")?.ToJsonString());
        Assert.Equal("\"other\"", afterUnlock.GetDeviceField(OtherDeviceId, "activeThemeId")?.ToJsonString());
    }

    // Case 3 (SCOPE3, per-leaf normalize): Load normalizes display.units only; it must not make the whole display
    // section dirty, so a stale store saving an unrelated key keeps the other store's display.futureKey.
    [Fact]
    public void PerLeafNormalize_StaleStoreSave_DoesNotRewriteDisplayFutureKey()
    {
        File.WriteAllText(SettingsFile,
            "{ \"schemaVersion\": 2, \"display\": { \"units\": \"bogus\", \"futureKey\": [4278190080] } }",
            new UTF8Encoding(false));

        var storeA = new SettingsStore(_dir);
        storeA.Load();
        Assert.Equal("\"metric\"", storeA.Model.Get("display.units")?.ToJsonString());

        var storeB = new SettingsStore(_dir);
        storeB.Load();
        storeB.Model.Set("display.futureKey", JsonNode.Parse("[4294901760]"));
        storeB.Save();

        storeA.Model.Set("language", JsonValue.Create("cs"));
        storeA.Save();

        JsonNode? disk = ParseFile(SettingsFile);
        Assert.Equal("[4294901760]", disk?["display"]?["futureKey"]?.ToJsonString());
        Assert.Equal("\"cs\"", disk?["language"]?.ToJsonString());
    }

    // T025: dead global keys (logging.level, telemetry.safeMode, display.customColors) are stripped on Load and gone from disk after Save.
    private JsonNode? LoadSaveRead()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        store.Save();
        return ParseFile(SettingsFile);
    }

    private void WriteSettings(string json) => File.WriteAllText(SettingsFile, json, new UTF8Encoding(false));

    [Fact]
    public void T025_V2File_DeadKeys_AreStrippedFromDisk_AndEmptyLoggingPruned_OthersKept()
    {
        WriteSettings("""
        { "schemaVersion": 2, "language": "de",
          "logging": { "level": "debug" },
          "telemetry": { "safeMode": false, "netcard": "Ethernet 2" },
          "display": { "units": "imperial", "customColors": [4278190080, 4294901760] } }
        """);

        JsonNode? disk = LoadSaveRead();

        Assert.NotNull(disk);
        Assert.Null(disk!["logging"]);
        Assert.Null(disk["telemetry"]?["safeMode"]);
        Assert.Null(disk["display"]?["customColors"]);
        Assert.Equal("\"imperial\"", disk["display"]?["units"]?.ToJsonString());
        Assert.Equal("\"Ethernet 2\"", disk["telemetry"]?["netcard"]?.ToJsonString());
        Assert.Equal("\"de\"", disk["language"]?.ToJsonString());
    }

    [Fact]
    public void T025_V2File_UnknownSiblingUnderLogging_IsKept_LoggingNotPruned()
    {
        WriteSettings("{ \"schemaVersion\": 2, \"logging\": { \"level\": \"debug\", \"future\": 7 } }");

        JsonNode? disk = LoadSaveRead();

        Assert.Null(disk?["logging"]?["level"]);
        Assert.Equal("7", disk?["logging"]?["future"]?.ToJsonString());
    }

    [Fact]
    public void T025_V1File_DeadKeys_AreStrippedAfterMigration()
    {
        WriteSettings("""
        { "schemaVersion": 1, "language": "cs",
          "logging": { "level": "info" },
          "telemetry": { "safeMode": true },
          "display": { "customColors": [1, 2] } }
        """);

        JsonNode? disk = LoadSaveRead();

        Assert.NotNull(disk);
        Assert.Null(disk!["logging"]);
        Assert.Null(disk["telemetry"]?["safeMode"]);
        Assert.Null(disk["display"]?["customColors"]);
        Assert.Equal("\"cs\"", disk["language"]?.ToJsonString());
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("\"true\"")]
    [InlineData("null")]
    [InlineData("0")]
    public void T025_SafeMode_AnyValueType_IsStripped(string literal)
    {
        WriteSettings("{ \"schemaVersion\": 2, \"telemetry\": { \"safeMode\": " + literal + ", \"hideDisks\": true } }");

        JsonNode? disk = LoadSaveRead();

        Assert.Null(disk?["telemetry"]?["safeMode"]);
        Assert.Equal("true", disk?["telemetry"]?["hideDisks"]?.ToJsonString());
    }

    [Theory]
    [InlineData("[4278190080]")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{ \"a\": 1 }")]
    [InlineData("\"red\"")]
    public void T025_CustomColors_AnyValueType_IsStripped(string literal)
    {
        WriteSettings("{ \"schemaVersion\": 2, \"display\": { \"units\": \"metric\", \"customColors\": " + literal + " } }");

        JsonNode? disk = LoadSaveRead();

        Assert.Null(disk?["display"]?["customColors"]);
        Assert.Equal("\"metric\"", disk?["display"]?["units"]?.ToJsonString());
    }

    [Theory]
    [InlineData("\"debug\"")]
    [InlineData("3")]
    [InlineData("null")]
    public void T025_LoggingLevel_AnyValueType_IsStripped(string literal)
    {
        WriteSettings("{ \"schemaVersion\": 2, \"logging\": { \"level\": " + literal + " } }");

        JsonNode? disk = LoadSaveRead();

        Assert.Null(disk?["logging"]);
    }

    [Theory]
    [InlineData("\"logging\": 5")]
    [InlineData("\"logging\": \"x\"")]
    [InlineData("\"logging\": [1]")]
    [InlineData("\"telemetry\": 5")]
    [InlineData("\"display\": \"x\"")]
    public void T025_NonObjectParent_DoesNotThrow_AndIsLeftUntouched(string member)
    {
        WriteSettings("{ \"schemaVersion\": 2, " + member + " }");
        JsonNode? expected = JsonNode.Parse("{ " + member + " }");
        string name = member.Substring(1, member.IndexOf('"', 1) - 1);

        JsonNode? disk = null;
        Exception? ex = Record.Exception(() => disk = LoadSaveRead());

        Assert.Null(ex);
        Assert.Equal(expected![name]!.ToJsonString(), disk?[name]?.ToJsonString());
    }

    [Fact]
    public void T025_FreshDefaultFile_HasNoDeadKeys_AndSecondLoadSaveIsByteStable()
    {
        var store = new SettingsStore(_dir);
        store.Load();
        store.Save();
        JsonNode? disk = ParseFile(SettingsFile);
        Assert.Null(disk?["logging"]);
        Assert.Null(disk?["telemetry"]?["safeMode"]);
        Assert.Null(disk?["display"]?["customColors"]);
        byte[] first = File.ReadAllBytes(SettingsFile);

        var again = new SettingsStore(_dir);
        again.Load();
        again.Save();

        Assert.Equal(first, File.ReadAllBytes(SettingsFile));
    }

    [Fact]
    public void T025_OldFile_SecondLoadSaveAfterStrip_IsByteStable()
    {
        WriteSettings("""
        { "schemaVersion": 2, "logging": { "level": "debug" }, "telemetry": { "safeMode": false },
          "display": { "customColors": [1] } }
        """);
        LoadSaveRead();
        byte[] first = File.ReadAllBytes(SettingsFile);

        LoadSaveRead();

        Assert.DoesNotContain("customColors", Encoding.UTF8.GetString(first));
        Assert.Equal(first, File.ReadAllBytes(SettingsFile));
    }

    // T058 (T033b): shell.trayHintShown is dead (tray hint balloon removed): stripped on Load, gone after Save, empty "shell" pruned.
    [Fact]
    public void T058_ShellTrayHintShown_IsStrippedFromDisk_ShellPrunedWhenEmpty_AndByteStable()
    {
        WriteSettings("{ \"schemaVersion\": 2, \"shell\": { \"autostart\": true, \"trayHintShown\": true } }");

        JsonNode? disk = LoadSaveRead();

        Assert.NotNull(disk);
        Assert.NotNull(disk!["shell"]);
        Assert.Null(disk["shell"]?["trayHintShown"]);
        Assert.Equal("true", disk["shell"]?["autostart"]?.ToJsonString());

        WriteSettings("{ \"schemaVersion\": 2, \"shell\": { \"trayHintShown\": \"yes\" } }");
        JsonNode? only = LoadSaveRead();
        Assert.Null(only?["shell"]?["trayHintShown"]);
        byte[] first = File.ReadAllBytes(SettingsFile);

        LoadSaveRead();

        Assert.DoesNotContain("trayHintShown", Encoding.UTF8.GetString(first));
        Assert.Equal(first, File.ReadAllBytes(SettingsFile));
    }

    // Case 6: *.tmp files in the settings dir that match the store temp naming and are older than 1 minute are removed on Load;
    // fresh ones are kept.
    [Fact]
    public void Load_DeletesOrphanTmpOlderThanOneMinute_KeepsFreshTmp()
    {
        Seed();
        string oldSettingsTmp = SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string oldDevicesTmp = DevicesFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string freshTmp = DevicesFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(oldSettingsTmp, "{}", new UTF8Encoding(false));
        File.WriteAllText(oldDevicesTmp, "{}", new UTF8Encoding(false));
        File.WriteAllText(freshTmp, "{}", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(oldSettingsTmp, DateTime.UtcNow.AddMinutes(-2));
        File.SetLastWriteTimeUtc(oldDevicesTmp, DateTime.UtcNow.AddMinutes(-2));
        File.SetLastWriteTimeUtc(freshTmp, DateTime.UtcNow);

        var store = new SettingsStore(_dir);
        store.Load();

        Assert.False(File.Exists(oldSettingsTmp), "orphan settings tmp older than 1 minute must be deleted on Load");
        Assert.False(File.Exists(oldDevicesTmp), "orphan devices tmp older than 1 minute must be deleted on Load");
        Assert.True(File.Exists(freshTmp), "fresh tmp file must be kept on Load");
    }

    private static FileStream Lock(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    [Fact]
    public void KnownDevices_LockedFile_ReturnsLastKnownList_FromNewStore()
    {
        Seed();
        var first = new SettingsStore(_dir).KnownDevices();
        using var locker = Lock(DevicesFile);

        var again = new SettingsStore(_dir).KnownDevices();

        Assert.Equal(2, again.Count);
        Assert.Equal(first, again);
    }

    [Fact]
    public void KnownDevices_LockedFile_NeverRead_ReturnsEmpty()
    {
        File.WriteAllText(DevicesFile, "{ \"devices\": { \"dev-x\": {} } }");
        using var locker = Lock(DevicesFile);

        Assert.Empty(new SettingsStore(_dir).KnownDevices());
    }

    [Fact]
    public void ForgetDevice_LockedFile_FreshStore_ReturnsFalse_AndLosesNothing()
    {
        Seed();
        var store = new SettingsStore(_dir) { RetryDelay = _ => { } };
        byte[] before = File.ReadAllBytes(DevicesFile);
        using (Lock(DevicesFile))
        {
            Assert.False(store.ForgetDevice(DeviceId));
        }

        Assert.False(store.HasPendingChanges);
        Assert.Equal(before, File.ReadAllBytes(DevicesFile));
    }

    [Fact]
    public void ForgetDevice_LockedFile_LoadedStore_StaysPending_ThenRemovesOnlyThatId()
    {
        Seed();
        var store = new SettingsStore(_dir) { RetryDelay = _ => { } };
        store.Load();
        using (Lock(DevicesFile))
        {
            Assert.True(store.ForgetDevice(DeviceId));
            Assert.True(store.HasPendingChanges);
        }

        store.Save();

        JsonNode? devices = ParseFile(DevicesFile);
        Assert.Null(DeviceRecord(devices, DeviceId));
        Assert.NotNull(DeviceRecord(devices, OtherDeviceId));
    }

    [Fact]
    public void Save_LockedDevicesJson_ReturnsFalse_LogsOnce_ThenSucceedsAfterUnlock()
    {
        Seed();
        var log = new List<string>();
        var store = new SettingsStore(_dir, new SettingsStoreOptions { Log = log.Add }) { RetryDelay = _ => { } };
        store.Load();
        byte[] before = File.ReadAllBytes(DevicesFile);
        store.SetDeviceField(DeviceId, "activeThemeId", JsonValue.Create("t9"));
        using (Lock(DevicesFile))
        {
            Assert.False(store.Save());
        }

        Assert.Single(log);
        Assert.Contains(_dir, log[0]);
        Assert.True(store.HasPendingChanges);
        Assert.Equal(before, File.ReadAllBytes(DevicesFile));

        Assert.True(store.Save());
        JsonNode? devices = ParseFile(DevicesFile);
        Assert.Equal("\"t9\"", DeviceRecord(devices, DeviceId)?["activeThemeId"]?.ToJsonString());
        Assert.NotNull(DeviceRecord(devices, OtherDeviceId));
    }

    [Fact]
    public void Save_LockedSettingsJson_ReturnsFalse_LogsOnce()
    {
        Seed();
        var log = new List<string>();
        var store = new SettingsStore(_dir, new SettingsStoreOptions { Log = log.Add }) { RetryDelay = _ => { } };
        store.Load();
        store.Model.Set("language", JsonValue.Create("sk"));
        using (Lock(SettingsFile))
        {
            Assert.False(store.Save());
        }

        Assert.Single(log);
    }

    [Fact]
    public void Save_Normal_ReturnsTrue_NoLog_SameContentOnSecondSave()
    {
        Seed();
        var log = new List<string>();
        var store = new SettingsStore(_dir, new SettingsStoreOptions { Log = log.Add });
        store.Load();
        store.Model.Set("language", JsonValue.Create("sk"));

        Assert.True(store.Save());
        byte[] settings = File.ReadAllBytes(SettingsFile);
        byte[] devices = File.ReadAllBytes(DevicesFile);
        Assert.True(store.Save());

        Assert.Empty(log);
        Assert.Equal(settings, File.ReadAllBytes(SettingsFile));
        Assert.Equal(devices, File.ReadAllBytes(DevicesFile));
    }
}
