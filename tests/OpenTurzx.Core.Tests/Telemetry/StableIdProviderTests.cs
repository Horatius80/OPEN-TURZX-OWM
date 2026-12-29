// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S25d stable ids (RED, CEO contract 2026-11-19; spec docs/specs/S25d-sysinfo-device-picker.md "Stable id contract").
// disk.info = "model|bus|bytesTotal|diskNumber|volumeSerial"; volumeSerial = 8 uppercase hex digits, empty if unknown.
// net.adapters line = "name|description|bitsPerSecond|guid|mac"; guid = NetworkInterface.Id ("{...}"), mac = 12 uppercase hex, empty if unknown.
// RED (compile): IDiskVolume.VolumeSerial, INetAdapter.Id and INetAdapter.Mac do not exist yet.
// Fakes only, no hardware, headless.
public sealed class StableIdProviderTests
{
    private sealed class FakeVolume : IDiskVolume
    {
        public FakeVolume(string letter, string? model, DiskBusType bus, long totalBytes, int? diskNumber, string? volumeSerial)
        {
            Letter = letter;
            Model = model;
            Bus = bus;
            TotalBytes = totalBytes;
            DiskNumber = diskNumber;
            VolumeSerial = volumeSerial;
        }

        public string Letter { get; }
        public string? Model { get; }
        public DiskBusType Bus { get; }
        public long TotalBytes { get; }
        public int? DiskNumber { get; }
        public string? VolumeSerial { get; }
    }

    private sealed class FakeVolumes : IDiskVolumes
    {
        public List<IDiskVolume> Items { get; } = new();
        public IReadOnlyList<IDiskVolume> Volumes => Items;
    }

    private sealed class FakeAdapter : INetAdapter
    {
        public FakeAdapter(string name, string? description, long speedBps, string? id, string? mac)
        {
            Name = name;
            Description = description;
            SpeedBps = speedBps;
            Id = id;
            Mac = mac;
        }

        public string Name { get; }
        public string? Description { get; }
        public bool IsUp => true;
        public bool IsLoopback => false;
        public bool IsTunnel => false;
        public bool IsVirtual => false;
        public long SpeedBps { get; }
        public string? Id { get; }
        public string? Mac { get; }
    }

    private sealed class FakeAdapters : INetAdapters
    {
        public List<INetAdapter> Items { get; } = new();
        public IReadOnlyList<INetAdapter> Adapters => Items;
    }

    private static DiskInfoProvider MakeDisk(params IDiskVolume[] volumes)
    {
        var source = new FakeVolumes();
        source.Items.AddRange(volumes);
        return new DiskInfoProvider(source);
    }

    private static NetAdaptersProvider MakeNet(params INetAdapter[] adapters)
    {
        var source = new FakeAdapters();
        source.Items.AddRange(adapters);
        return new NetAdaptersProvider(source);
    }

    [Fact]
    public void Disk_Read_EmitsVolumeSerialAsFifthField()
    {
        var provider = MakeDisk(new FakeVolume("C", "Samsung SSD 990 PRO 2TB", DiskBusType.NVMe, 2000398934016L, 0, "1A2B3C4D"));

        var value = provider.Read("disk.info", "C:");

        Assert.Equal("Samsung SSD 990 PRO 2TB|NVMe|2000398934016|0|1A2B3C4D", value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Disk_Read_EmptyFifthField_WhenVolumeSerialUnknown(string? serial)
    {
        var provider = MakeDisk(new FakeVolume("C", "Samsung SSD 990 PRO 2TB", DiskBusType.NVMe, 2000398934016L, 0, serial));

        var value = provider.Read("disk.info", "C:");

        Assert.Equal("Samsung SSD 990 PRO 2TB|NVMe|2000398934016|0|", value);
    }

    [Fact]
    public void Net_Read_EmitsGuidAndMacAsFourthAndFifthFields()
    {
        var provider = MakeNet(new FakeAdapter(
            "Ethernet",
            "Intel(R) Ethernet Controller (3) I225-V",
            2500000000L,
            "{6F1E0C2A-1B2C-4D5E-8F90-A1B2C3D4E5F6}",
            "0011223344AA"));

        var value = provider.Read("net.adapters", "");

        Assert.Equal(
            "Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000|{6F1E0C2A-1B2C-4D5E-8F90-A1B2C3D4E5F6}|0011223344AA",
            value);
    }

    [Fact]
    public void Net_Read_EmptyGuidAndMacFields_WhenUnknown()
    {
        var provider = MakeNet(new FakeAdapter("Ethernet", "Intel(R) Ethernet Controller (3) I225-V", 2500000000L, null, null));

        var value = provider.Read("net.adapters", "");

        Assert.Equal("Ethernet|Intel(R) Ethernet Controller (3) I225-V|2500000000||", value);
    }
}
