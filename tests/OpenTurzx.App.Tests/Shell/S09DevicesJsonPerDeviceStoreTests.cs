// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S09 / S08 4.5 SCOPE3, RO8: per-device display fields persisted through the REAL DevicesJsonDeviceSettingsStore.
public sealed class S09DevicesJsonPerDeviceStoreTests : IDisposable
{
    private const string One = "Wch:SN-1";
    private const string Two = "Wch:SN-2";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s09-devices-store", Guid.NewGuid().ToString("N"));
    private string SettingsDir => Path.Combine(_dir, "settings");
    private string DevicesFile => Path.Combine(SettingsDir, "devices.json");

    public S09DevicesJsonPerDeviceStoreTests()
    {
        Directory.CreateDirectory(SettingsDir);
        File.WriteAllText(DevicesFile,
            """{"devices":{"Wch:SN-1":{"name":"A","brightness":100,"activeThemeId":"t1","hideData":false,"offlineClock":true,"burnPrevent":true,"randomThemeAtStart":false},"Wch:SN-2":{"name":"B","brightness":100,"activeThemeId":"t2","burnPrevent":false}}}""");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static bool? Flag(SettingsStore s, string id, string field)
        => s.GetDeviceField(id, field)?.GetValue<bool>();

    private static string? Text(SettingsStore s, string id, string field)
        => s.GetDeviceField(id, field)?.GetValue<string>();

    private static DeviceSettingsDto WithFlags(DeviceSettingsDto d, bool hide, bool clock, bool burn, bool random)
        => d with { HideData = hide, OfflineClock = clock, BurnPrevent = burn, RandomThemeAtStart = random };

    [Fact]
    public void Flags_RoundTrip_ThroughRealStore_AndOnDisk()
    {
        var store = new DevicesJsonDeviceSettingsStore(SettingsDir);
        DeviceSettingsDto loaded = store.Load(One);
        Assert.False(loaded.HideData);
        Assert.True(loaded.OfflineClock);
        Assert.True(loaded.BurnPrevent);
        Assert.False(loaded.RandomThemeAtStart);

        store.Save(One, WithFlags(loaded, hide: true, clock: false, burn: false, random: true));

        var reloaded = new DevicesJsonDeviceSettingsStore(SettingsDir).Load(One);
        Assert.True(reloaded.HideData, "hideData must round-trip");
        Assert.False(reloaded.OfflineClock, "offlineClock must round-trip");
        Assert.False(reloaded.BurnPrevent, "burnPrevent must round-trip");
        Assert.True(reloaded.RandomThemeAtStart, "randomThemeAtStart must round-trip");

        var disk = new SettingsStore(SettingsDir);
        disk.Load();
        Assert.Equal<bool?>(true, Flag(disk, One, "hideData"));
        Assert.Equal<bool?>(false, Flag(disk, One, "offlineClock"));
        Assert.Equal<bool?>(false, Flag(disk, One, "burnPrevent"));
        Assert.Equal<bool?>(true, Flag(disk, One, "randomThemeAtStart"));
    }

    [Fact]
    public void OnlyChangedField_IsWritten_OtherWriterBurnPreventOnDiskSurvives()
    {
        var store = new DevicesJsonDeviceSettingsStore(SettingsDir);
        DeviceSettingsDto loaded = store.Load(One);
        Assert.True(loaded.BurnPrevent, "precondition: burnPrevent loaded as true");

        // Another writer (e.g. a second process) flips burnPrevent on disk after this store's Load.
        var other = new SettingsStore(SettingsDir);
        other.Load();
        other.SetDeviceField(One, "burnPrevent", JsonValue.Create(false));
        other.Save();

        // This store saves a hideData change only; its in-memory burnPrevent is still the stale true.
        store.Save(One, loaded with { HideData = true });

        var disk = new SettingsStore(SettingsDir);
        disk.Load();
        Assert.Equal<bool?>(true, Flag(disk, One, "hideData"));
        Assert.Equal<bool?>(false, Flag(disk, One, "burnPrevent"));
    }

    [Fact]
    public void TwoDevices_SaveOfOne_DoesNotTouchTheOther()
    {
        var store = new DevicesJsonDeviceSettingsStore(SettingsDir);
        DeviceSettingsDto one = store.Load(One);
        DeviceSettingsDto two = store.Load(Two);
        Assert.False(two.BurnPrevent, "precondition: device two burnPrevent false");

        store.Save(One, WithFlags(one with { Name = "A2" }, hide: true, clock: false, burn: false, random: true));

        var disk = new SettingsStore(SettingsDir);
        disk.Load();
        Assert.Equal("A2", Text(disk, One, "name"));
        Assert.Equal<bool?>(true, Flag(disk, One, "hideData"));

        Assert.Equal("B", Text(disk, Two, "name"));
        Assert.Equal("t2", Text(disk, Two, "activeThemeId"));
        Assert.Equal<bool?>(false, Flag(disk, Two, "burnPrevent"));
        Assert.Null(disk.GetDeviceField(Two, "hideData"));
        Assert.Null(disk.GetDeviceField(Two, "offlineClock"));
        Assert.Null(disk.GetDeviceField(Two, "randomThemeAtStart"));

        DeviceSettingsDto twoAfter = new DevicesJsonDeviceSettingsStore(SettingsDir).Load(Two);
        Assert.False(twoAfter.HideData);
        Assert.True(twoAfter.OfflineClock);
        Assert.False(twoAfter.BurnPrevent);
        Assert.False(twoAfter.RandomThemeAtStart);
    }
}
