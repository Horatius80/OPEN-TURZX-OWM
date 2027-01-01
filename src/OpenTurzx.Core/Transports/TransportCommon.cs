// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Transports;

// Values shared by the serial and WCH transports, discovery and enumeration.
internal static class TransportValues
{
    private static readonly System.Text.RegularExpressions.Regex VidPid = new(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static bool TryParseVidPid(string? s, out int vid, out int pid)
    {
        vid = pid = -1;
        if (string.IsNullOrEmpty(s)) return false;
        var m = VidPid.Match(s);
        if (!m.Success) return false;
        vid = int.Parse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        pid = int.Parse(m.Groups[2].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    // T921/T922: percent 0-100 becomes the wire byte 0-255.
    public static byte ToWire(int percent)
        => (byte)System.Math.Round(System.Math.Clamp(percent, 0, 100) * 255 / 100.0, System.MidpointRounding.AwayFromZero);

    // UNVERIFIED: value mapping; degrees / 90 (0..3).
    public static byte QuarterTurns(int degrees) => (byte)(((degrees / 90) % 4 + 4) % 4);
}

// S01 sec 0 (common contract), 0.1 (USB ID table), 1.1 (serial = third '#' segment of device path).
// Raw-IO seams for the pure protocol layer.

public enum TransportChoice { Dev207, Wch, Serial, HidModeSwitch, Companion }

// Raw IO seam: one bulk endpoint. Timeouts in ms. Read returns bytes read (empty on timeout).
public interface IBulkEndpoint
{
    bool Write(byte[] data, int timeoutMs);
    byte[] Read(int length, int timeoutMs);
}

// Raw IO seam: OS handle that owns the endpoint. Close then Open = reopen (S01 1.2, 1.6).
public interface IBulkDevice
{
    bool Open();
    void Close();
    IBulkEndpoint? Endpoint { get; }
}

// Delay seam (S01 waits 200 / 300 ms). Fake records the call instead of sleeping.
public interface IDelay
{
    void Sleep(int ms);
}

public static class UsbIdTable
{
    private static readonly HashSet<int> Dev207Pids = new()
    {
        0x0088, 0x0080, 0x0050, 0x0046, 0x0123, 0x0005, 0x0016, 0xA065, 0xB065, 0x0035,
        0x0021, 0x0092, 0xA062, 0xB062, 0x0068, 0xA068, 0x0040, 0x0028, 0x0288, 0x0034,
    };

    private static readonly HashSet<int> DesktopCapable207Pids = new() { 0x0088, 0x0080, 0x0050, 0x0046, 0x0123 };

    private static readonly HashSet<int> WchPids = new() { 0x0E61, 0x0E6D, 0x0E64, 0x0E5E };

    public static bool IsDesktopCapable(int vid, int pid) =>
        vid == 0x1CBE && DesktopCapable207Pids.Contains(pid);

    // S01 0.1: VID+PID pair lookup. Unknown pairs fall back to Serial.
    public static TransportChoice Resolve(int vid, int pid)
    {
        if (vid == 0x1CBE && Dev207Pids.Contains(pid)) return TransportChoice.Dev207;
        if (vid == 0x43A8 && WchPids.Contains(pid)) return TransportChoice.Wch;
        if (vid == 0x1A86 && pid == 0xAD11) return TransportChoice.HidModeSwitch;
        if (vid == 0x1A86 && pid == 0xCA88) return TransportChoice.Companion;
        return TransportChoice.Serial;
    }

    // S01 1.1: serial = third '#'-separated segment of the OS device path.
    public static string SerialFromDevicePath(string devicePath)
    {
        var parts = (devicePath ?? string.Empty).Split('#');
        return parts.Length > 2 ? parts[2] : string.Empty;
    }

    // S01 SID1: serial = third '\' segment of a PnP instance id.
    public static string SerialFromInstanceId(string pnpId)
    {
        var parts = (pnpId ?? string.Empty).Split('\\');
        return parts.Length > 2 ? parts[2] : string.Empty;
    }
}
