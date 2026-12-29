// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

// T737: SettingsStore.KnownDevices() returns (id, name) pairs read from devices.json on every call.
// No Load() required, no writes. Headless: temp dir only.
public sealed class KnownDevicesTests : IDisposable
{
    private readonly string _dir;

    public KnownDevicesTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-settings-known-devices", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string DevicesFile => Path.Combine(_dir, "devices.json");

    private const string Seeded = """
        {"schemaVersion":2,"devices":{
          "dev-a":{"id":"dev-a","name":"Kitchen","activeThemeId":"t1"},
          "dev-b":{"id":"dev-b","name":"Living Room","activeThemeId":"t2"},
          "dev-c":{"id":"dev-c"}}}
        """;

    private void Seed(string content = Seeded) => File.WriteAllText(DevicesFile, content);

    [Fact]
    public void FreshStore_ReturnsIdAndStoredName_WithoutLoad()
    {
        Seed();

        var result = new SettingsStore(_dir).KnownDevices();

        Assert.Equal(
            new[] { ("dev-a", "Kitchen"), ("dev-b", "Living Room"), ("dev-c", "dev-c") },
            result);
    }

    [Fact]
    public void RecordWithoutName_ReturnsIdAsName()
    {
        Seed("""{"devices":{"dev-x":{"id":"dev-x"}}}""");

        var result = new SettingsStore(_dir).KnownDevices();

        Assert.Equal(new[] { ("dev-x", "dev-x") }, result);
    }

    [Fact]
    public void RecordWithEmptyName_ReturnsIdAsName()
    {
        Seed("""{"devices":{"dev-y":{"id":"dev-y","name":""}}}""");

        var result = new SettingsStore(_dir).KnownDevices();

        Assert.Equal(new[] { ("dev-y", "dev-y") }, result);
    }

    [Fact]
    public void MissingDevicesJson_ReturnsEmptyList()
    {
        var result = new SettingsStore(_dir).KnownDevices();

        Assert.Empty(result);
    }

    [Fact]
    public void CorruptDevicesJson_ReturnsEmptyList()
    {
        Seed("{ not valid json");

        var result = new SettingsStore(_dir).KnownDevices();

        Assert.Empty(result);
    }

    [Fact]
    public void AfterForgetDevice_IdIsNoLongerReturned()
    {
        Seed();
        var store = new SettingsStore(_dir);

        Assert.True(store.ForgetDevice("dev-a"));

        var result = store.KnownDevices();
        Assert.DoesNotContain(result, r => r.Id == "dev-a");
        Assert.Equal(2, result.Count);
        Assert.Equal("dev-b", result[0].Id);
        Assert.Equal("dev-c", result[1].Id);
    }

    [Fact]
    public void ArrayFormatDevices_ReturnsIdAndName()
    {
        Seed("""{"schemaVersion":2,"devices":[{"id":"dev-1","name":"Garage"},{"id":"dev-2"}]}""");

        var result = new SettingsStore(_dir).KnownDevices();

        Assert.Equal(
            new[] { ("dev-1", "Garage"), ("dev-2", "dev-2") },
            result);
    }

    [Fact]
    public void ReadOnlyStore_NoLoad_ReturnsDiskContent()
    {
        Seed();

        var store = new SettingsStore(_dir);
        // No Load() call — KnownDevices reads from disk under lock.
        var result = store.KnownDevices();

        Assert.Equal(3, result.Count);
        Assert.Equal("dev-a", result[0].Id);
        Assert.Equal("Kitchen", result[0].Name);
    }
}