// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Frames;

namespace OpenTurzx.Core.Transports;

// S01 sec 3 (HID mode switch).
// Raw-IO seam: one HID device. Report = 64 data bytes; the real seam prefixes report id 0x00 (65 on the API; UNVERIFIED).
// The mode switch is one 8-byte write plus its 0x00-prefixed copy. Reads wait up to the given timeout.
public interface IHidDevice
{
    bool Write(byte[] report);
    byte[]? Read(int length, int timeoutMs);
}

// S01 3.1-3.2 over IHidDevice. Implements IDeviceLink; frame/brightness/rotation/sleep are no-ops.
public sealed class HidModeSwitch : IDeviceLink
{
    private const int ReportSize = 64;
    private const int ReadTimeoutMs = 1000;

    // S36 9.3: ASCII "5f3759df"
    private static readonly byte[] Token = { 0x35, 0x66, 0x33, 0x37, 0x35, 0x39, 0x64, 0x66 };

    private readonly IHidDevice _device;

    public HidModeSwitch(IHidDevice device)
    {
        _device = device;
    }

    public DeviceTransportKind Kind => DeviceTransportKind.Hid;

    public int MinPeriodMs => 1000;

    public bool Open() => true;

    public void Close() { }

    public bool SetBrightness(int percent) => false;

    public bool SetRotation(int degrees) => false;

    public bool PowerOff() => false;

    public bool Wake() => false;

    public bool Send(FrameDecisionKind kind, byte[] payload) => false;

    // S36 9.3: sends 64-byte report-id-0 + 9-byte 0x00-prefixed "5f3759df" to switch back to monitor mode.
    public bool SwitchToMonitorMode()
    {
        var report64 = new byte[ReportSize];
        Array.Copy(Token, report64, Token.Length);
        if (!_device.Write(report64)) return false;
        var report9 = new byte[1 + Token.Length];
        Array.Copy(Token, 0, report9, 1, Token.Length);
        return _device.Write(report9);
    }

    // S01 3.2 query: returns panel name ("5inch", "88inch", "8inch", "46inch", "unknown").
    public string Identify()
    {
        var q = new byte[ReportSize];
        q[0] = 0xAA;
        q[1] = 0x55;
        q[2] = 0x33;
        if (!_device.Write(q)) return "unknown";
        var reply = _device.Read(ReportSize, ReadTimeoutMs);
        if (reply == null) return "88inch";
        if (reply.Length < 4) return "unknown";
        return reply[3] switch
        {
            0x80 => "8inch",
            0x88 => "88inch",
            0x50 => "5inch",
            0x46 => "46inch",
            _ => "unknown",
        };
    }

    // S01 3.1 / 3.3 Hi7: device path contains the device code and its third '#' segment equals the serial.
    public static bool MatchesDevicePath(string devicePath, string deviceCode, string serial) =>
        !string.IsNullOrEmpty(devicePath)
        && devicePath.Contains(deviceCode, StringComparison.OrdinalIgnoreCase)
        && string.Equals(UsbIdTable.SerialFromDevicePath(devicePath), serial, StringComparison.OrdinalIgnoreCase);
}
