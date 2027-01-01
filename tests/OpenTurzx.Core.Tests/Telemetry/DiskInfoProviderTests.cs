// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S25 sec 2 (RED): disk.info, sub = drive letter ("C:"). Core returns raw parts joined by "|" (CEO 2026-11-19):
// "model|bus|bytesTotal|diskNumber". Empty part = unknown (model blank, bus Unknown, diskNumber null).
// bus token: NVMe/SATA/ATA/SAS/SCSI/RAID; bytesTotal = culture-neutral integer; diskNumber feeds disk.temp[diskNumber].
// Letter is NOT in the value; VM prefixes "C: " and formats size.
// Static parts: volumes read once per provider lifetime. Fakes only, no hardware, headless.
public sealed class DiskInfoProviderTests
{
    private sealed class DiskProbeException : System.Exception
    {
        public DiskProbeException() : base("private detail") { }
    }

    private sealed class FailingVolumes : IDiskVolumes
    {
        public IReadOnlyList<IDiskVolume> Volumes => throw new DiskProbeException();
    }

    [Fact]
    public void T1304_VolumeReadFailure_IsLoggedOnce_WithExceptionTypeOnly()
    {
        using var trace = new TraceCapture();
        var provider = new DiskInfoProvider(new FailingVolumes());

        Assert.Null(provider.Read("disk.info", "C:"));
        Assert.Null(provider.Read("disk.info", "C:"));

        const string line = "disk.info unavailable: DiskProbeException";
        Assert.Contains(line, trace.Text);
        Assert.Equal(2, trace.Text.Split(line).Length);
        Assert.DoesNotContain("private detail", trace.Text);
    }

    private sealed class FakeVolume : IDiskVolume
    {
        public FakeVolume(string letter, string? model, DiskBusType bus, long totalBytes, int? diskNumber)
        {
            Letter = letter;
            Model = model;
            Bus = bus;
            TotalBytes = totalBytes;
            DiskNumber = diskNumber;
        }

        public string Letter { get; }
        public string? Model { get; }
        public DiskBusType Bus { get; }
        public long TotalBytes { get; }
        public int? DiskNumber { get; }
        public string? VolumeSerial => null;
    }

    private sealed class FakeVolumes : IDiskVolumes
    {
        public List<IDiskVolume> Items { get; } = new();
        public int Reads { get; private set; }
        public IReadOnlyList<IDiskVolume> Volumes
        {
            get
            {
                Reads++;
                return Items;
            }
        }
    }

    private static (DiskInfoProvider Provider, FakeVolumes Source) Make(params IDiskVolume[] volumes)
    {
        var source = new FakeVolumes();
        source.Items.AddRange(volumes);
        return (new DiskInfoProvider(source), source);
    }

    [Fact]
    public void Read_ReturnsModelBusBytesAndDiskNumberPipeSeparated()
    {
        var (provider, _) = Make(new FakeVolume("C", "Samsung SSD 990 PRO 2TB", DiskBusType.NVMe, 2000398934016L, 0));

        var value = provider.Read("disk.info", "C:");

        Assert.Equal("Samsung SSD 990 PRO 2TB|NVMe|2000398934016|0|", value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Read_EmptyModelPart_WhenModelMissing(string? model)
    {
        var (provider, _) = Make(new FakeVolume("C", model, DiskBusType.NVMe, 2000398934016L, 0));

        var value = provider.Read("disk.info", "C:");

        Assert.Equal("|NVMe|2000398934016|0|", value);
    }

    [Theory]
    [InlineData(DiskBusType.Sata, "SATA")]
    [InlineData(DiskBusType.Ata, "ATA")]
    [InlineData(DiskBusType.Sas, "SAS")]
    [InlineData(DiskBusType.Scsi, "SCSI")]
    [InlineData(DiskBusType.Raid, "RAID")]
    [InlineData(DiskBusType.NVMe, "NVMe")]
    public void Read_MapsBusToFixedInvariantToken(DiskBusType bus, string token)
    {
        var (provider, _) = Make(new FakeVolume("D", "WD Blue", bus, 1000204886016L, 1));

        var value = provider.Read("disk.info", "D:");

        Assert.Equal("WD Blue|" + token + "|1000204886016|1|", value);
    }

    [Fact]
    public void Read_EmptyBusPart_WhenBusUnknown()
    {
        var (provider, _) = Make(new FakeVolume("E", "Generic Disk", DiskBusType.Unknown, 500107862016L, 2));

        var value = provider.Read("disk.info", "E:");

        Assert.Equal("Generic Disk||500107862016|2|", value);
    }

    [Fact]
    public void Read_EmptyDiskNumberPart_WhenDiskNumberUnknown()
    {
        var (provider, _) = Make(new FakeVolume("F", "Generic Disk", DiskBusType.Sata, 500107862016L, null));

        var value = provider.Read("disk.info", "F:");

        Assert.Equal("Generic Disk|SATA|500107862016||", value);
    }

    [Fact]
    public void Read_AcceptsLowercaseLetterWithoutColon()
    {
        var (provider, _) = Make(new FakeVolume("C", "Samsung SSD 990 PRO 2TB", DiskBusType.NVMe, 2000398934016L, 0));

        var value = provider.Read("disk.info", "c");

        Assert.Equal("Samsung SSD 990 PRO 2TB|NVMe|2000398934016|0|", value);
    }

    [Fact]
    public void Read_ReturnsNull_ForLetterWithoutInternalFixedDrive()
    {
        var (provider, _) = Make(new FakeVolume("C", "Samsung SSD 990 PRO 2TB", DiskBusType.NVMe, 2000398934016L, 0));

        var value = provider.Read("disk.info", "Z:");

        Assert.Null(value);
    }

    [Fact]
    public void Read_ReturnsNull_ForOtherKeys()
    {
        var (provider, _) = Make(new FakeVolume("C", "Samsung SSD 990 PRO 2TB", DiskBusType.NVMe, 2000398934016L, 0));

        var value = provider.Read("disk.volume.used", "C:");

        Assert.Null(value);
    }

    [Fact]
    public void Read_ReadsVolumesOnce_StaticPartsCached()
    {
        var (provider, source) = Make(new FakeVolume("C", "Samsung SSD 990 PRO 2TB", DiskBusType.NVMe, 2000398934016L, 0));

        var first = provider.Read("disk.info", "C:");
        var second = provider.Read("disk.info", "C:");

        Assert.Equal("Samsung SSD 990 PRO 2TB|NVMe|2000398934016|0|", first);
        Assert.Equal(first, second);
        Assert.Equal(1, source.Reads);
    }
}
