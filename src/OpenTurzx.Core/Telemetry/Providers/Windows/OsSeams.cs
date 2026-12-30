// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S06 sec 2.2, 2.4, 3.2 real OS adapters for the seams in OsDataSeams.cs (P-NET, registry).
// All members are no-throw. Windows-only APIs (GlobalMemoryStatusEx, DriveInfo, NetworkInterface, Registry).

// cpu.model source (S06 3.2 fallback order: registry processor name). Raw string as stored, untrimmed.
public interface IProcessorName
{
    string? Read();
}

// P-NET physical memory: GlobalMemoryStatusEx. MB = bytes / 1048576.
public sealed partial class WindowsRamInfo : IRamInfo
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GlobalMemoryStatusEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [LibraryImport("kernel32.dll", EntryPoint = "GetPhysicallyInstalledSystemMemory", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    private static bool TryGet(out MemoryStatusEx m)
    {
        m = default;
        try
        {
            m.dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>();
            return GlobalMemoryStatusEx(ref m);
        }
        catch { return false; }
    }

    public long TotalMb => TryGet(out MemoryStatusEx m) ? (long)(m.ullTotalPhys / 1048576UL) : 0;
    public long AvailableMb => TryGet(out MemoryStatusEx m) ? (long)(m.ullAvailPhys / 1048576UL) : 0;

    public long InstalledMb
    {
        get
        {
            try { return GetPhysicallyInstalledSystemMemory(out ulong kb) ? (long)(kb / 1024UL) : 0; }
            catch { return 0; }
        }
    }
}

// P-NET DriveInfo: ready internal drives only (shared InternalDriveList), letter without colon.
public sealed class WindowsDriveSource : IDriveSource
{
    private sealed record Drive(string Letter, bool IsReady, double TotalBytes, double FreeBytes) : IDriveInfo;

    public IReadOnlyList<IDriveInfo> GetDrives()
    {
        var list = new List<IDriveInfo>();
        try
        {
            var allowed = WindowsInternalDrives.Letters();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    string name = d.Name;
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!allowed.Contains(name.Substring(0, 1).ToUpperInvariant())) continue;
                    list.Add(new Drive(name.Substring(0, 1), true, d.TotalSize, d.AvailableFreeSpace));
                }
                catch { }
            }
        }
        catch { }
        return list;
    }
}

// P-NET NetworkInterface + GetIPv4Statistics: cumulative byte counters per interface.
// Cached for 250 ms under a lock so concurrent per-adapter net.up/net.down reads share one OS enumeration.
public sealed class WindowsNetInterfaces : INetInterfaces
{
    private const long CacheMs = 250;
    private sealed record Nic(string Name, bool IsUp, bool IsLoopback, bool IsTunnel, long BytesSent, long BytesReceived) : INetInterface;

    private readonly object _lock = new();
    private IReadOnlyList<INetInterface>? _cache;
    private long _cacheAtMs = long.MinValue;

    public IReadOnlyList<INetInterface> Interfaces
    {
        get
        {
            lock (_lock)
            {
                long now = Environment.TickCount64;
                if (_cache is not null && now - _cacheAtMs < CacheMs) return _cache;
                var list = new List<INetInterface>();
                try
                {
                    foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        try
                        {
                            if (!n.Supports(NetworkInterfaceComponent.IPv4)) continue;
                            IPv4InterfaceStatistics st = n.GetIPv4Statistics();
                            list.Add(new Nic(n.Name, n.OperationalStatus == OperationalStatus.Up,
                                n.NetworkInterfaceType == NetworkInterfaceType.Loopback,
                                n.NetworkInterfaceType == NetworkInterfaceType.Tunnel,
                                Math.Max(0, st.BytesSent), Math.Max(0, st.BytesReceived)));
                        }
                        catch { }
                    }
                }
                catch { }
                _cache = list;
                _cacheAtMs = now;
                return list;
            }
        }
    }
}

// P-REG-CPU: HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0 ProcessorNameString.
public sealed class RegistryProcessorName : IProcessorName
{
    public string? Read()
    {
        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return k?.GetValue("ProcessorNameString") as string;
        }
        catch { return null; }
    }
}

// Local wall-clock (S06 2.5).
public sealed class SystemLocalClock : ILocalClock
{
    public DateTime Now => DateTime.Now;
}
