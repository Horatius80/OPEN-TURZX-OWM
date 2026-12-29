// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S25d stable ids in the VM (RED, CEO contract 2026-11-19; spec docs/specs/S25d-sysinfo-device-picker.md "Stable id contract").
// disk.info 5th field = volume serial -> StableDeviceIds.Disk(serial, model) = "disk:<serial>", fallback "diskmodel:<model>".
// net.adapters 4th/5th fields = guid, mac -> StableDeviceIds.Adapter(guid, mac, name) = "net:<guid>", then "netmac:<mac>", then "netname:<name>".
// Probe: a Hidden choice stored under the expected id must hide exactly that device (HiddenCount), a wrong id must not.
// RED at runtime today: the VM passes null guid/mac/serial. RED compile: IDiskVolume/INetAdapter seams lack the new members.
public class S25dStableIdTests
{
    private const string DiskModel = "Samsung SSD 990 PRO 2TB";
    private const string DiskInfoWithSerial = DiskModel + "|NVMe|2000398934016|1|1A2B3C4D";
    private const string DiskInfoNoSerial = DiskModel + "|NVMe|2000398934016|1|";
    private const string Guid = "{6F1E0C2A-1B2C-4D5E-8F90-A1B2C3D4E5F6}";
    private const string Mac = "0011223344AA";

    [Fact]
    public void Disk_WithVolumeSerial_IsHiddenByDiskSerialId()
    {
        var model = Run(DiskInfoWithSerial, null, "disk:1A2B3C4D");

        Assert.Equal(1, model.HiddenCount("storage"));
    }

    [Fact]
    public void Disk_WithVolumeSerial_DoesNotUseModelFallbackId()
    {
        var model = Run(DiskInfoWithSerial, null, "diskmodel:" + DiskModel);

        Assert.Equal(0, model.HiddenCount("storage"));
    }

    [Fact]
    public void Disk_WithoutVolumeSerial_IsHiddenByModelFallbackId()
    {
        var model = Run(DiskInfoNoSerial, null, "diskmodel:" + DiskModel);

        Assert.Equal(1, model.HiddenCount("storage"));
    }

    [Fact]
    public void Adapter_WithGuid_IsHiddenByNetGuidId()
    {
        var model = Run(null, "Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000|" + Guid + "|" + Mac, "net:" + Guid);

        Assert.Equal(1, model.HiddenCount("network"));
    }

    [Fact]
    public void Adapter_WithGuid_DoesNotUseMacFallbackId()
    {
        var model = Run(null, "Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000|" + Guid + "|" + Mac, "netmac:" + Mac);

        Assert.Equal(0, model.HiddenCount("network"));
    }

    [Fact]
    public void Adapter_WithoutGuid_IsHiddenByMacId()
    {
        var model = Run(null, "Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000||" + Mac, "netmac:" + Mac);

        Assert.Equal(1, model.HiddenCount("network"));
    }

    [Fact]
    public void Adapter_WithoutGuidAndMac_IsHiddenByNameId()
    {
        var model = Run(null, "Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000||", "netname:Ethernet");

        Assert.Equal(1, model.HiddenCount("network"));
    }

    // Builds the VM over a fake source, stores Hidden for the probe ids, runs one tick and returns the visibility model.
    private static DeviceVisibilityModel Run(string? diskInfo, string? netAdapters, params string[] hiddenIds)
    {
        var store = new DeviceVisibilityStore(new FakeAppSettings());
        foreach (var id in hiddenIds)
        {
            store.Set(id, DeviceVisibilityChoice.Hidden);
        }

        var visibility = new DeviceVisibilityModel(store);
        var source = new FakeInfoSource();
        if (diskInfo is not null)
        {
            source.Drives.Add("C");
            source.Set("disk.info", diskInfo, "C");
            source.Set("disk.volume.used", 61, "C");
        }

        if (netAdapters is not null)
        {
            source.Set("net.adapters", netAdapters);
        }

        var tick = new FakeTick();
        _ = new SysInfoViewModel(source, tick, key => key, visibility);
        tick.Fire();
        return visibility;
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new();
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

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
