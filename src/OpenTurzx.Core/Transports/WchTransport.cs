// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using OpenTurzx.Core.Frames;

namespace OpenTurzx.Core.Transports;

// S01 sec 1 (WCH).

public sealed record WchHandshake(bool Valid, string Version, int PanelId);

// Pure protocol layer: packet build/parse, DES (key S01 1.3), data packet split.
public static class WchProtocol
{
    private static readonly byte[] Key = { 0x41, 0x5F, 0xD9, 0xFA, 0x13, 0x42, 0x58, 0xB7 };

    private static byte[] Des(byte[] block, bool encrypt)
    {
        using var des = DES.Create();
        des.Key = Key;
        des.Mode = CipherMode.ECB;
        des.Padding = PaddingMode.None;
        using var t = encrypt ? des.CreateEncryptor() : des.CreateDecryptor();
        return t.TransformFinalBlock(block, 0, block.Length);
    }

    // S01 1.3: 32-byte command packet; bytes 2..9 = DES-ECB(opcode, arg, 0 x6).
    public static byte[] BuildCommand(byte opcode, byte arg)
    {
        var block = new byte[8];
        block[0] = opcode;
        block[1] = arg;
        var pkt = new byte[32];
        pkt[0] = 0xAA;
        pkt[1] = 0x55;
        Array.Copy(Des(block, true), 0, pkt, 2, 8);
        pkt[10] = 0x01;
        pkt[31] = 0xBB;
        return pkt;
    }

    // S01 1.4: returns the 32-byte reply with bytes 2..9 DES-ECB decrypted.
    public static byte[] DecryptReply(byte[] reply)
    {
        var r = (byte[])reply.Clone();
        if (r.Length < 10) return r;
        Array.Copy(Des(r[2..10], false), 0, r, 2, 8);
        return r;
    }

    // S01 1.5 / 1.6: valid when decrypted [2]==0x41; version "[3].[4]"; panel id [5].
    public static WchHandshake ParseHandshake(byte[] reply)
    {
        if (reply == null || reply.Length < 10) return new WchHandshake(false, string.Empty, 0);
        var d = DecryptReply(reply);
        return d[2] == 0x41
            ? new WchHandshake(true, $"{d[3]}.{d[4]}", d[5])
            : new WchHandshake(false, string.Empty, 0);
    }

    // S01 1.7: 480-byte payload chunks, 512-byte packets, chunk index BE from 1.
    public static IReadOnlyList<byte[]> BuildDataPackets(byte[] payload)
    {
        var list = new List<byte[]>();
        for (int off = 0, idx = 1; off < payload.Length; off += 480, idx++)
        {
            var p = new byte[512];
            p[0] = 0xAA;
            p[1] = 0x55;
            p[10] = 0x02;
            p[11] = (byte)(idx >> 8);
            p[12] = (byte)idx;
            p[31] = 0xBB;
            Array.Copy(payload, off, p, 32, Math.Min(480, payload.Length - off));
            list.Add(p);
        }
        return list;
    }

    // S01 0.9 / 1.5 panel names. Unknown id returns a generic non-empty name, never throws.
    public static string DescribePanel(int panelId) => panelId switch
    {
        4 => "3.38\" rectangular",
        5 => "2.8\" rectangular",
        6 => "2.8\" square",
        8 => "2.4\" rectangular",
        _ => $"Unknown WCH panel (id {panelId})",
    };
}

// S01 1.6-1.8 over IBulkDevice + IDelay. Implements the shared IDeviceLink contract (S02 FramePipelineState.cs).
public sealed class WchTransport : IDeviceLink, IVideoStopLink
{
    private const int WriteTimeout = 2000, ReadTimeout = 100, ReadSize = 32, UsbWrite = 4096;
    private readonly IBulkDevice _device;
    private readonly IDelay _delay;
    private readonly FrameDeviceSettings _settings;
    private int _brightness = 100; // UNVERIFIED default until the pipeline passes one via SetBrightness
    private bool _open;

    public WchTransport(IBulkDevice device, IDelay delay, FrameDeviceSettings settings)
    {
        _device = device;
        _delay = delay;
        _settings = settings;
        Identity = new WchHandshake(false, string.Empty, 0);
    }

    public WchHandshake Identity { get; private set; }

    public DeviceTransportKind Kind => DeviceTransportKind.Wch;

    public int MinPeriodMs => 1000;

    // S01 1.2 budget: 2 attempts 250 apart, then up to 5 retries 300 apart (7 total).
    public bool Open()
    {
        for (int attempt = 0; attempt < 7; attempt++)
        {
            var ep = _device.Open() ? _device.Endpoint : null;
            if (ep != null)
            {
                ep.Write(WchProtocol.BuildCommand(0x40, 0), WriteTimeout);
                var hs = WchProtocol.ParseHandshake(ep.Read(ReadSize, ReadTimeout));
                if (hs.Valid)
                {
                    Identity = hs;
                    _open = true;
                    // S01 1.6 step 4: frame loop start = 0x58 + wait 200 (no reply read), then brightness.
                    ep.Write(WchProtocol.BuildCommand(0x58, 0), WriteTimeout);
                    _delay.Sleep(200);
                    Command(0x54, ToWire(_brightness));
                    return true;
                }
                _delay.Sleep(200);
                _device.Close();
            }
            else if (attempt < 6)
            {
                _delay.Sleep(attempt < 2 ? 250 : 300);
            }
        }
        _open = false;
        return false;
    }

    public void Close()
    {
        _open = false;
        _device.Close();
    }

    private bool Command(byte op, byte arg)
    {
        var ep = _device.Endpoint;
        if (ep == null) return false;
        bool ok = ep.Write(WchProtocol.BuildCommand(op, arg), WriteTimeout);
        ep.Read(ReadSize, ReadTimeout);
        return ok;
    }

    // T922: percent sent as wire byte 0-255 (same rule as SerialTransport).
    private static byte ToWire(int percent) => (byte)Math.Round(Math.Clamp(percent, 0, 100) * 255 / 100.0, MidpointRounding.AwayFromZero);

    public bool SetBrightness(int percent)
    {
        _brightness = Math.Clamp(percent, 0, 100);
        return Command(0x54, ToWire(_brightness));
    }

    // UNVERIFIED: value mapping; degrees / 90 (0..3).
    public bool SetRotation(int degrees) => Command(0x56, (byte)(((degrees / 90) % 4 + 4) % 4));

    // S01 1.8: "off" = brightness 0; skipped when sleep mode is on (0.10).
    public bool PowerOff() => !_settings.SleepMode && Command(0x54, 0);

    public bool Wake() => false;

    // Op 0x38 arg 0 (UNVERIFIED by USB capture); reply ignored. Sent by DeviceRuntime on connect and release (IVideoStopLink).
    public bool StopVideo() => Command(0x38, 0);

    public bool Send(FrameDecisionKind kind, byte[] payload)
    {
        if (kind == FrameDecisionKind.Nothing) return true;
        var ep = _device.Endpoint;
        if (!_open || ep == null) return false;
        var stream = BuildStream(payload);
        if (!WriteAll(ep, stream))
        {
            _device.Close();
            if (!_device.Open() || _device.Endpoint == null) return false;
            ep = _device.Endpoint;
            if (!WriteAll(ep, stream)) return false;
        }
        var reply = ep.Read(ReadSize, ReadTimeout);
        if (reply.Length >= 10 && WchProtocol.DecryptReply(reply)[2] == 0x60)
        {
            ep.Write(WchProtocol.BuildCommand(0x58, 0), WriteTimeout);
            _delay.Sleep(300);
        }
        return true;
    }

    private static byte[] BuildStream(byte[] payload)
    {
        var pk = WchProtocol.BuildDataPackets(payload);
        int total = (pk.Count * 512 + UsbWrite - 1) / UsbWrite * UsbWrite;
        var s = new byte[total];
        for (int i = 0; i < pk.Count; i++) Array.Copy(pk[i], 0, s, i * 512, 512);
        return s;
    }

    private static bool WriteAll(IBulkEndpoint ep, byte[] stream)
    {
        for (int off = 0; off < stream.Length; off += UsbWrite)
            if (!ep.Write(stream[off..(off + UsbWrite)], WriteTimeout)) return false;
        return true;
    }
}
