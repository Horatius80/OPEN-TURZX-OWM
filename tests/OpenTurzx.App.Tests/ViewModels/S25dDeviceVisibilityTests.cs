// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.Linq;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S25d SysInfo device picker (spec docs/specs/S25d-sysinfo-device-picker.md).
// RED: DeviceVisibilityChoice / DeviceVisibilityStore / DeviceVisibilityModel / SysInfoDeviceCandidate /
// StableDeviceIds do not exist yet -> compile-RED for the whole App.Tests project until GREEN.
// Pure VM/data only: fake global IAppSettingsStore (Read/Write/WriteCount), no view, no UI thread.
public class S25dDeviceVisibilityTests
{
    private const string Storage = "storage";
    private const string Network = "network";
    private const string Fans = "fans";

    // ---- 1. tri-state per device id in GLOBAL settings store, round-trip, unknown ids kept ----

    [Fact]
    public void Store_TriState_RoundTripsThroughGlobalAppSettings()
    {
        var global = new FakeAppSettings();
        var first = new DeviceVisibilityStore(global);

        first.Set("net:{GUID-1}", DeviceVisibilityChoice.Shown);
        first.Set("disk:1A2B-3C4D", DeviceVisibilityChoice.Hidden);

        Assert.True(global.WriteCount >= 2, "choices must be persisted through the global IAppSettingsStore");

        var second = new DeviceVisibilityStore(global);
        Assert.Equal(DeviceVisibilityChoice.Shown, second.Get("net:{GUID-1}"));
        Assert.Equal(DeviceVisibilityChoice.Hidden, second.Get("disk:1A2B-3C4D"));
        Assert.Equal(DeviceVisibilityChoice.Auto, second.Get("fan:never-set"));
    }

    [Fact]
    public void Store_UnknownIds_AreKeptWhenOtherIdsChange()
    {
        var global = new FakeAppSettings();
        var store = new DeviceVisibilityStore(global);

        store.Set("disk:GONE-SERIAL", DeviceVisibilityChoice.Hidden); // removable disk, currently unplugged
        store.Set("fan:cpu", DeviceVisibilityChoice.Shown);           // unrelated change afterwards

        var reloaded = new DeviceVisibilityStore(global);
        Assert.Equal(DeviceVisibilityChoice.Hidden, reloaded.Get("disk:GONE-SERIAL"));
        Assert.Equal(DeviceVisibilityChoice.Shown, reloaded.Get("fan:cpu"));
    }

    // ---- 2. Auto rule (default, no user choice) ----

    [Fact]
    public void Auto_FanAtZeroRpm_IsHidden()
    {
        var model = NewModel();
        var fan0 = new SysInfoDeviceCandidate(StableDeviceIds.Fan("cpu"), "CPU FAN", IsActive: false, LiveValue: "0 RPM");

        model.Evaluate(Fans, new[] { fan0 }, fanSensorsPresent: true);

        Assert.False(model.IsVisible(fan0.Id));
    }

    [Fact]
    public void Auto_AdapterNotUp_IsHidden()
    {
        var model = NewModel();
        var wifi = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{GUID-9}", "AA-BB-CC-DD-EE-FF", "Wi-Fi"), "Wi-Fi", IsActive: false, LiveValue: "disconnected");

        model.Evaluate(Network, new[] { wifi }, fanSensorsPresent: true);

        Assert.False(model.IsVisible(wifi.Id));
    }

    [Fact]
    public void Auto_ActiveDevice_IsShown()
    {
        var model = NewModel();
        var eth = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{GUID-1}", null, "Ethernet"), "Ethernet", IsActive: true, LiveValue: "1 Gb/s");

        model.Evaluate(Network, new[] { eth }, fanSensorsPresent: true);

        Assert.True(model.IsVisible(eth.Id));
    }

    // ---- sticky: once seen active, stays visible for the VM lifetime ----

    [Fact]
    public void Auto_Sticky_ActiveDeviceStaysVisibleAfterGoingInactive()
    {
        var model = NewModel();
        var disk = new SysInfoDeviceCandidate(StableDeviceIds.Disk("1A2B-3C4D", "Samsung 990"), "C: Samsung 990", IsActive: true, LiveValue: "41 %");
        model.Evaluate(Storage, new[] { disk }, fanSensorsPresent: true);
        Assert.True(model.IsVisible(disk.Id));

        var idle = disk with { IsActive = false, LiveValue = "0 %" };
        model.Evaluate(Storage, new[] { idle }, fanSensorsPresent: true);

        Assert.True(model.IsVisible(disk.Id));
    }

    [Fact]
    public void Auto_Sticky_LatchResetsOnNewVmLifetime()
    {
        var global = new FakeAppSettings();
        var inactive = new SysInfoDeviceCandidate(StableDeviceIds.Fan("pump"), "PUMPA", IsActive: false, LiveValue: "0 RPM");

        var before = new DeviceVisibilityModel(new DeviceVisibilityStore(global));
        before.Evaluate(Fans, new[] { inactive with { IsActive = true, LiveValue = "1900 RPM" } }, fanSensorsPresent: true);
        Assert.True(before.IsVisible(inactive.Id));

        var afterRestart = new DeviceVisibilityModel(new DeviceVisibilityStore(global));
        afterRestart.Evaluate(Fans, new[] { inactive }, fanSensorsPresent: true);
        Assert.False(afterRestart.IsVisible(inactive.Id));
    }

    // ---- 3. explicit overrides ----

    [Fact]
    public void Shown_ForcesVisibleAtZeroRpm()
    {
        var model = NewModel();
        var fan = new SysInfoDeviceCandidate(StableDeviceIds.Fan("case1"), "SKRIN 1", IsActive: false, LiveValue: "0 RPM");
        model.SetChoice(fan.Id, DeviceVisibilityChoice.Shown);

        model.Evaluate(Fans, new[] { fan }, fanSensorsPresent: true);

        Assert.True(model.IsVisible(fan.Id));
    }

    [Fact]
    public void Hidden_ForcesHiddenWhenActive()
    {
        var model = NewModel();
        var eth = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{GUID-1}", null, "Ethernet"), "Ethernet", IsActive: true, LiveValue: "1 Gb/s");
        model.SetChoice(eth.Id, DeviceVisibilityChoice.Hidden);

        model.Evaluate(Network, new[] { eth }, fanSensorsPresent: true);

        Assert.False(model.IsVisible(eth.Id));
    }

    [Fact]
    public void ResetCard_ClearsChoicesOfThatCardOnly()
    {
        var global = new FakeAppSettings();
        var model = new DeviceVisibilityModel(new DeviceVisibilityStore(global));
        const string fanId = "fan:cpu";
        const string netId = "net:{GUID-1}";
        model.SetChoice(fanId, DeviceVisibilityChoice.Shown);
        model.SetChoice(netId, DeviceVisibilityChoice.Hidden);

        model.ResetCard(Fans, new[] { fanId });

        var store = new DeviceVisibilityStore(global);
        Assert.Equal(DeviceVisibilityChoice.Auto, store.Get(fanId));
        Assert.Equal(DeviceVisibilityChoice.Hidden, store.Get(netId));
    }

    // ---- 4. hidden count (for the "-N" badge) and empty state ----

    [Fact]
    public void HiddenCount_CountsAutoAndForcedHidden()
    {
        var model = NewModel();
        var activeForcedHidden = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{G-A}", null, "A"), "A", IsActive: true, LiveValue: "up");
        var activeAuto = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{G-B}", null, "B"), "B", IsActive: true, LiveValue: "up");
        var downAuto = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{G-C}", null, "C"), "C", IsActive: false, LiveValue: "down");
        var downForcedShown = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{G-D}", null, "D"), "D", IsActive: false, LiveValue: "down");
        model.SetChoice(activeForcedHidden.Id, DeviceVisibilityChoice.Hidden);
        model.SetChoice(downForcedShown.Id, DeviceVisibilityChoice.Shown);

        model.Evaluate(Network, new[] { activeForcedHidden, activeAuto, downAuto, downForcedShown }, fanSensorsPresent: true);

        Assert.Equal(2, model.HiddenCount(Network)); // activeForcedHidden + downAuto
        Assert.False(model.IsAllHidden(Network));
    }

    [Fact]
    public void IsAllHidden_TrueWhenEveryDeviceOfCardIsHidden()
    {
        var model = NewModel();
        var a = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{G-A}", null, "A"), "A", IsActive: false, LiveValue: "down");
        var b = new SysInfoDeviceCandidate(StableDeviceIds.Adapter("{G-B}", null, "B"), "B", IsActive: false, LiveValue: "down");

        model.Evaluate(Network, new[] { a, b }, fanSensorsPresent: true);

        Assert.Equal(2, model.HiddenCount(Network));
        Assert.True(model.IsAllHidden(Network));
    }

    // ---- 5. placeholders only when fan sensors are absent ----

    [Fact]
    public void Placeholders_ShownWhenNoFanSensorsReported()
    {
        var model = NewModel();

        Assert.True(model.ShowFanPlaceholders(new SysInfoDeviceCandidate[0], fanSensorsPresent: false));
    }

    [Fact]
    public void Placeholders_NotShownWhenAllFansReadZeroRpm()
    {
        var model = NewModel();
        var fans = new[]
        {
            new SysInfoDeviceCandidate(StableDeviceIds.Fan("cpu"), "CPU FAN", IsActive: false, LiveValue: "0 RPM"),
            new SysInfoDeviceCandidate(StableDeviceIds.Fan("gpu"), "GPU FAN", IsActive: false, LiveValue: "0 RPM"),
        };

        Assert.False(model.ShowFanPlaceholders(fans, fanSensorsPresent: true));
    }

    // ---- 6. stable ids ----

    [Fact]
    public void StableId_Disk_UsesVolumeSerial_NotDisplayName()
    {
        Assert.Equal("disk:1A2B-3C4D", StableDeviceIds.Disk("1A2B-3C4D", "Samsung 990"));
        Assert.Equal(StableDeviceIds.Disk("1A2B-3C4D", "Samsung 990"), StableDeviceIds.Disk("1A2B-3C4D", "Renamed model"));
    }

    [Fact]
    public void StableId_Disk_FallsBackToModelWhenSerialMissing()
    {
        Assert.Equal("diskmodel:Samsung 990", StableDeviceIds.Disk(null, "Samsung 990"));
        Assert.NotEqual(StableDeviceIds.Disk("1A2B-3C4D", "Samsung 990"), StableDeviceIds.Disk(null, "Samsung 990"));
    }

    [Fact]
    public void StableId_Adapter_UsesGuid_FallsBackToMac()
    {
        Assert.Equal("net:{GUID-1}", StableDeviceIds.Adapter("{GUID-1}", "AA-BB-CC-DD-EE-FF", "Ethernet"));
        Assert.Equal("netmac:AA-BB-CC-DD-EE-FF", StableDeviceIds.Adapter(null, "AA-BB-CC-DD-EE-FF", "Ethernet"));
    }

    [Fact]
    public void StableId_Fan_UsesProviderSensorId()
    {
        Assert.Equal("fan:cpu.fan", StableDeviceIds.Fan("cpu.fan"));
    }

    private static DeviceVisibilityModel NewModel() =>
        new(new DeviceVisibilityStore(new FakeAppSettings()));

    private sealed class FakeAppSettings : IAppSettingsStore
    {
        private readonly Dictionary<string, string> _values = new();

        public int WriteCount { get; private set; }

        public string? Read(string key) => _values.TryGetValue(key, out var v) ? v : null;

        public void Write(string key, string value)
        {
            _values[key] = value;
            WriteCount++;
        }
    }
}
