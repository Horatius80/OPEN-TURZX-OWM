// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OpenTurzx.Core.Transports.Windows;

// S01 sec 0.1, 1.1, 2.1, 3.1, 4.1: read-only SetupAPI enumeration. Never opens device handles.

[SupportedOSPlatform("windows")]
internal sealed class SafeDevInfoSet : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeDevInfoSet() : base(true) { }
    protected override bool ReleaseHandle() => SetupApi.SetupDiDestroyDeviceInfoList(handle);
}

[SupportedOSPlatform("windows")]
internal static partial class SetupApi
{
    public const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    public const uint DICS_FLAG_GLOBAL = 1, DIREG_DEV = 1;
    public const int KEY_READ = 0x20019;

    public static readonly Guid UsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    public static readonly Guid ComPort = new("86E0D1E0-8089-11D0-9CE4-08003E301F73");

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize; public Guid InterfaceClassGuid; public uint Flags; public nint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA
    {
        public uint cbSize; public Guid ClassGuid; public uint DevInst; public nint Reserved;
    }

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", SetLastError = true)]
    public static partial SafeDevInfoSet SetupDiGetClassDevs(in Guid classGuid, nint enumerator, nint hwndParent, uint flags);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiDestroyDeviceInfoList(nint set);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiEnumDeviceInterfaces(SafeDevInfoSet set, nint devInfo, in Guid classGuid, uint index, ref SP_DEVICE_INTERFACE_DATA data);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiGetDeviceInterfaceDetail(SafeDevInfoSet set, in SP_DEVICE_INTERFACE_DATA data, nint detail, uint size, out uint required, ref SP_DEVINFO_DATA devInfo);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInstanceIdW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiGetDeviceInstanceId(SafeDevInfoSet set, in SP_DEVINFO_DATA devInfo, nint buffer, uint size, out uint required);

    // SPDRP_LOCATION_PATHS = 0x23 (REG_MULTI_SZ).
    public const uint SPDRP_LOCATION_PATHS = 0x23;

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetupDiGetDeviceRegistryProperty(SafeDevInfoSet set, in SP_DEVINFO_DATA devInfo, uint property, out uint regType, nint buffer, uint size, out uint required);

    [LibraryImport("setupapi.dll", SetLastError = true)]
    public static partial nint SetupDiOpenDevRegKey(SafeDevInfoSet set, in SP_DEVINFO_DATA devInfo, uint scope, uint hwProfile, uint keyType, int samDesired);

    [LibraryImport("hid.dll")]
    public static partial void HidD_GetHidGuid(out Guid guid);

    private static readonly Regex VidPid = new(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TryParseVidPid(string? s, out int vid, out int pid)
    {
        vid = pid = -1;
        if (string.IsNullOrEmpty(s)) return false;
        var m = VidPid.Match(s);
        if (!m.Success) return false;
        vid = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        pid = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return true;
    }

    // Enumerates present interfaces of a class; callback gets (set, path, devInfo). Errors stop quietly.
    public static void ForEachInterface(Guid cls, Action<SafeDevInfoSet, string, SP_DEVINFO_DATA> onItem)
    {
        try
        {
            using var set = SetupDiGetClassDevs(in cls, 0, 0, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set.IsInvalid) return;
            for (uint i = 0; ; i++)
            {
                var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(set, 0, in cls, i, ref ifd)) break;
                var did = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                SetupDiGetDeviceInterfaceDetail(set, in ifd, 0, 0, out uint need, ref did);
                if (need < 8 || need > 4096) continue;
                nint buf = Marshal.AllocHGlobal((int)need);
                try
                {
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 on x64, 6 on x86.
                    Marshal.WriteInt32(buf, nint.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, in ifd, buf, need, out _, ref did)) continue;
                    string? path = Marshal.PtrToStringUni(buf + 4);
                    if (!string.IsNullOrEmpty(path)) onItem(set, path, did);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        catch (Exception) { /* errors -> partial/empty list, never throw */ }
    }
}

[SupportedOSPlatform("windows")]
public sealed class UsbDeviceEnumerator : IUsbDeviceEnumerator
{
    public IEnumerable<UsbDeviceEntry> Enumerate()
    {
        var list = new List<UsbDeviceEntry>();
        SetupApi.ForEachInterface(SetupApi.UsbDevice, (_, path, _) =>
        {
            if (SetupApi.TryParseVidPid(path, out int v, out int p)) list.Add(new UsbDeviceEntry(path, v, p));
        });
        return list;
    }
}

[SupportedOSPlatform("windows")]
public sealed class HidEnumerator : IHidEnumerator
{
    public IEnumerable<HidEntry> Enumerate()
    {
        var list = new List<HidEntry>();
        try
        {
            SetupApi.HidD_GetHidGuid(out Guid g);
            SetupApi.ForEachInterface(g, (_, path, _) =>
            {
                if (SetupApi.TryParseVidPid(path, out int v, out int p)) list.Add(new HidEntry(path, v, p));
            });
        }
        catch (Exception) { /* empty list */ }
        return list;
    }
}

// S01 2.9 A5: COM ports with their USB location path (companion grouping). Includes 1A86:CA88 ports.
[SupportedOSPlatform("windows")]
public sealed class SerialLocationEnumerator
{
    public IReadOnlyList<SerialLocatedPort> Enumerate()
    {
        var list = new List<SerialLocatedPort>();
        SetupApi.ForEachInterface(SetupApi.ComPort, (set, _, did) =>
        {
            string? port = null;
            nint h = SetupApi.SetupDiOpenDevRegKey(set, in did, SetupApi.DICS_FLAG_GLOBAL, 0, SetupApi.DIREG_DEV, SetupApi.KEY_READ);
            if (h != 0 && h != -1)
            {
                using var key = RegistryKey.FromHandle(new SafeRegistryHandle(h, true));
                port = key.GetValue("PortName") as string;
            }
            if (string.IsNullOrEmpty(port)) return;
            nint buf = Marshal.AllocHGlobal(1024 * sizeof(char));
            try
            {
                if (SetupApi.SetupDiGetDeviceRegistryProperty(set, in did, SetupApi.SPDRP_LOCATION_PATHS, out uint regType, buf, 1024 * sizeof(char), out uint needed))
                {
                    string? path = Marshal.PtrToStringUni(buf); // first string of the multi-sz
                    if (!string.IsNullOrEmpty(path)) list.Add(new SerialLocatedPort(port, path));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        });
        return list;
    }
}

[SupportedOSPlatform("windows")]
public sealed class SerialPortEnumerator : ISerialPortEnumerator
{
    public IEnumerable<SerialPortEntry> Enumerate()
    {
        var list = new List<SerialPortEntry>();
        SetupApi.ForEachInterface(SetupApi.ComPort, (set, _, did) =>
        {
            string? port = ReadPortName(set, did);
            string? id = ReadInstanceId(set, did);
            if (!string.IsNullOrEmpty(port) && id is not null) list.Add(new SerialPortEntry(port, id));
        });
        return list;
    }

    private static string? ReadPortName(SafeDevInfoSet set, SetupApi.SP_DEVINFO_DATA did)
    {
        nint h = SetupApi.SetupDiOpenDevRegKey(set, in did, SetupApi.DICS_FLAG_GLOBAL, 0, SetupApi.DIREG_DEV, SetupApi.KEY_READ);
        if (h == 0 || h == -1) return null;
        using var key = RegistryKey.FromHandle(new SafeRegistryHandle(h, true));
        return key.GetValue("PortName") as string;
    }

    private static string? ReadInstanceId(SafeDevInfoSet set, SetupApi.SP_DEVINFO_DATA did)
    {
        nint buf = Marshal.AllocHGlobal(512 * sizeof(char));
        try
        {
            return SetupApi.SetupDiGetDeviceInstanceId(set, in did, buf, 512, out uint n) && n > 1
                ? Marshal.PtrToStringUni(buf) : null;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
