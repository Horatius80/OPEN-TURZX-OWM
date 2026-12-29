// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 2.9 (live-test amendments A1-A6) and sec 2.10 acceptance tests S17-S28 (fake port, no hardware).
// RED: amendment members are signature-only stubs; tests are expected to fail on assertions.
// Expected values are written literally from the spec, not derived from the implementation.
public class SerialLiveAmendmentTests
{
    private static readonly SerialPortSettings Line = new(115200, 8, SerialParity.None, 1, true, true);
    private static readonly byte[] Op1 = SerialProtocol.BuildCommand(1, 1, 0, new byte[] { 0xC5, 0xD3 });
    private static readonly byte[] CompanionReset = { 0, 0, 0, 0, 0, 0xC9 };

    private static byte[] Text(string s) => System.Text.Encoding.UTF8.GetBytes(s);

    private static bool IsOp1(byte[] w) => w.SequenceEqual(Op1);

    private static bool IsFiller(byte[] w) => w.Length == 250 && w.All(b => b == 0x2C);

    private static PanelProfile P88() => new("88inch", 0x0525, 0xA4A7, 480, 1920, false, true);

    private static PanelProfile P68() => new("68inch", 0x1D6B, 0xA068, 1080, 2320, true, true);

    // Fake ISerialPort: scripted open results (empty queue = success), scripted read replies (empty = timeout).
    private sealed class LivePort : ISerialPort
    {
        private readonly string _name;

        public LivePort(string name) => _name = name;

        public string Name => _name;
        public List<byte[]> Writes { get; } = new();
        public Queue<byte[]> Replies { get; } = new();
        public Queue<bool> OpenResults { get; } = new();
        public List<SerialPortSettings> OpenedWith { get; } = new();
        public List<int> ReadTimeouts { get; } = new();
        public int ReadCount => ReadTimeouts.Count;
        public int CloseCount { get; private set; }

        public bool Open(SerialPortSettings settings)
        {
            OpenedWith.Add(settings);
            return OpenResults.Count > 0 ? OpenResults.Dequeue() : true;
        }

        public void Close() => CloseCount++;

        public bool Write(byte[] data, int timeoutMs)
        {
            Writes.Add((byte[])data.Clone());
            return true;
        }

        public byte[] Read(int length, int timeoutMs)
        {
            ReadTimeouts.Add(timeoutMs);
            return Replies.Count > 0 ? Replies.Dequeue() : Array.Empty<byte>();
        }
    }

    private sealed class RecordingDelay : IDelay
    {
        public List<int> Sleeps { get; } = new();

        public void Sleep(int ms) => Sleeps.Add(ms);
    }

    private sealed class CountingRestarter : IUsbDeviceRestarter
    {
        public int Calls { get; private set; }

        public bool Restart()
        {
            Calls++;
            return true;
        }
    }

    private sealed class LiveRig
    {
        public LiveRig(PanelProfile? panel)
        {
            Display = new LivePort("display");
            Companion = new LivePort("companion");
            Delay = new RecordingDelay();
            Restarter = new CountingRestarter();
            Transport = new SerialTransport(Display, Companion, Delay, Restarter, new FrameDeviceSettings(SleepMode: false))
            {
                Panel = panel,
            };
        }

        public LivePort Display { get; }
        public LivePort Companion { get; }
        public RecordingDelay Delay { get; }
        public CountingRestarter Restarter { get; }
        public SerialTransport Transport { get; }
    }

    // S17
    [Fact]
    public void S17_Reply_chs_88inch_dev1_rom1_90_is_accepted_with_profile_88inch_and_rom_1_90()
    {
        var rig = new LiveRig(P88());
        rig.Display.Replies.Enqueue(Text("chs_88inch.dev1_rom1.90"));

        Assert.True(rig.Transport.Open());
        Assert.Equal("chs_88inch.dev1_rom1.90", rig.Transport.HandshakeText);
        Assert.Equal((double?)1.90, rig.Transport.RomValue);
    }

    // S18
    [Fact]
    public void S18_Reply_chs_5inch_dev1_rom1_92_is_accepted_with_profile_88inch()
    {
        var rig = new LiveRig(P88());
        rig.Display.Replies.Enqueue(Text("chs_5inch.dev1 rom1.92"));

        Assert.True(rig.Transport.Open());
        Assert.Equal((double?)1.92, rig.Transport.RomValue);
    }

    // S19 (already holds on current code: no profile-name match and no 5inch literal -> rejected)
    [Theory]
    [InlineData("chs_46inch.dev1_rom1.90")]
    [InlineData("")]
    [InlineData("garbage")]
    public void S19_Reply_with_neither_5inch_nor_profile_name_is_rejected(string reply)
    {
        var rig = new LiveRig(P88());
        rig.Display.Replies.Enqueue(Text(reply));

        Assert.False(rig.Transport.Open());
        Assert.Equal(string.Empty, rig.Transport.HandshakeText);
    }

    // S20
    [Fact]
    public void S20_Profile_68inch_reply_containing_68inch_dev2_sets_dev2_flag()
    {
        var rig = new LiveRig(P68());
        rig.Display.Replies.Enqueue(Text("chs_68inch.dev2_rom1.90"));

        Assert.True(rig.Transport.Open());
        Assert.True(rig.Transport.Dev2Variant);
    }

    [Fact]
    public void S20_Profile_68inch_reply_without_dev2_leaves_dev2_flag_clear()
    {
        var rig = new LiveRig(P68());
        rig.Display.Replies.Enqueue(Text("chs_68inch.dev1_rom1.90"));

        Assert.True(rig.Transport.Open());
        Assert.Equal("chs_68inch.dev1_rom1.90", rig.Transport.HandshakeText);
        Assert.False(rig.Transport.Dev2Variant);
    }

    // S21
    [Theory]
    [InlineData("chs_5inch.dev1_rom1.9", 1.9)]
    [InlineData("chs_5inch.dev1_rom1.90\r\n", 1.90)]
    [InlineData("chs_5inch.dev1_rom1.89", 1.89)]
    public void S21_ROM_value_is_built_from_digits_after_rom(string text, double expected)
        => Assert.Equal((double?)expected, SerialHandshakeRules.ParseRomValue(text));

    [Fact]
    public void S21_Reply_without_rom_fails_the_try_with_one_op1_and_no_filler_or_delay()
    {
        var rig = new LiveRig(null);
        rig.Display.Replies.Enqueue(Text("chs_5inch.dev1"));

        Assert.False(rig.Transport.Handshake(1));
        Assert.Single(rig.Display.Writes, IsOp1);
        Assert.DoesNotContain(rig.Display.Writes, IsFiller);
        Assert.Empty(rig.Delay.Sleeps);
        Assert.Null(rig.Transport.RomValue);
    }

    // S22
    [Fact]
    public void S22_Connect_loop_writes_exactly_one_op1_per_attempt_and_no_filler()
    {
        var rig = new LiveRig(null);

        Assert.False(rig.Transport.Open());
        Assert.Equal(7, rig.Display.Writes.Count(IsOp1));
        Assert.DoesNotContain(rig.Display.Writes, IsFiller);
    }

    [Fact]
    public void S22_Standalone_3_try_handshake_writes_250_x_2C_and_waits_1000_between_tries()
    {
        var rig = new LiveRig(null);

        Assert.False(rig.Transport.Handshake(3));
        Assert.Equal(3, rig.Display.Writes.Count(IsOp1));
        Assert.Equal(2, rig.Display.Writes.Count(IsFiller));
        Assert.Equal(new[] { 1000, 1000 }, rig.Delay.Sleeps.ToArray());
    }

    // S23 serial rows of A4: USB ID -> listed W x H.
    [Theory]
    [InlineData(0x1D6B, 0x0106, 800, 480)]
    [InlineData(0x0525, 0xA4A7, 480, 1920)]
    [InlineData(0x1D6B, 0xA080, 800, 1280)]
    [InlineData(0x1D6B, 0xA065, 720, 1568)]
    [InlineData(0x1D6B, 0xA068, 1080, 2320)]
    [InlineData(0x1CBE, 0x0062, 368, 960)]
    [InlineData(0x1D6B, 0xA040, 720, 720)]
    [InlineData(0x1D6B, 0x0134, 480, 480)]
    [InlineData(0x1D6B, 0x0121, 480, 480)]
    [InlineData(0x1D6B, 0x0127, 320, 320)]
    [InlineData(0x1D6B, 0x0124, 240, 320)]
    [InlineData(0x125F, 0x7903, 240, 320)]
    [InlineData(0x1A86, 0x5722, 480, 320)]
    [InlineData(0x7304, 0x125F, 640, 480)]
    [InlineData(0x125F, 0x7304, 320, 240)]
    public void S23_Serial_row_resolves_from_usb_id_to_listed_size(int vid, int pid, int width, int height)
    {
        var p = SerialPanelTable.ByUsbId(vid, pid);

        Assert.NotNull(p);
        Assert.Equal(width, p!.Width);
        Assert.Equal(height, p.Height);
    }

    [Fact]
    public void S23_0525_A4A7_resolves_to_88inch_480_x_1920()
    {
        var p = SerialPanelTable.ByUsbId(0x0525, 0xA4A7);

        Assert.NotNull(p);
        Assert.Equal("88inch", p!.Name);
        Assert.Equal(480, p.Width);
        Assert.Equal(1920, p.Height);
    }

    // S24 wide gate set (A4) and raw-vs-compact delta choice.
    [Theory]
    [InlineData("88inch")]
    [InlineData("8inch")]
    [InlineData("113inch")]
    [InlineData("4inch")]
    [InlineData("65inch")]
    [InlineData("68inch")]
    [InlineData("62inch")]
    public void S24_Wide_gate_is_on_for_listed_panels(string name)
    {
        var p = SerialPanelTable.ByName(name);

        Assert.NotNull(p);
        Assert.True(p!.WideGate);
    }

    [Theory]
    [InlineData("5inch")]
    [InlineData("34inch")]
    [InlineData("28inch")]
    [InlineData("24inch")]
    [InlineData("35inch")]
    public void S24_Wide_gate_is_off_for_other_panels(string name)
    {
        var p = SerialPanelTable.ByName(name);

        Assert.NotNull(p);
        Assert.False(p!.WideGate);
    }

    [Theory]
    [InlineData(true, 1.89, true)]
    [InlineData(true, 1.88, false)]
    [InlineData(false, 1.90, false)]
    public void S24_Raw_4_byte_delta_only_when_gate_on_and_rom_at_least_1_89(bool wideGate, double rom, bool expected)
        => Assert.Equal(expected, SerialHandshakeRules.UseRawDeltaPixels(wideGate, rom));

    // S25 USB ID classification (A5 ruling 1).
    [Fact]
    public void S25_CA88_is_companion_and_not_the_serial_display_transport()
    {
        Assert.Equal(TransportChoice.Companion, UsbIdTable.Resolve(0x1A86, 0xCA88));
    }

    [Fact]
    public void S25_1A86_AD11_stays_HID_and_1A86_5722_stays_serial()
    {
        Assert.Equal(TransportChoice.HidModeSwitch, UsbIdTable.Resolve(0x1A86, 0xAD11));
        Assert.Equal(TransportChoice.Serial, UsbIdTable.Resolve(0x1A86, 0x5722));
    }

    // S26 companion reset (A5 rulings 2 and 3).
    [Fact]
    public void S26_Companion_is_the_other_port_in_the_display_location_group()
    {
        var ports = new[]
        {
            new SerialLocatedPort("COM8", @"PCIROOT(0)#USBROOT(0)#USB(3)#USB(2)"),
            new SerialLocatedPort("COM3", @"PCIROOT(0)#USBROOT(0)#USB(3)#USB(3)"),
            new SerialLocatedPort("COM5", @"PCIROOT(0)#USBROOT(0)#USB(9)#USB(1)"),
        };

        Assert.Equal("COM3", CompanionLocator.FindCompanion(ports, "COM8"));
    }

    [Fact]
    public void S26_Reset_write_goes_to_companion_only_with_no_read_and_both_ports_open_115200_8N1_DTR_RTS()
    {
        var rig = new LiveRig(null);

        Assert.False(rig.Transport.Open());
        Assert.Single(rig.Companion.Writes);
        Assert.Equal(CompanionReset, rig.Companion.Writes[0]);
        Assert.DoesNotContain(rig.Display.Writes, w => w.SequenceEqual(CompanionReset));
        Assert.Equal(0, rig.Companion.ReadCount);
        Assert.NotEmpty(rig.Companion.OpenedWith);
        Assert.All(rig.Companion.OpenedWith, s => Assert.Equal(Line, s));
        Assert.All(rig.Display.OpenedWith, s => Assert.Equal(Line, s));
    }

    // S27 single read (A6).
    [Fact]
    public void S27_Two_chunk_reply_yields_only_the_first_chunk()
    {
        var rig = new LiveRig(null);
        rig.Display.Replies.Enqueue(Text("chs_5inch.dev1 rom1.92"));
        rig.Display.Replies.Enqueue(Text("_second_packet"));

        Assert.Equal("chs_5inch.dev1 rom1.92", rig.Transport.ReadReply(1));
        Assert.Equal(1, rig.Display.ReadCount);
    }

    [Fact]
    public void S27_No_reply_returns_empty_after_1000_ms_times_N()
    {
        var rig = new LiveRig(null);

        Assert.Equal(string.Empty, rig.Transport.ReadReply(3));
        Assert.Equal(new[] { 3000 }, rig.Display.ReadTimeouts.ToArray());
    }

    [Fact]
    public void S27_NUL_bytes_are_stripped_from_the_reply()
    {
        var rig = new LiveRig(null);
        rig.Display.Replies.Enqueue(Text("chs\0_5inch.dev1"));

        Assert.Equal("chs_5inch.dev1", rig.Transport.ReadReply(1));
    }

    // S28 empty port list at start (A5 ruling 2).
    [Fact]
    public void S28_Empty_port_list_keeps_retrying_without_throw_and_connects_when_0525_A4A7_appears()
    {
        var rig = new LiveRig(P88());
        rig.Display.OpenResults.Enqueue(false);
        rig.Display.OpenResults.Enqueue(false);
        rig.Display.OpenResults.Enqueue(false);
        rig.Display.Replies.Enqueue(Text("chs_88inch.dev1_rom1.90"));

        Assert.True(rig.Transport.Open());
        Assert.Equal(4, rig.Display.OpenedWith.Count);
    }
}
