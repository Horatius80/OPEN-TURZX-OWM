// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
//
// RED tests for S17 "Drive selection (internal disks only)" (docs/specs/S17-info-metrics.md, commit efbbbdd).
// Pure logic, no OS calls. Fake drives stand in for volume -> physical disk -> bus resolution.
//
// CONTRACT (names the Dev must provide; namespace OpenTurzx.Core.Telemetry.Providers.Windows):
//   enum DiskBusType { Unknown, Sata, Ata, NVMe, Sas, Scsi, Raid, Usb, Sd, Mmc, Ieee1394,
//                      FileBackedVirtual, Virtual, Spaces, Iscsi, FibreChannel, Other }
//   record PhysicalDiskInfo(int Number, DiskBusType Bus, bool Removable, bool Virtual, string Model)
//   interface IInternalDriveCandidate
//   {
//       string Letter { get; }                    // no colon
//       bool IsReady { get; }
//       System.IO.DriveType Type { get; }         // Windows DriveType of the volume
//       IReadOnlyList<PhysicalDiskInfo> ResolveDisks();   // backing disks; MAY THROW -> treated as Unknown (exclude)
//   }
//   record InternalDriveSelection(IReadOnlyList<string> Letters, int? TemperatureDiskNumber)
//   static class InternalDrives
//       InternalDriveSelection Select(IEnumerable<IInternalDriveCandidate> drives, string osLetter, int slots)
//         - pure selector: filter (ready, Fixed, all backing disks in accepted bus set, not removable/virtual,
//           not virtual model, throw/empty/Unknown => exclude), alphabetical case-insensitive order,
//           cap to slots, temperature disk = OS drive's disk if accepted, else first accepted disk, else null ("--").
//   class InternalDriveList(Func<IEnumerable<IInternalDriveCandidate>> read, ITimeSource time, string osLetter, int slots)
//       InternalDriveSelection Current()
//         - caches Select() result; re-reads the drive list every 30000 ms of ITimeSource.MonotonicMs (spec row 12).
//         This is the only non-pure contract; it exists only for spec row 12 (refresh cache).
//
// Expected RED: compile failure CS0246 / CS0103 on the contract names above until Dev lands them.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

public sealed class InternalDriveSelectionTests
{
    private const int Slots = 4;

    private sealed class FakeCandidate : IInternalDriveCandidate
    {
        public FakeCandidate(string letter, DriveType type, params PhysicalDiskInfo[] disks)
        {
            Letter = letter;
            Type = type;
            Disks.AddRange(disks);
        }

        public string Letter { get; }
        public bool IsReady { get; set; } = true;
        public DriveType Type { get; }
        public List<PhysicalDiskInfo> Disks { get; } = new();
        public Exception? LookupError { get; set; }

        public IReadOnlyList<PhysicalDiskInfo> ResolveDisks()
        {
            if (LookupError != null) throw LookupError;
            return Disks;
        }
    }

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    private static PhysicalDiskInfo Disk(int number, DiskBusType bus, bool removable = false, bool isVirtual = false, string model = "Generic")
        => new(number, bus, removable, isVirtual, model);

    private static FakeCandidate Fixed(string letter, DiskBusType bus, int disk = 0)
        => new(letter, DriveType.Fixed, Disk(disk, bus));

    private static InternalDriveSelection Select(string osLetter, params IInternalDriveCandidate[] drives)
        => InternalDrives.Select(drives, osLetter, Slots);

    // Row 1
    [Fact]
    public void Select_ShowsNvmeAndSataFixedDrives_InAlphabeticalOrder()
    {
        var sel = Select("C", Fixed("C", DiskBusType.NVMe, 0), Fixed("D", DiskBusType.Sata, 1));

        Assert.Equal(new[] { "C", "D" }, sel.Letters);
    }

    // Row 2
    [Fact]
    public void Select_ExcludesUsbHddEnclosure_EvenWhenWindowsReportsFixed()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            Fixed("D", DiskBusType.Sata, 1),
            Fixed("E", DiskBusType.Usb, 2));

        Assert.Equal(new[] { "C", "D" }, sel.Letters);
    }

    // Row 3
    [Fact]
    public void Select_ExcludesSdCardReportedRemovable()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            Fixed("D", DiskBusType.Sata, 1),
            new FakeCandidate("F", DriveType.Removable, Disk(3, DiskBusType.Sd, removable: true)));

        Assert.Equal(new[] { "C", "D" }, sel.Letters);
    }

    // Row 4
    [Fact]
    public void Select_ExcludesNetworkDrive()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            Fixed("D", DiskBusType.Sata, 1),
            new FakeCandidate("Z", DriveType.Network));

        Assert.Equal(new[] { "C", "D" }, sel.Letters);
    }

    // Row 5
    [Fact]
    public void Select_ExcludesFileBackedVhdVolume()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            Fixed("D", DiskBusType.Sata, 1),
            Fixed("G", DiskBusType.FileBackedVirtual, 4));

        Assert.Equal(new[] { "C", "D" }, sel.Letters);
    }

    // Row 6
    [Fact]
    public void Select_ExcludesOpticalCdRomRamDiskAndVirtualDisk()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            Fixed("D", DiskBusType.Sata, 1),
            new FakeCandidate("H", DriveType.CDRom),
            new FakeCandidate("R", DriveType.Fixed, Disk(5, DiskBusType.Virtual, isVirtual: true, model: "RAM disk")));

        Assert.Equal(new[] { "C", "D" }, sel.Letters);
    }

    // Row 7
    [Fact]
    public void Select_AcceptsSpanningVolume_WhenEveryBackingDiskIsInternal()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            new FakeCandidate("S", DriveType.Fixed, Disk(0, DiskBusType.NVMe), Disk(1, DiskBusType.Sata)));

        Assert.Equal(new[] { "C", "S" }, sel.Letters);
    }

    // Row 8
    [Fact]
    public void Select_ExcludesSpanningVolume_WhenAnyBackingDiskIsUsb()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            new FakeCandidate("S", DriveType.Fixed, Disk(0, DiskBusType.NVMe), Disk(2, DiskBusType.Usb)));

        Assert.Equal(new[] { "C" }, sel.Letters);
    }

    // Row 9 (a): bus lookup throws -> Unknown -> exclude, selector must not propagate
    [Fact]
    public void Select_ExcludesDriveWhoseBusLookupThrows_AndKeepsOthers()
    {
        var broken = Fixed("D", DiskBusType.Sata, 1);
        broken.LookupError = new InvalidOperationException("bus query failed");

        var sel = Select("C", Fixed("C", DiskBusType.NVMe, 0), broken);

        Assert.Equal(new[] { "C" }, sel.Letters);
    }

    // Row 9 (b): bus reported Unknown -> exclude
    [Fact]
    public void Select_ExcludesDriveWithUnknownBus_AndKeepsOthers()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            Fixed("D", DiskBusType.Unknown, 1));

        Assert.Equal(new[] { "C" }, sel.Letters);
    }

    // Row 9 (c) from filter step 6: no extent / no backing disk resolved -> exclude
    [Fact]
    public void Select_ExcludesDriveWithNoBackingDisk()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.NVMe, 0),
            new FakeCandidate("X", DriveType.Fixed));

        Assert.Equal(new[] { "C" }, sel.Letters);
    }

    // Extra (spec filter step 1): not ready -> exclude
    [Fact]
    public void Select_ExcludesNotReadyFixedDrive()
    {
        var notReady = Fixed("D", DiskBusType.Sata, 1);
        notReady.IsReady = false;

        var sel = Select("C", Fixed("C", DiskBusType.NVMe, 0), notReady);

        Assert.Equal(new[] { "C" }, sel.Letters);
    }

    // Row 10
    [Fact]
    public void Select_OrdersAlphabeticallyCaseInsensitive_AndCapsAtSlots()
    {
        var sel = InternalDrives.Select(new IInternalDriveCandidate[]
        {
            Fixed("B", DiskBusType.Sata, 1),
            Fixed("A", DiskBusType.NVMe, 0),
            Fixed("C", DiskBusType.Sas, 2),
            Fixed("E", DiskBusType.Raid, 4),
            Fixed("F", DiskBusType.Sata, 5),
        }, "A", Slots);

        Assert.Equal(new[] { "A", "B", "C", "E" }, sel.Letters);
    }

    // Row 11
    [Fact]
    public void Select_WithOnlyUsbSdAndNetwork_ReturnsNoRingsWithoutThrowing()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.Usb, 0),
            new FakeCandidate("F", DriveType.Removable, Disk(3, DiskBusType.Sd, removable: true)),
            new FakeCandidate("Z", DriveType.Network));

        Assert.Empty(sel.Letters);
        Assert.Null(sel.TemperatureDiskNumber);
    }

    // Row 12 (refresh cache, ~30 s; 10 s and 31 s checkpoints)
    [Fact]
    public void InternalDriveList_KeepsCachedSelection_UntilThirtySecondsElapsed()
    {
        var clock = new FakeClock { MonotonicMs = 0 };
        IReadOnlyList<IInternalDriveCandidate> current = new IInternalDriveCandidate[]
        {
            Fixed("C", DiskBusType.NVMe, 0),
        };
        var list = new InternalDriveList(() => current, clock, "C", Slots);

        var first = list.Current();
        Assert.Equal(new[] { "C" }, first.Letters);

        current = new IInternalDriveCandidate[]
        {
            Fixed("C", DiskBusType.NVMe, 0),
            Fixed("D", DiskBusType.Sata, 1),
        };

        clock.MonotonicMs = 10_000;
        var at10 = list.Current();
        Assert.Equal(new[] { "C" }, at10.Letters);

        clock.MonotonicMs = 31_000;
        var at31 = list.Current();
        Assert.Equal(new[] { "C", "D" }, at31.Letters);
    }

    // Row 13
    [Fact]
    public void Select_TemperatureUsesOsDriveDisk_WithoutMovingOsDriveToFront()
    {
        var sel = Select("D",
            Fixed("C", DiskBusType.NVMe, 0),
            Fixed("D", DiskBusType.Sata, 1));

        Assert.Equal(new[] { "C", "D" }, sel.Letters);
        Assert.Equal(1, sel.TemperatureDiskNumber);
    }

    // Temperature fallback: OS drive not accepted -> first accepted disk (letter order)
    [Fact]
    public void Select_TemperatureFallsBackToFirstAcceptedDisk_WhenOsDriveRejected()
    {
        var sel = Select("C",
            Fixed("C", DiskBusType.Usb, 0),
            Fixed("D", DiskBusType.NVMe, 1),
            Fixed("E", DiskBusType.Sata, 2));

        Assert.Equal(new[] { "D", "E" }, sel.Letters);
        Assert.Equal(1, sel.TemperatureDiskNumber);
    }

    // Temperature none: no accepted drive -> null (row shows "--")
    [Fact]
    public void Select_TemperatureIsNull_WhenNoDriveAccepted()
    {
        var sel = Select("C", Fixed("C", DiskBusType.Usb, 0));

        Assert.Empty(sel.Letters);
        Assert.Null(sel.TemperatureDiskNumber);
    }
}
