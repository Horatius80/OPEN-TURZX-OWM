// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

// T352: ForgetDevice removes one device record from devices.json. Headless: temp dir only.
public sealed class DeviceForgetStoreTests : IDisposable
{
    private readonly string _dir;

    public DeviceForgetStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-settings-forget-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string DevicesFile => Path.Combine(_dir, "devices.json");

    private const string Seeded = """
        {"schemaVersion":2,"devices":{
          "dev-a":{"id":"dev-a","activeThemeId":"t1"},
          "dev-b":{"id":"dev-b","activeThemeId":"t2","futureField":{"x":1}}}}
        """;

    private void Seed() => File.WriteAllText(DevicesFile, Seeded);

    private JsonObject DiskDevices() => (JsonObject)JsonNode.Parse(File.ReadAllText(DevicesFile))!["devices"]!;

    private void AssertOnlyDevAForgotten()
    {
        JsonObject devices = DiskDevices();
        Assert.False(devices.ContainsKey("dev-a"));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Seeded)!["devices"]!["dev-b"], devices["dev-b"]));
        var fresh = new SettingsStore(_dir);
        fresh.Load();
        Assert.Null(fresh.GetDeviceField("dev-a", "activeThemeId"));
        Assert.Equal("t2", fresh.GetDeviceField("dev-b", "activeThemeId")!.GetValue<string>());
    }

    [Fact]
    public void LoadedStore_ForgetsRecord_AndKeepsOthers()
    {
        Seed();
        var store = new SettingsStore(_dir);
        store.Load();

        Assert.True(store.ForgetDevice("dev-a"));

        Assert.Null(store.GetDeviceField("dev-a", "activeThemeId"));
        AssertOnlyDevAForgotten();
    }

    [Fact]
    public void NeverLoadedStore_ForgetsRecordThatIsOnlyOnDisk()
    {
        Seed();

        Assert.True(new SettingsStore(_dir).ForgetDevice("dev-a"));

        AssertOnlyDevAForgotten();
    }

    [Theory]
    [InlineData("dev-unknown")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownOrEmptyId_ReturnsFalse_AndWritesNothing(string? id)
    {
        Seed();

        Assert.False(new SettingsStore(_dir).ForgetDevice(id!));

        Assert.Equal(Seeded, File.ReadAllText(DevicesFile));
        Assert.Equal(new[] { DevicesFile }, Directory.GetFiles(_dir));
    }
}
