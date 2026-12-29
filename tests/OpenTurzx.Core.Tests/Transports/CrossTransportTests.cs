// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 6 (X1, X4, X5) and sec 0 items 4, 5, 7, 10 (IDeviceLink domain, shared by all transports).
// One fake wire per harness: every write is recorded, every read returns zero bytes. No hardware.
// RED: TransportFactory.Select is signature-only (NotImplementedException). Other tests use existing transports.
public class CrossTransportTests
{
    private static readonly int[] Dev207Pids =
    {
        0x0088, 0x0080, 0x0050, 0x0046, 0x0123, 0x0005, 0x0016, 0xA065, 0xB065, 0x0035,
        0x0021, 0x0092, 0xA062, 0xB062, 0x0068, 0xA068, 0x0040, 0x0028, 0x0288, 0x0034,
    };

    private static readonly int[] WchPids = { 0x0E61, 0x0E6D, 0x0E64, 0x0E5E };

    private const byte BrightnessMinus5 = 0xFB; // -5 as a byte

    private sealed class FakeWire
    {
        public List<byte[]> Writes { get; } = new();

        public bool WriteOk { get; set; } = true;

        public bool Write(byte[] data)
        {
            Writes.Add(data);
            return WriteOk;
        }

        public byte[] Read(int length) => new byte[length];
    }

    // Shared harness: one wire, one close counter, one link under test.
    private sealed class Harness
    {
        public Harness(string kind, bool openOk = true, bool sleepMode = false)
        {
            Wire = new FakeWire();
            var settings = new FrameDeviceSettings(SleepMode: sleepMode);
            var delay = new NoDelay();
            switch (kind)
            {
                case "Wch":
                    Link = new WchTransport(new FakeBulkDevice(this, openOk), delay, settings);
                    break;
                case "Dev207":
                    Link = new Transport207(new FakeBulkDevice(this, openOk), delay, new FakeJpeg(), new FakePng(),
                        0x0088, settings, new FixedClock());
                    break;
                case "Serial":
                    Link = new SerialTransport(new FakePort(this, openOk), new FakePort(this, true), delay,
                        new FakeRestarter(), settings);
                    break;
                case "Hid":
                    Link = new HidModeSwitch(new FakeHid(this));
                    break;
                default:
                    throw new ArgumentException(kind);
            }
        }

        public FakeWire Wire { get; }

        public IDeviceLink Link { get; }

        public int Closes { get; set; }
    }

    private sealed class FakeBulkDevice : IBulkDevice
    {
        private readonly Harness _h;

        public FakeBulkDevice(Harness h, bool openOk)
        {
            _h = h;
            OpenOk = openOk;
        }

        public bool OpenOk { get; }

        public bool Open() => OpenOk;

        public void Close() => _h.Closes++;

        public IBulkEndpoint? Endpoint => new Endpoint(_h.Wire);
    }

    private sealed class Endpoint : IBulkEndpoint
    {
        private readonly FakeWire _wire;

        public Endpoint(FakeWire wire) => _wire = wire;

        public bool Write(byte[] data, int timeoutMs) => _wire.Write(data);

        public byte[] Read(int length, int timeoutMs) => _wire.Read(length);
    }

    private sealed class FakePort : ISerialPort
    {
        private readonly Harness _h;
        private readonly bool _openOk;

        public FakePort(Harness h, bool openOk)
        {
            _h = h;
            _openOk = openOk;
        }

        public bool Open(SerialPortSettings settings) => _openOk;

        public void Close() => _h.Closes++;

        public bool Write(byte[] data, int timeoutMs) => _h.Wire.Write(data);

        public byte[] Read(int length, int timeoutMs) => _h.Wire.Read(length);
    }

    private sealed class FakeHid : IHidDevice
    {
        private readonly Harness _h;

        public FakeHid(Harness h) => _h = h;

        public bool Write(byte[] report) => _h.Wire.Write(report);

        public byte[]? Read(int length, int timeoutMs) => _h.Wire.Read(length);
    }

    private sealed class NoDelay : IDelay
    {
        public void Sleep(int ms) { }
    }

    private sealed class FakeJpeg : IJpegEncoder
    {
        public byte[] Encode(Bgra32Image image, int quality) => new byte[] { 0xFF, 0xD8, 0xFF };
    }

    private sealed class FakePng : IPngEncoder
    {
        public byte[] Encode(Bgra32Image image) => new byte[] { 0x89, 0x50, 0x4E, 0x47 };
    }

    private sealed class FixedClock : ILocalClock
    {
        public DateTime Now => new(2026, 11, 13, 12, 0, 0);
    }

    private sealed class FakeRestarter : IUsbDeviceRestarter
    {
        public bool Restart() => false;
    }

    // S01 4.2 207 header key (single DES, CBC, key = IV). Test-local copy; Transport207.Key is private.
    private static readonly byte[] Dev207Key = { 0x73, 0x6C, 0x76, 0x33, 0x74, 0x75, 0x7A, 0x78 };

    // S01 4.2: 504 encrypted header bytes, PKCS7 -> 500-byte plain header.
    private static byte[] Dev207Decrypt(byte[] packet)
    {
        using var des = DES.Create();
        des.Key = Dev207Key;
        des.IV = Dev207Key;
        des.Mode = CipherMode.CBC;
        des.Padding = PaddingMode.PKCS7;
        using var t = des.CreateDecryptor();
        return t.TransformFinalBlock(packet, 0, 504);
    }

    // Decodes one captured write to (opcode, first parameter) at the spec offsets.
    // Wch (S01 1.3): DES-ECB on bytes 2..9; after decrypt opcode at [2], arg at [3].
    // Dev207 (S01 4.2): plain header opcode at [0], first parameter at [8].
    // Serial (S01 2.2): plain 250-byte packet; opcode at [0], payload byte 0 at [10].
    private static (byte Op, byte Param) DecodeCommand(string kind, byte[] w)
    {
        switch (kind)
        {
            case "Wch":
            {
                var d = WchProtocol.DecryptReply(w);
                return (d[2], d[3]);
            }
            case "Dev207":
            {
                var plain = Dev207Decrypt(w);
                return (plain[0], plain[8]);
            }
            case "Serial":
                return (w[0], w[10]);
            default:
                throw new ArgumentException(kind);
        }
    }

    // Brightness opcode per transport: WCH 0x54 (S01 1.3), 207 op 14 (S01 4.3), Serial 0x7B (S01 2.x).
    private static byte BrightnessOpcode(string kind) => kind switch
    {
        "Wch" => 0x54,
        "Dev207" => 14,
        "Serial" => 0x7B,
        _ => throw new ArgumentException(kind),
    };

    private static (byte Op, byte Param)[] DecodeAll(FakeWire wire, string kind)
        => wire.Writes.Select(w => DecodeCommand(kind, w)).ToArray();

    // X1: selection by USB ID table (S01 0.1). Every row of the table.
    [Fact]
    public void X1_every_207_pid_under_1CBE_selects_Dev207()
    {
        foreach (int pid in Dev207Pids)
        {
            Assert.Equal(TransportChoice.Dev207, TransportFactory.Select(0x1CBE, pid));
        }
    }

    [Fact]
    public void X1_every_WCH_pid_under_43A8_selects_Wch()
    {
        foreach (int pid in WchPids)
        {
            Assert.Equal(TransportChoice.Wch, TransportFactory.Select(0x43A8, pid));
        }
    }

    [Theory]
    [InlineData(0x1A86, 0xAD11, TransportChoice.HidModeSwitch)]
    [InlineData(0x1CBE, 0x0062, TransportChoice.Serial)]
    [InlineData(0x1D6B, 0xA065, TransportChoice.Serial)]
    [InlineData(0x1D6B, 0x0124, TransportChoice.Serial)]
    [InlineData(0x125F, 0x7903, TransportChoice.Serial)]
    [InlineData(0x7304, 0x125F, TransportChoice.Serial)]
    [InlineData(0x1A86, 0x5722, TransportChoice.Serial)]
    [InlineData(0x0525, 0xA4A7, TransportChoice.Serial)]
    [InlineData(0x1CBE, 0x1234, TransportChoice.Serial)] // unknown PID under a known VID falls back to Serial
    [InlineData(0x1CBE, 0x0E61, TransportChoice.Serial)] // WCH PID under the 207 VID is a VID+PID pair lookup
    [InlineData(0x1234, 0x0088, TransportChoice.Serial)] // known 207 PID under unknown VID falls back to Serial
    public void X1_row_selects_expected_transport(int vid, int pid, TransportChoice expected)
    {
        Assert.Equal(expected, TransportFactory.Select(vid, pid));
    }

    // X4: unsupported operations are no-ops (return false/0), never throw.
    [Theory]
    [InlineData("Wch")]
    [InlineData("Dev207")]
    [InlineData("Serial")]
    [InlineData("Hid")]
    public void X4_wake_is_unsupported_and_returns_false(string kind)
    {
        var h = new Harness(kind);
        Assert.False(h.Link.Wake());
    }

    [Fact]
    public void X4_HID_unsupported_operations_return_false_and_write_nothing()
    {
        var h = new Harness("Hid");
        Assert.False(h.Link.SetBrightness(50));
        Assert.False(h.Link.SetRotation(90));
        Assert.False(h.Link.PowerOff());
        Assert.False(h.Link.Send(FrameDecisionKind.Full, new byte[] { 1, 2, 3 }));
        Assert.Empty(h.Wire.Writes);
    }

    [Fact]
    public void X4_207_frame_send_through_IDeviceLink_returns_false()
    {
        var h = new Harness("Dev207");
        Assert.False(h.Link.Send(FrameDecisionKind.Full, new byte[] { 1, 2, 3 }));
    }

    // Connect-fail returns false (S01 0 item 4), no throw.
    [Theory]
    [InlineData("Wch")]
    [InlineData("Dev207")]
    [InlineData("Serial")]
    public void Connect_fail_returns_false_without_throwing(string kind)
    {
        var h = new Harness(kind, openOk: false);
        Assert.False(h.Link.Open());
    }

    // Domain consistency (S01 0 item 7 and IDeviceLink): WCH (T922) and Serial (T921) scale the percent
    // 0..100 to the byte 0..255; 207 carries the percent itself on the wire.
    [Theory]
    [InlineData("Wch", 107)]
    [InlineData("Dev207", 42)]
    [InlineData("Serial", 107)]
    public void Brightness_in_range_percent_appears_on_the_wire(string kind, byte expected)
    {
        var h = new Harness(kind);
        h.Link.SetBrightness(42);
        Assert.Contains((BrightnessOpcode(kind), expected), DecodeAll(h.Wire, kind));
    }

    [Theory]
    [InlineData("Wch")]
    [InlineData("Dev207")]
    [InlineData("Serial")]
    public void Brightness_above_100_never_reaches_the_wire_as_raw_value(string kind)
    {
        var h = new Harness(kind);
        h.Link.SetBrightness(150);
        var decoded = DecodeAll(h.Wire, kind);
        // WCH and Serial cap at the full-scale byte 255 (T922, T921); 207 caps at the percent 100.
        Assert.Contains((BrightnessOpcode(kind), kind == "Dev207" ? (byte)100 : (byte)255), decoded);
        Assert.DoesNotContain(decoded, d => d.Param == 150);
    }

    [Theory]
    [InlineData("Wch")]
    [InlineData("Dev207")]
    [InlineData("Serial")]
    public void Brightness_below_0_never_reaches_the_wire_as_raw_value(string kind)
    {
        var h = new Harness(kind);
        h.Link.SetBrightness(-5);
        var decoded = DecodeAll(h.Wire, kind);
        Assert.Contains((BrightnessOpcode(kind), (byte)0), decoded);
        Assert.DoesNotContain(decoded, d => d.Param == BrightnessMinus5);
    }

    // Domain consistency: rotation is degrees (0/90/180/270) mapped to a device code (S01 1.8, 2.7).
    [Theory]
    [InlineData("Wch", 0x56)]
    [InlineData("Serial", 0x81)]
    public void Rotation_180_degrees_sends_code_2_with_its_opcode(string kind, byte opcode)
    {
        var h = new Harness(kind);
        Assert.True(h.Link.SetRotation(180));
        Assert.Contains((opcode, (byte)2), DecodeAll(h.Wire, kind));
    }

    // X5: shutdown. Sleep mode on -> power-off is skipped and nothing is written.
    [Theory]
    [InlineData("Wch")]
    [InlineData("Serial")]
    [InlineData("Dev207")]
    public void X5_shutdown_with_sleep_mode_on_skips_power_off(string kind)
    {
        var h = new Harness(kind, sleepMode: true);
        Assert.False(h.Link.PowerOff());
        Assert.Empty(h.Wire.Writes);
    }

    // X5: shutdown with sleep mode off -> brightness 0 (WCH: op 0x54 payload 0; 207: op 14 header byte).
    [Fact]
    public void X5_WCH_shutdown_sends_brightness_zero()
    {
        var h = new Harness("Wch");
        h.Link.PowerOff();
        Assert.Contains(((byte)0x54, (byte)0), DecodeAll(h.Wire, "Wch"));
    }

    [Fact]
    public void X5_207_shutdown_sends_brightness_zero_with_op_14()
    {
        var h = new Harness("Dev207");
        h.Link.PowerOff();
        Assert.Contains((BrightnessOpcode("Dev207"), (byte)0), DecodeAll(h.Wire, "Dev207"));
    }

    // X5: handle closed in all cases (sleep mode on or off).
    [Theory]
    [InlineData("Wch", false)]
    [InlineData("Wch", true)]
    [InlineData("Dev207", false)]
    [InlineData("Dev207", true)]
    [InlineData("Serial", false)]
    [InlineData("Serial", true)]
    public void X5_handle_is_closed_after_shutdown_in_all_cases(string kind, bool sleepMode)
    {
        var h = new Harness(kind, sleepMode: sleepMode);
        h.Link.PowerOff();
        h.Link.Close();
        Assert.True(h.Closes > 0);
    }
}
