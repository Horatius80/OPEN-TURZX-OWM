// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S06 CEO ruling DT1: disk.temp from IOCTL_STORAGE_QUERY_PROPERTY / StorageDeviceTemperatureProperty on
// \.\PhysicalDriveN, opened with access 0 (no admin needed for a query-only handle). Never throws.
public static partial class StorageTemperature
{
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageDeviceTemperatureProperty = 52;
    private const int HeaderSize = 24;     // STORAGE_TEMPERATURE_DATA_DESCRIPTOR up to TemperatureInfo[]
    private const int InfoSize = 16;       // STORAGE_TEMPERATURE_INFO
    private const string DevicePrefix = "\\\\.\\PhysicalDrive";
    private const double MinC = -20, MaxC = 150;

    // PDH PhysicalDisk instance "0 C:" -> 0. "_Total" / garbage -> null.
    public static int? DiskNumberFromInstance(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        int end = 0;
        while (end < name.Length && name[end] >= '0' && name[end] <= '9') end++;
        if (end == 0 || (end < name.Length && name[end] != ' ')) return null;
        return int.TryParse(name.AsSpan(0, end), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;
    }

    // First TemperatureInfo entry in degC; invalid / sentinel / out of range -> null.
    public static double? ParseDescriptor(ReadOnlySpan<byte> b)
    {
        if (b.Length < HeaderSize + InfoSize) return null;
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(b);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(4));
        if (version < HeaderSize + InfoSize || size < HeaderSize + InfoSize) return null;
        if (BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(12)) == 0) return null;
        short t = BinaryPrimitives.ReadInt16LittleEndian(b.Slice(HeaderSize + 2));
        if (t == short.MinValue || t < MinC || t > MaxC) return null;
        return t;
    }

    public static double? Query(int diskNumber)
    {
        try
        {
            if (diskNumber < 0) return null;
            using SafeFileHandle h = StorageNative.CreateFileW(DevicePrefix + diskNumber.ToString(CultureInfo.InvariantCulture),
                0, 3 /* share read|write */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
            if (h.IsInvalid) return null;
            Span<byte> query = stackalloc byte[12];
            query.Clear();
            BinaryPrimitives.WriteInt32LittleEndian(query, StorageDeviceTemperatureProperty); // PropertyId; QueryType 0 = standard
            var output = new byte[HeaderSize + InfoSize * 4];
            unsafe
            {
                fixed (byte* pi = query)
                fixed (byte* po = output)
                {
                    if (!StorageNative.DeviceIoControl(h, IoctlStorageQueryProperty, (IntPtr)pi, (uint)query.Length,
                        (IntPtr)po, (uint)output.Length, out uint got, IntPtr.Zero)) return null;
                    return ParseDescriptor(new ReadOnlySpan<byte>(output, 0, (int)Math.Min(got, (uint)output.Length)));
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("StorageTemperature.Query: " + ex.GetType().Name);
            return null;
        }
    }
}

internal static partial class StorageNative
{
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint returned, IntPtr overlapped);
}

// Per-disk cache; entries (including null) live 5000 ms (the key interval). Query exceptions -> null.
public sealed class StorageTemperatureCache
{
    public const long TtlMs = 5000;
    private readonly Func<int, double?> _query;
    private readonly Func<long> _nowMs;
    private readonly Dictionary<int, (long At, double? Value)> _cache = new();
    private readonly object _lock = new();

    public StorageTemperatureCache(Func<int, double?> query, Func<long> nowMs) { _query = query; _nowMs = nowMs; }

    public double? Get(int diskNumber)
    {
        lock (_lock)
        {
            long now = _nowMs();
            if (_cache.TryGetValue(diskNumber, out var e) && now - e.At < TtlMs) return e.Value;
            double? v;
            try { v = _query(diskNumber); } catch { v = null; }
            _cache[diskNumber] = (now, v);
            return v;
        }
    }
}
