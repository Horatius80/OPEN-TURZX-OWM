// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S25 disk.info seam: fixed drives only, model + bus from the S17 volume->disk resolver. Read lazily once, never throws.
// Shortcut (Ponytail): first backing disk wins for spanned volumes; not re-read on hot-plug (static data per seam contract).
public sealed class WindowsDiskVolumes : IDiskVolumes
{
    private sealed record Volume(string Letter, string? Model, DiskBusType Bus, long TotalBytes, int? DiskNumber, string? VolumeSerial) : IDiskVolume;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string root, System.Text.StringBuilder? name, int nameLen,
        out uint serial, out uint maxComp, out uint flags, System.Text.StringBuilder? fs, int fsLen);

    private static string? Serial(string letter)
    {
        try
        {
            return GetVolumeInformationW(letter + ":\\", null, 0, out var s, out _, out _, null, 0) ? s.ToString("X8") : null;
        }
        catch (Exception) { return null; }
    }

    private readonly Lazy<IReadOnlyList<IDiskVolume>> _volumes = new(Read);

    public IReadOnlyList<IDiskVolume> Volumes => _volumes.Value;

    private static IReadOnlyList<IDiskVolume> Read()
    {
        var list = new List<IDiskVolume>();
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (Exception) { return list; }
        foreach (var d in drives)
        {
            try
            {
                if (d.DriveType != DriveType.Fixed) continue;
                var cand = new WindowsDriveCandidate(d);
                string? model = null;
                var bus = DiskBusType.Unknown;
                int? num = null;
                try
                {
                    var disks = cand.ResolveDisks();
                    if (disks.Count > 0)
                    {
                        model = string.IsNullOrWhiteSpace(disks[0].Model) ? null : disks[0].Model;
                        bus = disks[0].Bus;
                        num = disks[0].Number;
                    }
                }
                catch (Exception) { }
                long total = 0;
                try { total = d.TotalSize; } catch (Exception) { }
                list.Add(new Volume(cand.Letter, model, bus, total, num, Serial(cand.Letter)));
            }
            catch (Exception) { }
        }
        return list;
    }
}
