// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenTurzx.Core.Transports;

// S01 sec 0 (rule 3), 0.1, 1.1, 2.1, 3.1, 4.1. GREEN.

public sealed record UsbDeviceEntry(string DevicePath, int Vid, int Pid);
public sealed record SerialPortEntry(string PortName, string PnpDeviceId);
public sealed record HidEntry(string DevicePath, int Vid, int Pid);

// OS seams (WinUSB / WMI serial ports / HID). Real adapters are a gap (see Implementation rulings).
public interface IUsbDeviceEnumerator
{
    IEnumerable<UsbDeviceEntry> Enumerate();
}

public interface ISerialPortEnumerator
{
    IEnumerable<SerialPortEntry> Enumerate();
}

public interface IHidEnumerator
{
    IEnumerable<HidEntry> Enumerate();
}

// Address = OS device path (WCH / 207 / HID) or COM name (Serial).
public sealed record DeviceCandidate(TransportChoice Transport, int Vid, int Pid, string Serial, string Address);

public sealed class DeviceDiscovery
{
    public DeviceDiscovery(IUsbDeviceEnumerator usb, ISerialPortEnumerator serial, IHidEnumerator hid)
    {
        Usb = usb;
        Serial = serial;
        Hid = hid;
    }

    public IUsbDeviceEnumerator Usb { get; }
    public ISerialPortEnumerator Serial { get; }
    public IHidEnumerator Hid { get; }

    // S01 A7: true when the last Scan saw the CA88 companion port (1A86:CA88).
    public bool CompanionPresent { get; private set; }

    private static readonly Regex VidPid = new(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public IReadOnlyList<DeviceCandidate> Scan()
    {
        var list = new List<DeviceCandidate>();
        bool companion = false;
        foreach (var u in Usb.Enumerate())
        {
            var t = UsbIdTable.Resolve(u.Vid, u.Pid);
            if (t == TransportChoice.Wch || t == TransportChoice.Dev207)
                list.Add(new DeviceCandidate(t, u.Vid, u.Pid, UsbIdTable.SerialFromDevicePath(u.DevicePath), u.DevicePath));
        }
        foreach (var s in Serial.Enumerate())
        {
            var m = VidPid.Match(s.PnpDeviceId ?? string.Empty);
            if (!m.Success) continue;
            int vid = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int pid = int.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (vid == 0x1A86 && pid == 0xCA88) companion = true;
            if (UsbIdTable.Resolve(vid, pid) != TransportChoice.Serial) continue;
            list.Add(new DeviceCandidate(TransportChoice.Serial, vid, pid, UsbIdTable.SerialFromInstanceId(s.PnpDeviceId ?? string.Empty), s.PortName));
        }
        foreach (var h in Hid.Enumerate().Where(x => UsbIdTable.Resolve(x.Vid, x.Pid) == TransportChoice.HidModeSwitch))
            list.Add(new DeviceCandidate(TransportChoice.HidModeSwitch, h.Vid, h.Pid, UsbIdTable.SerialFromDevicePath(h.DevicePath), h.DevicePath));

        CompanionPresent = companion;
        var result = list
            .GroupBy(c => (c.Transport, c.Address))
            .Select(g => g.First())
            .OrderBy(c => c.Transport)
            .ThenBy(c => c.Serial, StringComparer.Ordinal)
            .ThenBy(c => c.Address, StringComparer.Ordinal)
            .ToList();
        return new ScanResult(result, companion);
    }
}

// Scan result carrying the companion-present flag so a runtime fed by a plain scan delegate can see it.
public sealed class ScanResult : IReadOnlyList<DeviceCandidate>
{
    private readonly IReadOnlyList<DeviceCandidate> _items;
    public ScanResult(IReadOnlyList<DeviceCandidate> items, bool companionPresent) { _items = items; CompanionPresent = companionPresent; }
    public bool CompanionPresent { get; }
    public int Count => _items.Count;
    public DeviceCandidate this[int index] => _items[index];
    public IEnumerator<DeviceCandidate> GetEnumerator() => _items.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
