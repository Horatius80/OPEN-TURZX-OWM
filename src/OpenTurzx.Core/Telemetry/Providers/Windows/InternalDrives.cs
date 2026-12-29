// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

public enum DiskBusType
{
    Unknown, Sata, Ata, NVMe, Sas, Scsi, Raid, Usb, Sd, Mmc, Ieee1394,
    FileBackedVirtual, Virtual, Spaces, Iscsi, FibreChannel, Other
}

public sealed record PhysicalDiskInfo(int Number, DiskBusType Bus, bool Removable, bool Virtual, string Model);

public interface IInternalDriveCandidate
{
    string Letter { get; }
    bool IsReady { get; }
    DriveType Type { get; }
    IReadOnlyList<PhysicalDiskInfo> ResolveDisks();
}

public sealed record InternalDriveSelection(IReadOnlyList<string> Letters, int? TemperatureDiskNumber);

// S17 "Drive selection (internal disks only)".
public static class InternalDrives
{
    public static InternalDriveSelection Select(IEnumerable<IInternalDriveCandidate> drives, string osLetter, int slots)
    {
        var accepted = new List<(string Letter, IReadOnlyList<PhysicalDiskInfo> Disks)>();
        foreach (var d in drives)
        {
            var disks = Resolve(d);
            if (disks != null) accepted.Add((d.Letter, disks));
        }
        accepted.Sort((a, b) => string.Compare(a.Letter, b.Letter, StringComparison.OrdinalIgnoreCase));

        var os = accepted.FirstOrDefault(a => string.Equals(a.Letter, osLetter, StringComparison.OrdinalIgnoreCase));
        int? temp = os.Disks != null ? os.Disks[0].Number
            : accepted.Count > 0 ? accepted[0].Disks[0].Number : null;

        return new InternalDriveSelection(accepted.Take(Math.Max(0, slots)).Select(a => a.Letter).ToArray(), temp);
    }

    // Null = excluded (not ready, not Fixed, lookup failed/empty, or any disk not internal).
    private static IReadOnlyList<PhysicalDiskInfo>? Resolve(IInternalDriveCandidate d)
    {
        if (!d.IsReady || d.Type != DriveType.Fixed) return null;
        IReadOnlyList<PhysicalDiskInfo> disks;
        try { disks = d.ResolveDisks(); }
        catch (Exception) { return null; }
        return disks != null && disks.Count > 0 && disks.All(IsInternal) ? disks : null;
    }

    private static bool IsInternal(PhysicalDiskInfo p) =>
        p.Bus is DiskBusType.Sata or DiskBusType.Ata or DiskBusType.NVMe or DiskBusType.Sas or DiskBusType.Scsi or DiskBusType.Raid
        && !p.Removable && !p.Virtual
        && p.Model.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) < 0
        && p.Model.IndexOf("RAM disk", StringComparison.OrdinalIgnoreCase) < 0;
}

// Caches Select() and re-reads the drive list every 30 s (S17 row 12).
public sealed class InternalDriveList
{
    private const long RefreshMs = 30_000;
    private readonly Func<IEnumerable<IInternalDriveCandidate>> _read;
    private readonly ITimeSource _time;
    private readonly string _osLetter;
    private readonly int _slots;
    private InternalDriveSelection? _cached;
    private long _readAt;

    public InternalDriveList(Func<IEnumerable<IInternalDriveCandidate>> read, ITimeSource time, string osLetter, int slots)
    {
        _read = read; _time = time; _osLetter = osLetter; _slots = slots;
    }

    public InternalDriveSelection Current()
    {
        var now = _time.MonotonicMs;
        if (_cached == null || now - _readAt >= RefreshMs)
        {
            _cached = InternalDrives.Select(_read(), _osLetter, _slots);
            _readAt = now;
        }
        return _cached;
    }
}
