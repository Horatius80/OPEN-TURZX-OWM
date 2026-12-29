// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S17 "Drive selection": volume -> disk extents -> storage device descriptor. Handles opened with 0 access (no admin).
// Any failure throws; InternalDrives.Select excludes the drive.
public sealed class WindowsDriveCandidate : IInternalDriveCandidate
{
    private readonly DriveInfo _d;
    public WindowsDriveCandidate(DriveInfo d) { _d = d; Letter = d.Name.Substring(0, 1).ToUpperInvariant(); }
    public string Letter { get; }
    public bool IsReady { get { try { return _d.IsReady; } catch (Exception) { return false; } } }
    public DriveType Type => _d.DriveType;

    public IReadOnlyList<PhysicalDiskInfo> ResolveDisks()
    {
        var list = new List<PhysicalDiskInfo>();
        foreach (int n in VolumeDiskNumbers(Letter)) list.Add(QueryDisk(n));
        return list;
    }

    private const uint IoctlVolumeGetVolumeDiskExtents = 0x00560000;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const uint OpenExisting = 3, ShareRw = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out int ret, IntPtr ov);

    private static SafeFileHandle Open(string path)
    {
        var h = CreateFileW(path, 0, ShareRw, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException("open " + path + " failed: " + Marshal.GetLastWin32Error());
        return h;
    }

    private static List<int> VolumeDiskNumbers(string letter)
    {
        using var h = Open(@"\\.\" + letter + ":");
        var buf = new byte[4096];
        if (!DeviceIoControl(h, IoctlVolumeGetVolumeDiskExtents, Array.Empty<byte>(), 0, buf, buf.Length, out _, IntPtr.Zero))
            throw new IOException("extents failed: " + Marshal.GetLastWin32Error());
        uint count = BitConverter.ToUInt32(buf, 0);
        if (count == 0 || count > 160) throw new IOException("bad extent count");
        var nums = new List<int>();
        for (int i = 0; i < count; i++)
        {
            int n = (int)BitConverter.ToUInt32(buf, 8 + i * 24);
            if (!nums.Contains(n)) nums.Add(n);
        }
        return nums;
    }

    private static PhysicalDiskInfo QueryDisk(int number)
    {
        using var h = Open(@"\\.\PhysicalDrive" + number);
        var query = new byte[12]; // PropertyId 0 = StorageDeviceProperty, QueryType 0 = PropertyStandardQuery
        var buf = new byte[1024];
        if (!DeviceIoControl(h, IoctlStorageQueryProperty, query, query.Length, buf, buf.Length, out int ret, IntPtr.Zero) || ret < 32)
            throw new IOException("storage query failed: " + Marshal.GetLastWin32Error());
        bool removable = buf[10] != 0;
        uint prodOff = BitConverter.ToUInt32(buf, 16);
        uint bus = BitConverter.ToUInt32(buf, 28);
        string model = "";
        if (prodOff > 0 && prodOff < ret)
        {
            int end = Array.IndexOf(buf, (byte)0, (int)prodOff);
            if (end < 0 || end > ret) end = ret;
            model = System.Text.Encoding.ASCII.GetString(buf, (int)prodOff, end - (int)prodOff).Trim();
        }
        var type = MapBus(bus);
        return new PhysicalDiskInfo(number, type, removable, type is DiskBusType.Virtual or DiskBusType.FileBackedVirtual, model);
    }

    // STORAGE_BUS_TYPE
    internal static DiskBusType MapBus(uint b) => b switch
    {
        1 => DiskBusType.Scsi, 2 => DiskBusType.Ata, 3 => DiskBusType.Ata, 4 => DiskBusType.Ieee1394,
        6 => DiskBusType.FibreChannel, 7 => DiskBusType.Usb, 8 => DiskBusType.Raid, 9 => DiskBusType.Iscsi,
        0xA => DiskBusType.Sas, 0xB => DiskBusType.Sata, 0xC => DiskBusType.Sd, 0xD => DiskBusType.Mmc,
        0xE => DiskBusType.Virtual, 0xF => DiskBusType.FileBackedVirtual, 0x10 => DiskBusType.Spaces,
        0x11 => DiskBusType.NVMe, 0 => DiskBusType.Unknown, _ => DiskBusType.Other,
    };
}

// The one drive list shared by the DRVLOAD data source and the Info ring bindings (30 s refresh, 4 ring slots).
public static class WindowsInternalDrives
{
    public const int RingSlots = 4;
    private sealed class Clock : ITimeSource { public long MonotonicMs => Environment.TickCount64; }
    private static readonly object Gate = new();
    private static readonly InternalDriveList List = new(ReadCandidates, new Clock(), OsLetter(), RingSlots);

    private static string OsLetter()
    {
        try { return Path.GetPathRoot(Environment.SystemDirectory)!.Substring(0, 1).ToUpperInvariant(); }
        catch (Exception) { return "C"; }
    }

    private static IEnumerable<IInternalDriveCandidate> ReadCandidates()
    {
        var l = new List<IInternalDriveCandidate>();
        try { foreach (var d in DriveInfo.GetDrives()) l.Add(new WindowsDriveCandidate(d)); }
        catch (Exception) { }
        return l;
    }

    public static InternalDriveSelection Current()
    {
        lock (Gate) { return List.Current(); }
    }

    public static IReadOnlyList<string> Letters() => Current().Letters;
}
