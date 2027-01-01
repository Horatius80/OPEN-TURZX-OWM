// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using OpenTurzx.Core.Logging;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 2.8 S1-S16 (Serial / USB CDC acceptance, fake port, no hardware).
// RED: SerialTransport.cs is signature-only; tests are expected to fail with NotImplementedException.
// Expected byte arrays are written literally from the spec, not derived from the implementation.
public class SerialTransportTests
{
    private static byte[] Text(string s) => System.Text.Encoding.UTF8.GetBytes(s);

    private static byte[] Pattern(int n) =>
        Enumerable.Range(0, n).Select(i => (byte)(i % 251 + 1)).ToArray();

    private static uint Px(byte b, byte g, byte r, byte a) =>
        ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    // Fake ISerialPort: scripted read replies (empty = timeout), recorded writes. Shares one ordered trace.
    private sealed class FakePort : ISerialPort
    {
        private readonly string _name;
        private readonly List<string> _trace;

        public FakePort(string name, List<string> trace)
        {
            _name = name;
            _trace = trace;
        }

        public List<byte[]> Writes { get; } = new();
        public Queue<byte[]> Replies { get; } = new();
        public SerialPortSettings? OpenedWith { get; private set; }
        public int ReadCount { get; private set; }
        public long Now { get; private set; } // fake clock, advanced by each counted read

        // T798: optional hook run inside Write before the record is appended; lets a test widen the
        // interleaving window between two concurrent writers on the same port.
        public Action<byte[]>? OnWrite { get; set; }
        private readonly object _gate = new();

        public bool Open(SerialPortSettings settings)
        {
            if (DenyOpen) throw new UnauthorizedAccessException();
            OpenedWith = settings;
            _closed = false;
            _trace.Add($"{_name}:open");
            return true;
        }

        // Close race: hook after the close record; FailWhenClosed mimics the real adapter; FailNextWrites = one-shot failures.
        public Action? OnClose { get; set; }
        public bool FailWhenClosed { get; set; }
        public int FailNextWrites { get; set; }
        public bool DenyOpen { get; set; } // another program holds the port
        private volatile bool _closed;

        public void Close()
        {
            _closed = true;
            _trace.Add($"{_name}:close");
            OnClose?.Invoke();
        }

        // Index of the write that fails (not recorded); -1 = never fail.
        public int FailOnWriteIndex { get; set; } = -1;

        public bool Write(byte[] data, int timeoutMs)
        {
            OnWrite?.Invoke(data);
            lock (_gate)
            {
                if (Writes.Count == FailOnWriteIndex) return false;
                if (FailWhenClosed && _closed) return false;
                if (FailNextWrites > 0) { FailNextWrites--; return false; }
                Writes.Add((byte[])data.Clone());
                _trace.Add($"{_name}:write");
            }
            return true;
        }

        public byte[] Read(int length, int timeoutMs)
        {
            // T967: the 50 ms drain finds nothing pending; scripted replies arrive only after the command.
            if (timeoutMs == 50) return Array.Empty<byte>();
            ReadCount++;
            Now += timeoutMs;
            _trace.Add($"{_name}:read");
            return Replies.Count > 0 ? Replies.Dequeue() : Array.Empty<byte>();
        }

        public void Clear()
        {
            Writes.Clear();
            ReadCount = 0;
        }
    }

    private sealed class FakeDelay : IDelay
    {
        private readonly List<string> _trace;

        public FakeDelay(List<string> trace) => _trace = trace;

        public List<int> Sleeps { get; } = new();

        public void Sleep(int ms)
        {
            Sleeps.Add(ms);
            _trace.Add($"delay:{ms}");
        }
    }

    private sealed class FakeRestarter : IUsbDeviceRestarter
    {
        private readonly List<string> _trace;

        public FakeRestarter(List<string> trace) => _trace = trace;

        public int Calls { get; private set; }

        public bool Restart()
        {
            Calls++;
            _trace.Add("restart");
            return true;
        }
    }

    private sealed class Rig
    {
        public Rig()
        {
            Trace = new List<string>();
            Port = new FakePort("port", Trace);
            Companion = new FakePort("companion", Trace);
            Delay = new FakeDelay(Trace);
            Restarter = new FakeRestarter(Trace);
            Transport = new SerialTransport(Port, Companion, Delay, Restarter, new FrameDeviceSettings(SleepMode: false))
            {
                Clock = () => Port.Now,
            };
        }

        public List<string> Trace { get; }
        public FakePort Port { get; }
        public FakePort Companion { get; }
        public FakeDelay Delay { get; }
        public FakeRestarter Restarter { get; }
        public SerialTransport Transport { get; }

        public void ClearLogs()
        {
            Trace.Clear();
            Port.Clear();
            Companion.Clear();
            Delay.Sleeps.Clear();
        }
    }

    // Opens the transport with a valid handshake, then clears the logs so tests see only their own traffic.
    private static Rig Connected()
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("x chs_5inch.dev1 rom1.92"));
        Assert.True(rig.Transport.Open());
        rig.ClearLogs();
        return rig;
    }

    // Two frames of the given width: prev all zero, cur has the value at the changed indices.
    private static (Bgra32Image Prev, Bgra32Image Cur) Frames(int width, uint value, params int[] changed)
    {
        var prev = new uint[width];
        var cur = new uint[width];
        foreach (var i in changed) cur[i] = value;
        return (new Bgra32Image(width, 1, prev), new Bgra32Image(width, 1, cur));
    }

    // S02 DeltaEncoder output: first Encode is FULL (clears force-full), second is the decision under test.
    private static FrameDecision DeltaOf(DeltaOptions opts, Bgra32Image prev, Bgra32Image cur)
    {
        var enc = new DeltaEncoder(opts);
        enc.Encode(null, prev);
        return enc.Encode(prev, cur);
    }

    // Sends a delta decision and returns the first 250-byte data packet (after the op 204 header).
    private static byte[] WireData(Rig rig, FrameDecision d)
    {
        Assert.True(rig.Transport.Send(d.Kind, d.Bytes));
        Assert.Equal((byte)0xCC, rig.Port.Writes[0][0]);
        return rig.Port.Writes[1];
    }

    // S1
    [Fact]
    public void S1_Handshake_request_is_250_bytes_with_spec_layout()
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("x chs_5inch.dev1 rom1.92"));

        Assert.True(rig.Transport.Open());

        var hs = rig.Port.Writes[0];
        Assert.Equal(250, hs.Length);
        Assert.Equal(new byte[] { 0x01, 0xEF, 0x69, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0xC5, 0xD3 }, hs[..12]);
        Assert.All(hs[12..], b => Assert.Equal((byte)0, b));
    }

    // S2
    [Fact]
    public void S2_Brightness_0x80_command_is_7B_EF_69_with_value_at_offset_10()
    {
        var pkt = SerialProtocol.BuildCommand(0x7B, 0, 0, new byte[] { 0x80 });

        Assert.Equal(250, pkt.Length);
        Assert.Equal(new byte[] { 0x7B, 0xEF, 0x69, 0, 0, 0, 0, 0, 0, 0, 0x80 }, pkt[..11]);
        Assert.All(pkt[11..], b => Assert.Equal((byte)0, b));
    }

    // S2
    [Fact]
    public void S2_Rotation_2_command_is_81_EF_69_with_value_at_offset_10()
    {
        var pkt = SerialProtocol.BuildCommand(0x81, 0, 0, new byte[] { 0x02 });

        Assert.Equal(250, pkt.Length);
        Assert.Equal(new byte[] { 0x81, 0xEF, 0x69, 0, 0, 0, 0, 0, 0, 0, 0x02 }, pkt[..11]);
        Assert.All(pkt[11..], b => Assert.Equal((byte)0, b));
    }

    // S3
    [Fact]
    public void S3_Stop_media_command_is_96_EF_69()
    {
        var pkt = SerialProtocol.BuildCommand(0x96, 0, 0, Array.Empty<byte>());

        Assert.Equal(250, pkt.Length);
        Assert.Equal(new byte[] { 0x96, 0xEF, 0x69 }, pkt[..3]);
        Assert.All(pkt[3..], b => Assert.Equal((byte)0, b));
    }

    // S3
    [Fact]
    public void S3_Status_poll_command_is_CF_EF_69_with_arg_1()
    {
        var pkt = SerialProtocol.BuildCommand(0xCF, 1, 0, Array.Empty<byte>());

        Assert.Equal(250, pkt.Length);
        Assert.Equal(new byte[] { 0xCF, 0xEF, 0x69, 0x00, 0x00, 0x00, 0x01 }, pkt[..7]);
        Assert.All(pkt[7..], b => Assert.Equal((byte)0, b));
    }

    // T194: exit op 125 carries the remembered flip and sleep delay.
    [Fact]
    public void T194_Exit_save_config_sends_remembered_flip_and_sleep()
    {
        var rig = Connected();
        Assert.True(rig.Transport.SaveConfig(100, 0, 1, 7));
        rig.ClearLogs();

        Assert.True(rig.Transport.SaveConfigForExit());

        var pkt = rig.Port.Writes[0];
        Assert.Equal(SerialProtocol.BuildSaveConfig(255, 0, 1, 7), pkt);
        Assert.Equal((byte)125, pkt[0]);
        Assert.Equal(new byte[] { 255, 0, 0, 1, 7 }, pkt[10..15]);
    }

    // T194: no op 125 sent yet = flip 0, sleep 0.
    [Fact]
    public void T194_Exit_save_config_without_prior_save_sends_zero_flip_and_sleep()
    {
        var rig = Connected();

        Assert.True(rig.Transport.SaveConfigForExit());

        Assert.Equal(new byte[] { 255, 0, 0, 0, 0 }, rig.Port.Writes[0][10..15]);
    }

    // T195: ops 121, 123, 129 and 131 carry header arg 1 (the original value; panel A/B behaves the same).
    [Fact]
    public void T195_SetBrightness_op123_header_arg_is_1()
    {
        var rig = Connected();
        rig.ClearLogs();

        Assert.True(rig.Transport.SetBrightness(50));

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal(new byte[] { 0x7B, 0xEF, 0x69, 0, 0, 0, 1, 0 }, pkt[..8]);
    }

    [Fact]
    public void T195_SetRotation_op129_header_arg_is_1()
    {
        var rig = Connected();
        rig.ClearLogs();

        Assert.True(rig.Transport.SetRotation(180));

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal(new byte[] { 0x81, 0xEF, 0x69, 0, 0, 0, 1, 0 }, pkt[..8]);
    }

    [Fact]
    public void T195_PowerOff_op131_header_arg_is_1()
    {
        var rig = Connected();
        rig.ClearLogs();

        Assert.True(rig.Transport.PowerOff());

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal(new byte[] { 131, 0xEF, 0x69, 0, 0, 0, 1, 0 }, pkt[..8]);
    }

    [Fact]
    public void T195_ShutScreen_op121_header_arg_is_1()
    {
        var rig = Connected();
        rig.ClearLogs();

        Assert.True(rig.Transport.ShutScreen());

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal(new byte[] { 121, 0xEF, 0x69, 0, 0, 0, 1, 0 }, pkt[..8]);
    }

    [Fact]
    public async System.Threading.Tasks.Task T195_Stop_op121_header_arg_is_1()
    {
        var rig = Connected();
        rig.Port.Replies.Enqueue(Text("media_stop"));
        rig.ClearLogs();

        Assert.True(await rig.Transport.StopAsync(default));

        var pkt = rig.Port.Writes.First(w => w[0] == 121);
        Assert.Equal(new byte[] { 0, 0, 0, 1 }, pkt[3..7]);
    }

    // T195: op 150 (StopLocked poll), op 125 and op 134 keep header arg 0/unchanged.
    [Fact]
    public async System.Threading.Tasks.Task T195_Op150_and_op125_keep_header_arg_unchanged()
    {
        var rig = Connected();
        rig.Port.Replies.Enqueue(Text("media_stop"));
        rig.ClearLogs();

        Assert.True(await rig.Transport.StopAsync(default));
        Assert.True(rig.Transport.SaveConfig(50, 0, 0, 0));

        var ops = rig.Port.Writes.Select(w => (int)w[0]).ToList();
        Assert.Equal(new[] { 121, 150, 125 }, ops);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, rig.Port.Writes[1][3..7]);
        Assert.Equal(new byte[] { 0, 0, 0, 5 }, rig.Port.Writes[2][3..7]);
    }

    // T921: op 123 carries the percent as a wire byte 0-255 (measured: op 123 uses the full byte range).
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 3)]
    [InlineData(50, 128)]
    [InlineData(67, 171)]
    [InlineData(100, 255)]
    public void T921_SetBrightness_sends_percent_scaled_to_byte(int percent, byte expected)
    {
        var rig = Connected();
        rig.ClearLogs();

        Assert.True(rig.Transport.SetBrightness(percent));

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal((byte)0x7B, pkt[0]);
        Assert.Equal(expected, pkt[10]);
    }

    // T921: op 125 carries the percent as a wire byte 0-255 on every save path.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 3)]
    [InlineData(50, 128)]
    [InlineData(67, 171)]
    [InlineData(100, 255)]
    public void T921_SaveConfig_sends_percent_scaled_to_byte(int percent, byte expected)
    {
        var rig = new Rig();

        Assert.True(rig.Transport.SaveConfig(percent, 0, 0, 0));

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal((byte)0x7D, pkt[0]);
        Assert.Equal(expected, pkt[10]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 3)]
    [InlineData(50, 128)]
    [InlineData(67, 171)]
    [InlineData(100, 255)]
    public void T921_SaveConfigForExit_sends_percent_scaled_to_byte(int percent, byte expected)
    {
        var rig = Connected();
        Assert.True(rig.Transport.SetBrightness(percent));
        rig.ClearLogs();

        Assert.True(rig.Transport.SaveConfigForExit());

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal((byte)0x7D, pkt[0]);
        Assert.Equal(expected, pkt[10]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 3)]
    [InlineData(50, 128)]
    [InlineData(67, 171)]
    [InlineData(100, 255)]
    public void T921_PrepareVideoStart_sends_percent_scaled_once(int percent, byte expected)
    {
        var rig = Connected();
        Assert.True(rig.Transport.SetBrightness(percent));
        rig.ClearLogs();

        Assert.True(rig.Transport.PrepareVideoStart(0, 0));

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal((byte)0x7D, pkt[0]);
        Assert.Equal(expected, pkt[10]);
    }

    // T921: the default 100 percent reaches the wire as byte 255 in the op 123 sent by Open().
    [Fact]
    public void T921_Open_sends_default_brightness_as_byte_255()
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("x chs_5inch.dev1 rom1.92"));

        Assert.True(rig.Transport.Open());

        Assert.Contains(rig.Port.Writes, w => w[0] == 0x7B && w[10] == 255);
    }

    // T999: a preset before Open() replaces the default 100 percent in the op 123 sent by Open().
    [Fact]
    public void T999_PresetBrightness_then_Open_sends_preset_byte_and_never_255()
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("x chs_5inch.dev1 rom1.92"));
        IInitialBrightnessLink link = rig.Transport;

        link.PresetBrightness(3);
        Assert.True(rig.Transport.Open());

        Assert.Contains(rig.Port.Writes, w => w[0] == 0x7B && w[10] == 8);
        Assert.DoesNotContain(rig.Port.Writes, w => w[0] == 0x7B && w[10] == 255);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(250, 255)]
    public void T999_PresetBrightness_clamps_percent(int percent, byte expected)
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("x chs_5inch.dev1 rom1.92"));

        rig.Transport.PresetBrightness(percent);
        Assert.True(rig.Transport.Open());

        Assert.Contains(rig.Port.Writes, w => w[0] == 0x7B && w[10] == expected);
    }

    [Fact]
    public void T999_PresetBrightness_writes_nothing()
    {
        var rig = new Rig();

        rig.Transport.PresetBrightness(3);

        Assert.Empty(rig.Port.Writes);
        Assert.Empty(rig.Companion.Writes);
        Assert.Empty(rig.Trace);
    }

    // S4
    [Theory]
    [InlineData(50, 0, new byte[] { 50, 1, 0, 0, 30 })]
    [InlineData(50, 1, new byte[] { 50, 1, 0, 1, 30 })]
    public void S4_Save_config_payload_is_brightness_start_zero_flip_delay(int brightness, int flip, byte[] expectedPayload)
    {
        var pkt = SerialProtocol.BuildSaveConfig(brightness, 1, flip, 30);

        Assert.Equal(250, pkt.Length);
        Assert.Equal((byte)0x7D, pkt[0]);
        Assert.Equal(new byte[] { 0xEF, 0x69 }, pkt[1..3]);
        Assert.Equal(expectedPayload, pkt[10..15]);
    }

    // S5
    [Fact]
    public void S5_Bulk_of_N_bytes_is_header_then_249_byte_packets_with_pad_and_1ms_sleep_per_100()
    {
        const int n = 249 * 101; // 101 packets: one sleep after packet 100
        var data = Pattern(n);
        var rig = Connected();

        Assert.True(rig.Transport.SendBulk(0xC8, data));

        var header = rig.Port.Writes[0];
        Assert.Equal((byte)0xC8, header[0]);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x62, 0x3D }, header[3..7]); // 25149 = N, BE
        var packets = rig.Port.Writes.Skip(1).ToList();
        Assert.Equal(101, packets.Count);
        Assert.All(packets, p => Assert.Equal(250, p.Length));
        Assert.All(packets, p => Assert.Equal((byte)0, p[249]));
        Assert.Equal(data, packets.SelectMany(p => p[..249]).ToArray());
        Assert.Equal(new List<int> { 1 }, rig.Delay.Sleeps);
        Assert.Equal(0, rig.Port.ReadCount);
    }

    // S6
    [Fact]
    public void S6_Full_frame_2x2_is_op_C8_with_arg_16_then_bulk_of_16_bgra_bytes()
    {
        var px = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var rig = Connected();

        Assert.True(rig.Transport.Send(FrameDecisionKind.Full, px));

        // S01 2.6a: sync + brightness + [C8 header, bulk] x2.
        Assert.Equal(6, rig.Port.Writes.Count);
        var header = rig.Port.Writes[2];
        Assert.Equal((byte)0xC8, header[0]);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x10 }, header[3..7]);
        Assert.Equal(px, rig.Port.Writes[3][..16]);
    }

    // S7
    [Fact]
    public void S7_Handshake_reply_with_panel_text_is_accepted()
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("x chs_5inch.dev1 rom1.92"));

        Assert.True(rig.Transport.Open());
    }

    // S7
    [Fact]
    public void S7_Garbage_handshake_is_rejected_with_op1_tries_and_0x2C_packets_between()
    {
        var rig = new Rig();
        for (int i = 0; i < 3; i++) rig.Port.Replies.Enqueue(Text("garbage"));

        // S01 2.9 A3: filler only in the standalone multi-try handshake (the connect loop uses one try).
        Assert.False(rig.Transport.Handshake(3));

        var w = rig.Port.Writes;
        Assert.True(w.Count >= 5);
        Assert.Equal((byte)0x01, w[0][0]);
        Assert.Equal((byte)0x01, w[2][0]);
        Assert.Equal((byte)0x01, w[4][0]);
        foreach (var filler in new[] { w[1], w[3] })
        {
            Assert.Equal(250, filler.Length);
            Assert.All(filler, b => Assert.Equal((byte)0x2C, b));
        }
    }

    // S8
    [Theory]
    [InlineData("rom1.89", 1, 89)]
    [InlineData("rom1.50", 1, 50)]
    [InlineData("x chs_5inch.dev1 rom1.92", 1, 92)]
    public void S8_ROM_version_is_the_number_after_rom(string text, int major, int minor)
    {
        var v = SerialProtocol.ParseRomVersion(text);

        Assert.NotNull(v);
        Assert.Equal(new Version(major, minor), v);
    }

    // S9
    [Fact]
    public void S9_Delta_compact_one_changed_pixel_is_80_00_05_FF_FF_10_then_EF_69()
    {
        var (prev, cur) = Frames(8, Px(0xFF, 0xFF, 0x10, 0xF0), 5);
        var d = DeltaOf(new DeltaOptions(RawPixels: false), prev, cur);
        var rig = Connected();

        Assert.Equal(FrameDecisionKind.Delta, d.Kind);
        Assert.Equal(new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10, 0xEF, 0x69 }, d.Bytes);
        Assert.Equal(new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10, 0xEF, 0x69 }, WireData(rig, d)[..8]);
    }

    // S10
    [Fact]
    public void S10_Delta_raw_one_changed_pixel_is_80_00_05_FF_FF_10_F0_then_EF_69()
    {
        var (prev, cur) = Frames(8, Px(0xFF, 0xFF, 0x10, 0xF0), 5);
        var d = DeltaOf(new DeltaOptions(RawPixels: true), prev, cur);
        var rig = Connected();

        Assert.Equal(FrameDecisionKind.Delta, d.Kind);
        Assert.Equal(new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10, 0xF0, 0xEF, 0x69 }, d.Bytes);
        Assert.Equal(new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10, 0xF0, 0xEF, 0x69 }, WireData(rig, d)[..9]);
    }

    // S11
    [Fact]
    public void S11_Delta_compact_two_adjacent_pixels_is_header_00_00_05_00_02_then_six_pixel_bytes()
    {
        var (prev, cur) = Frames(8, Px(0xFF, 0xFF, 0x10, 0xF0), 5, 6);
        var d = DeltaOf(new DeltaOptions(RawPixels: false), prev, cur);
        var rig = Connected();

        Assert.Equal(FrameDecisionKind.Delta, d.Kind);
        var expected = new byte[] { 0x00, 0x00, 0x05, 0x00, 0x02, 0xFF, 0xFF, 0x10, 0xFF, 0xFF, 0x10, 0xEF, 0x69 };
        Assert.Equal(expected, d.Bytes);
        Assert.Equal(expected, WireData(rig, d)[..13]);
    }

    // S12
    [Fact]
    public void S12_Delta_no_change_is_six_bytes_starting_0x80_and_transport_appends_EF_69()
    {
        var (prev, cur) = Frames(8, 0);
        var d = DeltaOf(new DeltaOptions(SkipIdle: false), prev, cur);
        var rig = Connected();

        Assert.Equal(FrameDecisionKind.NoChangeBuffer, d.Kind);
        Assert.Equal(6, d.Bytes.Length);
        Assert.Equal((byte)0x80, d.Bytes[0]);
        Assert.Equal(new byte[] { 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0xEF, 0x69 }, WireData(rig, d)[..8]);
    }

    // S13
    [Fact]
    public void S13_Overlay_six_pixel_row_alpha_0_0_20_20_20_0_writes_run_header_then_pixels_then_EF_69()
    {
        var alpha = new byte[] { 0, 0, 20, 20, 20, 0 };
        var px = alpha.Select(a => Px(1, 2, 3, a)).ToArray();
        var image = new Bgra32Image(6, 1, px);

        var rec = SerialProtocol.BuildOverlayRecords(image);

        Assert.True(rec.Length >= 7);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x02, 0x00, 0x03 }, rec[..5]);
        Assert.Equal(new byte[] { 0xEF, 0x69 }, rec[^2..]);
        // Pixel encoding is UNVERIFIED: body is 3 pixels at 3 or 4 bytes each.
        Assert.Contains(rec.Length - 7, new[] { 9, 12 });
    }

    // S14
    [Fact]
    public void S14_Poll_reply_needReSend_renderCnt_theme_parses()
    {
        var p = SerialProtocol.ParsePoll("needReSend:1|renderCnt:5|theme:abc");

        Assert.NotNull(p);
        Assert.True(p!.NeedResend);
        Assert.Equal(5, p.RenderCount);
        Assert.Equal("abc", p.Theme);
    }

    // S14
    [Fact]
    public void S14_Three_consecutive_empty_poll_replies_mark_connection_lost()
    {
        var rig = Connected();

        Assert.Null(rig.Transport.Poll());
        Assert.False(rig.Transport.ConnectionLost);
        Assert.Null(rig.Transport.Poll());
        Assert.False(rig.Transport.ConnectionLost);
        Assert.Null(rig.Transport.Poll());

        Assert.True(rig.Transport.ConnectionLost);
        Assert.Equal(3, rig.Port.Writes.Count);
        Assert.All(rig.Port.Writes, p => Assert.Equal((byte)0xCF, p[0]));
    }

    // S15
    [Fact]
    public void S15_Port_is_opened_with_115200_8_none_1_DTR_on_RTS_on()
    {
        var rig = Connected();

        Assert.Equal(new SerialPortSettings(115200, 8, SerialParity.None, 1, true, true), rig.Port.OpenedWith);
    }

    // S16
    [Fact]
    public void S16_Connect_retry_schedule_companion_reset_at_try6_and_restart_at_tries_2_and_4()
    {
        var rig = new Rig();
        // Tries 1-6 rejected, try 7 accepted (keeps the schedule independent of the total budget).
        for (int i = 0; i < 6; i++) rig.Port.Replies.Enqueue(Text("garbage"));
        rig.Port.Replies.Enqueue(Text("x chs_5inch.dev1 rom1.92"));

        Assert.True(rig.Transport.Open());

        Assert.Single(rig.Companion.Writes);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0xC9 }, rig.Companion.Writes[0]);
        int i6 = rig.Trace.IndexOf("companion:write");
        Assert.True(i6 >= 0);
        Assert.Equal("delay:8000", rig.Trace[i6 + 1]);
        Assert.Equal(2, rig.Restarter.Calls);
        Assert.Equal(2, rig.Delay.Sleeps.Count(s => s == 4000));
        Assert.Contains(1500, rig.Delay.Sleeps);
    }

    // S01 2.6a: op 204 payload[0..4] = BE host frame index; 0 after any Full, then 1, 2, ... per delta.
    // Sends Full, Delta, Delta, Full, Delta and checks the 8-byte payload at command offset 10..17.
    [Fact]
    public void S01_2_6a_delta_sequence_resets_to_zero_after_full()
    {
        var rig = Connected();
        var delta = new FrameDecision(FrameDecisionKind.Delta, new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10 });

        rig.ClearLogs();
        Assert.True(rig.Transport.Send(FrameDecisionKind.Full, new byte[16]));
        Assert.Equal((byte)0xC8, rig.Port.Writes[2][0]);

        byte[] d1 = DeltaPayload(rig, delta);
        byte[] d2 = DeltaPayload(rig, delta);

        rig.ClearLogs();
        Assert.True(rig.Transport.Send(FrameDecisionKind.Full, new byte[16]));
        Assert.Equal((byte)0xC8, rig.Port.Writes[2][0]);

        byte[] d3 = DeltaPayload(rig, delta);

        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, d1);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00 }, d2);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, d3);
    }

    // S01 2.6a restart sequence (reSendInite) before a Full: 250 x 0x2C wait 10; brightness op 0x7B wait 100;
    // full op 0xC8 + bulk wait 100; the SAME full again wait 10; read and discard one reply. Sequence resets to 0.
    [Fact]
    public void S01_2_6a_full_send_runs_restart_sequence()
    {
        var rig = Connected();
        var frame = Pattern(16);
        var delta = new FrameDecision(FrameDecisionKind.Delta, new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10 });

        rig.ClearLogs();
        Assert.True(rig.Transport.Send(FrameDecisionKind.Full, frame));

        // Port writes in order: sync(1) + brightness(1) + [C8 header, data packet] x2 = 6 writes.
        Assert.Equal(6, rig.Port.Writes.Count);
        Assert.Equal(Enumerable.Repeat((byte)0x2C, 250).ToArray(), rig.Port.Writes[0]);
        Assert.Equal((byte)0x7B, rig.Port.Writes[1][0]);
        Assert.Equal((byte)0xC8, rig.Port.Writes[2][0]);
        Assert.Equal((byte)0xC8, rig.Port.Writes[4][0]);
        Assert.Equal(rig.Port.Writes[2], rig.Port.Writes[4]);
        Assert.Equal(rig.Port.Writes[3], rig.Port.Writes[5]);
        Assert.Equal(frame, rig.Port.Writes[3][..frame.Length]);

        // Timeline of port writes, delays and reads, in order.
        var timeline = rig.Trace
            .Where(t => t.StartsWith("port:write") || t.StartsWith("port:read") || t.StartsWith("delay:"))
            .ToList();
        Assert.Equal(
            new[] { "port:write", "delay:10", "port:write", "delay:100", "port:write", "port:write",
                    "delay:100", "port:write", "port:write", "delay:10", "port:read" },
            timeline);
        Assert.True(rig.Port.ReadCount >= 1);

        // Sequence counter reset to 0 by the Full: the next delta carries 0.
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 }, DeltaPayload(rig, delta));
    }

    // Clears logs, sends one delta, returns the 8-byte op 204 payload at command offset 10..17.
    private static byte[] DeltaPayload(Rig rig, FrameDecision d)
    {
        rig.ClearLogs();
        Assert.True(rig.Transport.Send(d.Kind, d.Bytes));
        Assert.Equal((byte)0xCC, rig.Port.Writes[0][0]);
        return rig.Port.Writes[0][10..18];
    }

    // S20 / S01 sec 5.2: Restart = op 132 arg 1; Save = op 125 payload brightness, start mode, 0, flip, sleep delay.
    [Fact]
    public void S20_Reboot_sends_op_132_with_arg_1()
    {
        var rig = new Rig();

        Assert.True(rig.Transport.Reboot());

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal(SerialProtocol.BuildCommand(132, 1, 0, Array.Empty<byte>()), pkt);
        Assert.Equal(new byte[] { 132, 0xEF, 0x69, 0, 0, 0, 1 }, pkt[..7]);
    }

    [Fact]
    public void S20_SaveConfig_sends_op_125_with_given_values()
    {
        var rig = new Rig();

        Assert.True(rig.Transport.SaveConfig(60, 2, 1, 15));

        var pkt = Assert.Single(rig.Port.Writes);
        Assert.Equal(SerialProtocol.BuildSaveConfig(153, 2, 1, 15), pkt);
        Assert.Equal(new byte[] { 0x7D, 0xEF, 0x69 }, pkt[..3]);
        Assert.Equal(new byte[] { 153, 2, 0, 1, 15 }, pkt[10..15]);
    }

    // T192: op 125 header arg = payload length 5 (bytes 3..6 = 00 00 00 05); literal 250-byte packets.
    private static byte[] Op125(params byte[] payload)
    {
        var p = new byte[250];
        new byte[] { 0x7D, 0xEF, 0x69, 0, 0, 0, 5, 0, 0, 0 }.CopyTo(p, 0);
        payload.CopyTo(p, 10);
        return p;
    }

    [Theory]
    [InlineData(60, 2, 1, 15, new byte[] { 0x3C, 0x02, 0x00, 0x01, 0x0F })]
    [InlineData(0, 0, 1, 30, new byte[] { 0x00, 0x00, 0x00, 0x01, 0x1E })]
    [InlineData(255, 1, 0, 255, new byte[] { 0xFF, 0x01, 0x00, 0x00, 0xFF })]
    public void T192_BuildSaveConfig_header_arg_is_5_byte_exact(int b, int sm, int flip, int sleep, byte[] payload)
    {
        Assert.Equal(Op125(payload), SerialProtocol.BuildSaveConfig(b, sm, flip, sleep));
    }

    [Fact]
    public void T192_SaveConfig_and_PrepareVideoStart_carry_arg_5()
    {
        var rig = new Rig();
        Assert.True(rig.Transport.SetBrightness(0));
        rig.ClearLogs();
        Assert.True(rig.Transport.PrepareVideoStart(1, 30));
        Assert.Equal(Op125(0x00, 0x00, 0x00, 0x01, 0x1E), Assert.Single(rig.Port.Writes));
    }

    [Fact]
    public void T192_SaveConfigForExit_carries_arg_5()
    {
        var rig = new Rig();
        Assert.True(rig.Transport.SetBrightness(40));
        rig.ClearLogs();
        Assert.True(rig.Transport.SaveConfigForExit());
        Assert.Equal(Op125(0x66, 0x00, 0x00, 0x00, 0x00), Assert.Single(rig.Port.Writes));
    }

    // Literal 11-byte overlay record block (ends EF 69), independent of BuildOverlayRecords encoding.
    private static readonly byte[] Overlay11 = { 0x00, 0x00, 0x01, 0x00, 0x01, 0x11, 0x22, 0x33, 0x44, 0xEF, 0x69 };

    // S01 2.6b: op 202 header (arg = pixel byte count), bulk as op 200, then op 208 header + records.
    [Fact]
    public void S01_2_6b_overlay_frame_writes_op_CA_header_bulk_then_op_D0_records()
    {
        var px = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var rig = Connected();

        Assert.True(rig.Transport.SendFullWithOverlay(px, Overlay11));

        Assert.Equal(4, rig.Port.Writes.Count);
        var hdr = rig.Port.Writes[0];
        Assert.Equal(250, hdr.Length);
        Assert.Equal(new byte[] { 0xCA, 0xEF, 0x69, 0x00, 0x00, 0x00, 0x10, 0x00 }, hdr[..8]);
        Assert.All(hdr[8..], b => Assert.Equal((byte)0, b));
        // Bulk: 16 pixel bytes (no EF 69 appended), padded to a 250-byte packet.
        Assert.Equal(px.Concat(new byte[234]).ToArray(), rig.Port.Writes[1]);
        // S01 2.6b: 208 header arg = records INCLUDING EF 69 (11), then records padded.
        Assert.Equal(new byte[] { 0xD0, 0xEF, 0x69, 0x00, 0x00, 0x00, 0x0B, 0x00 }, rig.Port.Writes[2][..8]);
        Assert.Equal(Overlay11.Concat(new byte[239]).ToArray(), rig.Port.Writes[3]);
        Assert.Equal(0, rig.Port.ReadCount);
    }

    // S01 2.6b: empty overlay -> op 202 alone, no op 208 frame.
    [Fact]
    public void S01_2_6b_empty_overlay_sends_op_CA_frame_only_without_op_D0()
    {
        var px = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var rig = Connected();

        Assert.True(rig.Transport.SendFullWithOverlay(px, Array.Empty<byte>()));

        Assert.Equal(2, rig.Port.Writes.Count);
        Assert.Equal(new byte[] { 0xCA, 0xEF, 0x69, 0x00, 0x00, 0x00, 0x10, 0x00 }, rig.Port.Writes[0][..8]);
        Assert.Equal(px.Concat(new byte[234]).ToArray(), rig.Port.Writes[1]);
        Assert.DoesNotContain(rig.Port.Writes, w => w[0] == 0xD0);
    }

    // S01 2.6b edge: zero pixel bytes -> op 202 header with arg 0, no bulk packets, then 208.
    [Fact]
    public void S01_2_6b_zero_pixel_bytes_sends_header_arg_0_then_overlay()
    {
        var rig = Connected();

        Assert.True(rig.Transport.SendFullWithOverlay(Array.Empty<byte>(), Overlay11));

        Assert.Equal(3, rig.Port.Writes.Count);
        Assert.Equal(new byte[] { 0xCA, 0xEF, 0x69, 0x00, 0x00, 0x00, 0x00, 0x00 }, rig.Port.Writes[0][..8]);
        Assert.Equal(new byte[] { 0xD0, 0xEF, 0x69, 0x00, 0x00, 0x00, 0x0B, 0x00 }, rig.Port.Writes[1][..8]);
        Assert.Equal(Overlay11.Concat(new byte[239]).ToArray(), rig.Port.Writes[2]);
    }

    // S01 2.3 packet boundary: 249 data bytes = one packet; 250 bytes = two packets (second carries 1 byte).
    [Fact]
    public void S01_2_6b_pixel_bulk_249_bytes_is_one_packet()
    {
        var px = Pattern(249);
        var rig = Connected();

        Assert.True(rig.Transport.SendFullWithOverlay(px, Overlay11));

        Assert.Equal(4, rig.Port.Writes.Count);
        Assert.Equal(px.Concat(new byte[1]).ToArray(), rig.Port.Writes[1]);
    }

    [Fact]
    public void S01_2_6b_pixel_bulk_250_bytes_is_two_packets_then_overlay()
    {
        var px = Pattern(250);
        var rig = Connected();

        Assert.True(rig.Transport.SendFullWithOverlay(px, Overlay11));

        Assert.Equal(5, rig.Port.Writes.Count);
        Assert.Equal(new byte[] { 0xCA, 0xEF, 0x69, 0x00, 0x00, 0x00, 0xFA, 0x00 }, rig.Port.Writes[0][..8]);
        Assert.Equal(px[..249].Concat(new byte[] { 0x00 }).ToArray(), rig.Port.Writes[1]);
        Assert.Equal(new byte[] { px[249] }.Concat(new byte[249]).ToArray(), rig.Port.Writes[2]);
        Assert.Equal(new byte[] { 0xD0, 0xEF, 0x69, 0x00, 0x00, 0x00, 0x0B, 0x00 }, rig.Port.Writes[3][..8]);
    }

    // S01 2.6b edge: not connected -> false, nothing written.
    [Fact]
    public void S01_2_6b_not_open_returns_false_and_writes_nothing()
    {
        var rig = new Rig();

        Assert.False(rig.Transport.SendFullWithOverlay(new byte[16], Overlay11));

        Assert.Empty(rig.Port.Writes);
    }

    // S01 2.6b edge: op 202 header write fails -> false, no bulk, no op 208.
    [Fact]
    public void S01_2_6b_header_write_failure_returns_false_and_sends_no_D0()
    {
        var rig = Connected();
        rig.Port.FailOnWriteIndex = 0;

        Assert.False(rig.Transport.SendFullWithOverlay(new byte[16], Overlay11));

        Assert.Empty(rig.Port.Writes);
    }

    // S01 2.6b edge: pixel bulk packet write fails -> false, op 208 never sent.
    [Fact]
    public void S01_2_6b_bulk_write_failure_returns_false_and_sends_no_D0()
    {
        var rig = Connected();
        rig.Port.FailOnWriteIndex = 1;

        Assert.False(rig.Transport.SendFullWithOverlay(new byte[16], Overlay11));

        var w = Assert.Single(rig.Port.Writes);
        Assert.Equal((byte)0xCA, w[0]);
        Assert.DoesNotContain(rig.Port.Writes, x => x[0] == 0xD0);
    }

    // S01 2.6b: the overlay frame resets the op 204 sequence; the next delta starts at 0.
    [Fact]
    public void S01_2_6b_following_delta_after_overlay_frame_restarts_sequence_at_0()
    {
        var rig = Connected();
        var delta = new FrameDecision(FrameDecisionKind.Delta, new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10 });
        Assert.True(rig.Transport.Send(FrameDecisionKind.Delta, delta.Bytes));
        Assert.True(rig.Transport.Send(FrameDecisionKind.Delta, delta.Bytes));

        rig.ClearLogs();
        Assert.True(rig.Transport.SendFullWithOverlay(new byte[16], Overlay11));
        rig.ClearLogs();
        Assert.True(rig.Transport.Send(FrameDecisionKind.Delta, delta.Bytes));

        Assert.Equal((byte)0xCC, rig.Port.Writes[0][0]);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, rig.Port.Writes[0][8..12]);
    }

    // T096 S1 helpers: BGRA little-endian bytes (B,G,R,A per pixel); op header arg as big-endian u32.
    private static byte[] Bgra(uint[] px) =>
        px.SelectMany(p => new[] { (byte)p, (byte)(p >> 8), (byte)(p >> 16), (byte)(p >> 24) }).ToArray();

    private static byte[] Be32(int n) => new[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n };

    private static int IndexOfHeader(List<byte[]> writes, byte op) =>
        writes.FindIndex(w => w.Length > 0 && w[0] == op);

    // T096 S1 primary: video theme full frame = op 202 (BGRA bulk), then op 208 (BuildOverlayRecords of the same frame).
    [Fact]
    public void T096_S1_SendFullFrame_sends_0xCA_frame_then_0xD0_overlay_built_from_the_frame()
    {
        var px = new[] { Px(1, 2, 3, 255), Px(4, 5, 6, 0), Px(7, 8, 9, 10), Px(11, 12, 13, 15) };
        var image = new Bgra32Image(2, 2, px);
        var rig = Connected();
        IVideoOverlayLink link = rig.Transport;

        Assert.True(link.SendFullFrame(image));

        var rec = SerialProtocol.BuildOverlayRecords(image);
        var ca = IndexOfHeader(rig.Port.Writes, 0xCA);
        var d0 = IndexOfHeader(rig.Port.Writes, 0xD0);
        Assert.True(ca >= 0, "no op 202 (0xCA) header written");
        Assert.True(d0 > ca, "op 208 (0xD0) must follow the op 202 frame");
        Assert.Equal(Be32(16), rig.Port.Writes[ca][3..7]);
        Assert.Equal(Bgra(px), rig.Port.Writes[ca + 1][..16]);
        Assert.Equal(Be32(rec.Length), rig.Port.Writes[d0][3..7]);
        Assert.Equal(rec, rig.Port.Writes[d0 + 1][..rec.Length]);
        Assert.DoesNotContain(rig.Port.Writes, w => w.Length > 0 && w[0] == 0xC8);
    }

    // T096 S1 edge: all-transparent frame -> op 202 only, no op 208 (empty overlay).
    [Fact]
    public void T096_S1_SendFullFrame_all_transparent_frame_sends_0xCA_only()
    {
        var px = new[] { Px(1, 2, 3, 0), Px(4, 5, 6, 0), Px(7, 8, 9, 0), Px(10, 11, 12, 0) };
        var rig = Connected();

        Assert.True(((IVideoOverlayLink)rig.Transport).SendFullFrame(new Bgra32Image(2, 2, px)));

        var ca = IndexOfHeader(rig.Port.Writes, 0xCA);
        Assert.True(ca >= 0, "no op 202 (0xCA) header written");
        Assert.Equal(Be32(16), rig.Port.Writes[ca][3..7]);
        Assert.Equal(Bgra(px), rig.Port.Writes[ca + 1][..16]);
        Assert.DoesNotContain(rig.Port.Writes, w => w.Length > 0 && w[0] == 0xD0);
    }

    // T096 S1 edge: transport not open -> false, nothing written.
    [Fact]
    public void T096_S1_SendFullFrame_when_not_open_returns_false_and_writes_nothing()
    {
        var rig = new Rig();
        var image = new Bgra32Image(2, 2, new uint[] { Px(1, 2, 3, 255), 0, 0, 0 });

        Assert.False(((IVideoOverlayLink)rig.Transport).SendFullFrame(image));

        Assert.Empty(rig.Port.Writes);
    }

    // T096 S1 edge: op 202 header write fails -> false, op 208 never sent.
    [Fact]
    public void T096_S1_SendFullFrame_when_op202_write_fails_returns_false_and_sends_no_0xD0()
    {
        var rig = Connected();
        rig.Port.FailOnWriteIndex = 0;
        var image = new Bgra32Image(2, 2, new[] { Px(1, 2, 3, 255), 0u, 0u, 0u });

        Assert.False(((IVideoOverlayLink)rig.Transport).SendFullFrame(image));

        Assert.Empty(rig.Port.Writes);
        Assert.DoesNotContain(rig.Port.Writes, w => w.Length > 0 && w[0] == 0xD0);
    }

    // T096 S1 edge: zero-size frame (0 pixel bytes) -> false, nothing written.
    // ASSUMPTION (athena to confirm): empty pixel frame is rejected rather than sent as an empty op 202.
    [Fact]
    public void T096_S1_SendFullFrame_zero_pixel_frame_is_rejected_without_writes()
    {
        var rig = Connected();
        var image = new Bgra32Image(0, 0, Array.Empty<uint>());

        Assert.False(((IVideoOverlayLink)rig.Transport).SendFullFrame(image));

        Assert.Empty(rig.Port.Writes);
    }

    // T096 S1 edge: overlay record length at the 249-byte bulk packet boundary (lengths 2+13k) -> ceil(N/249) packets, no truncation.
    [Theory]
    [InlineData(249)]
    [InlineData(262)]
    [InlineData(496)]
    [InlineData(509)]
    public void T096_S1_overlay_of_length_N_is_sent_as_ceil_N_over_249_packets(int target)
    {
        var image = FindOverlayImageOfLength(target);
        Assert.True(image is not null, $"no test frame yields {target} overlay bytes");
        var rig = Connected();
        var rec = SerialProtocol.BuildOverlayRecords(image!);
        var packets = (target + 248) / 249;

        Assert.True(((IVideoOverlayLink)rig.Transport).SendFullFrame(image!));

        var d0 = IndexOfHeader(rig.Port.Writes, 0xD0);
        Assert.True(d0 >= 0, "no op 208 (0xD0) header written");
        Assert.Equal(packets, rig.Port.Writes.Count - (d0 + 1));
        var got = rig.Port.Writes.Skip(d0 + 1).SelectMany(w => w.Take(249)).ToArray();
        Assert.Equal(rec, got[..target]);
        Assert.All(rig.Port.Writes.Skip(d0 + 1), w => Assert.Equal(250, w.Length));
    }

    // Test-frame search: first width (1 row, alternating transparent/opaque) whose overlay encoding has the target length.
    private static Bgra32Image? FindOverlayImageOfLength(int target)
    {
        for (var w = 1; w <= 800; w++)
        {
            var px = Enumerable.Range(0, w).Select(i => i % 3 == 0 ? Px(1, 2, 3, 0) : Px(1, 2, 3, 255)).ToArray();
            var img = new Bgra32Image(w, 1, px);
            if (SerialProtocol.BuildOverlayRecords(img).Length == target) return img;
        }
        return null;
    }

    // T096 S1 edge: op 204 sequence restarts after op 202 (delta header after SendFullFrame equals a fresh full's).
    [Fact]
    public void T096_S1_delta_after_SendFullFrame_uses_same_sequence_as_fresh_full()
    {
        var image = new Bgra32Image(2, 2, new[] { Px(1, 2, 3, 255), 0u, 0u, 0u });
        var (prev, cur) = Frames(4, Px(1, 2, 3, 255), 1);
        var d = DeltaOf(new DeltaOptions(RawPixels: false), prev, cur);
        Assert.Equal(FrameDecisionKind.Delta, d.Kind);

        var fresh = Connected();
        Assert.True(((IVideoOverlayLink)fresh.Transport).SendFullFrame(image));
        fresh.Port.Clear();
        Assert.True(fresh.Transport.Send(d.Kind, d.Bytes));
        var freshHeader = fresh.Port.Writes[0];

        var advanced = Connected();
        for (var i = 0; i < 3; i++) Assert.True(advanced.Transport.Send(d.Kind, d.Bytes));
        Assert.True(((IVideoOverlayLink)advanced.Transport).SendFullFrame(image));
        advanced.Port.Clear();
        Assert.True(advanced.Transport.Send(d.Kind, d.Bytes));

        Assert.Equal((byte)0xCC, freshHeader[0]);
        Assert.Equal(freshHeader, advanced.Port.Writes[0]);
    }

    // T119 slice A: Debug op trace. Real RollingLog in a temp dir, read back from app-*.log.
    private sealed class TraceRig : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-sertrace-tests", Guid.NewGuid().ToString("N"));
        private readonly RollingLog _log;

        public TraceRig(LogLevel min, bool withLog = true)
        {
            _log = new RollingLog(new RollingLogOptions
            {
                Directory = _dir,
                MinLevel = min,
                Clock = () => new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero),
            });
            Trace = new List<string>();
            Port = new FakePort("port", Trace);
            Transport = new SerialTransport(Port, new FakePort("companion", Trace), new FakeDelay(Trace), new FakeRestarter(Trace), new FrameDeviceSettings(SleepMode: false))
            {
                Log = withLog ? _log : null,
                Clock = () => Port.Now,
            };
        }

        public List<string> Trace { get; }
        public FakePort Port { get; }
        public SerialTransport Transport { get; }

        public string[] SerialLines()
        {
            _log.Dispose();
            return Directory.GetFiles(_dir, "app-*.log").SelectMany(File.ReadAllLines)
                .Where(l => l.Contains(" serial ", StringComparison.Ordinal)).ToArray();
        }

        public void Dispose()
        {
            _log.Dispose();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void SerialTransport_Debug_SaveConfig_LogsOp125WithArgs()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        Assert.True(rig.Transport.SaveConfig(60, 2, 1, 15));
        var line = Assert.Single(rig.SerialLines());
        Assert.Contains(" DEBUG serial ", line);
        Assert.Contains("op=125", line);
        Assert.Contains("ok=true", line);
        Assert.Contains("brightness=153 startMode=2 flip=1 sleepDelay=15", line);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(100, 1, 255)]
    public void SerialTransport_Debug_SaveConfig_LogsWrittenBytes(int brightness, int flip, int sleep)
    {
        using var rig = new TraceRig(LogLevel.Debug);
        rig.Transport.SaveConfig(brightness, 1, flip, sleep);
        var line = Assert.Single(rig.SerialLines());
        Assert.Contains($"brightness={(int)Math.Round(brightness * 255 / 100.0, MidpointRounding.AwayFromZero)} startMode=1 flip={flip} sleepDelay={sleep}", line);
    }

    [Fact]
    public void SerialTransport_Debug_SetBrightness_LogsOp123()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        Assert.True(rig.Transport.SetBrightness(70));
        var line = Assert.Single(rig.SerialLines());
        Assert.Contains("op=123", line);
        Assert.Contains("brightness=179", line);
    }

    [Fact]
    public void SerialTransport_Debug_WriteFails_LogsOkFalse()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        rig.Port.FailOnWriteIndex = 0;
        Assert.False(rig.Transport.Reboot());
        var line = Assert.Single(rig.SerialLines());
        Assert.Contains("op=132", line);
        Assert.Contains("ok=false", line);
    }

    [Theory]
    [InlineData(LogLevel.Info)]
    [InlineData(LogLevel.Warn)]
    [InlineData(LogLevel.Error)]
    public void SerialTransport_InfoLevel_NoOpLines(LogLevel min)
    {
        using var rig = new TraceRig(min);
        rig.Transport.SetBrightness(50);
        rig.Transport.SaveConfig(60, 2, 1, 15);
        Assert.Empty(rig.SerialLines());
    }

    [Fact]
    public void SerialTransport_NoLog_NoThrow()
    {
        using var rig = new TraceRig(LogLevel.Debug, withLog: false);
        Assert.True(rig.Transport.SetBrightness(50));
        Assert.True(rig.Transport.SaveConfig(60, 2, 1, 15));
        Assert.Empty(rig.SerialLines());
    }

    [Fact]
    public void SerialTransport_Debug_FramePackets_OneLinePerCommandNotPerPacket()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        Assert.True(rig.Transport.SendBulk(0xCC, Pattern(249 * 120)));
        Assert.True(rig.Port.Writes.Count > 100);
        var line = Assert.Single(rig.SerialLines());
        Assert.Contains("op=204", line);
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_Debug_NoDeviceIdOrPathInLine()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        await rig.Transport.DeleteAsync("/mnt/sdcard/secret/clip.mp4", default);
        var lines = rig.SerialLines();
        Assert.NotEmpty(lines);
        foreach (var l in lines)
        {
            Assert.DoesNotContain("secret", l);
            Assert.DoesNotContain("clip.mp4", l);
            Assert.DoesNotContain("COM", l);
        }
    }

    [Fact]
    public void SerialTransport_Debug_DisposedLog_NoThrow()
    {
        var rig = new TraceRig(LogLevel.Debug);
        rig.SerialLines();
        Assert.True(rig.Transport.SetBrightness(40));
        rig.Dispose();
    }

    // T127: reply length / parsed size diagnostics, never reply text or path.
    private const string VideoPath = "/tmp/video/test.mp4";

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_Debug_PlayVideo_NoReply_LogsLenZeroTwiceAndReturnsFalse()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        Assert.False(await rig.Transport.PlayVideoAsync(VideoPath, true, default));
        var lines = rig.SerialLines().Where(l => l.Contains("reply op=120", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => { Assert.Contains("len=0", l); Assert.Contains("ok=false", l); });
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_Debug_PlayVideo_Success_LogsOkTrue()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        rig.Port.Replies.Enqueue(Text("0"));
        rig.Port.Replies.Enqueue(Text("play_video_success"));
        Assert.True(await rig.Transport.PlayVideoAsync(VideoPath, true, default));
        Assert.Contains(rig.SerialLines(), l => l.Contains("reply op=120 len=18 ok=true", StringComparison.Ordinal));
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_Debug_Size_LogsParsedNumberNotText()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        rig.Port.Replies.Enqueue(Text("123456"));
        Assert.Equal(123456, await rig.Transport.SizeAsync(VideoPath, default));
        rig.Port.Replies.Enqueue(Text("junk"));
        Assert.Equal(-1, await rig.Transport.SizeAsync(VideoPath, default));
        var lines = rig.SerialLines();
        Assert.Contains(lines, l => l.Contains("size=123456", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("size=-1", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("junk", StringComparison.Ordinal));
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_Debug_Reply_NeverContainsReplyTextOrPath()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        rig.Port.Replies.Enqueue(Text("0"));
        rig.Port.Replies.Enqueue(Text("play_video_success"));
        await rig.Transport.PlayVideoAsync("/mnt/UDISK/video/clip.mp4", true, default);
        var lines = rig.SerialLines();
        Assert.Contains(lines, l => l.Contains("reply op=", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("play_video_success", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("/mnt/UDISK", StringComparison.Ordinal));
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_Debug_Create111_EmptyReply_LogsRawNulFault()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        rig.Port.Replies.Enqueue(Text("4000-1000-3000-2000-100-1900"));
        rig.Port.Replies.Enqueue(Text("media_stop"));
        rig.Port.Replies.Enqueue(Text("nodir-createdone"));
        rig.Port.Replies.Enqueue(Text("\0\0\0"));
        Assert.Equal(DeviceFileOutcome.CreateFailed, await rig.Transport.UploadAsync("/mnt/UDISK/video/clip.mp4", new byte[100], default));
        var line = Assert.Single(rig.SerialLines(), l => l.Contains("reply op=111", StringComparison.Ordinal));
        Assert.EndsWith("len=0 raw=3 nul=3 fault=none", line);
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_Debug_Reply_NonEmpty_HasNoRawSuffix()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        rig.Port.Replies.Enqueue(Text("0"));
        rig.Port.Replies.Enqueue(Text("play_video_success"));
        await rig.Transport.PlayVideoAsync("/mnt/UDISK/video/clip.mp4", true, default);
        Assert.DoesNotContain(rig.SerialLines(), l => l.Contains("raw=", StringComparison.Ordinal));
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_InfoLevel_NoReplyLines()
    {
        using var rig = new TraceRig(LogLevel.Info);
        rig.Port.Replies.Enqueue(Text("123"));
        Assert.Equal(123, await rig.Transport.SizeAsync(VideoPath, default));
        Assert.Empty(rig.SerialLines());
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_NoLog_ReplyPath_NoThrow()
    {
        using var rig = new TraceRig(LogLevel.Debug, withLog: false);
        rig.Port.Replies.Enqueue(Text("123"));
        Assert.Equal(123, await rig.Transport.SizeAsync(VideoPath, default));
        Assert.Empty(rig.SerialLines());
    }

    private static void EnqueueUntil111(TraceRig rig)
    {
        rig.Port.Replies.Enqueue(Text("4000-1000-3000-2000-100-1900"));
        rig.Port.Replies.Enqueue(Text("media_stop"));
        rig.Port.Replies.Enqueue(Text("nodir-createdone"));
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_ReadText_StaleNulChunk_IsSkipped()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        EnqueueUntil111(rig);
        rig.Port.Replies.Enqueue(new byte[1024]);
        rig.Port.Replies.Enqueue(Text("create_success"));
        await rig.Transport.UploadAsync("/mnt/UDISK/video/clip.mp4", new byte[100], default);
        Assert.Contains(rig.SerialLines(), l => l.Contains("reply op=111 len=14", StringComparison.Ordinal));
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_ReadText_TenNulChunks_StopsAfterTen()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        EnqueueUntil111(rig);
        for (int i = 0; i < 10; i++) rig.Port.Replies.Enqueue(new byte[1024]);
        rig.Port.Replies.Enqueue(Text("create_success"));
        Assert.Equal(DeviceFileOutcome.CreateFailed, await rig.Transport.UploadAsync("/mnt/UDISK/video/clip.mp4", new byte[100], default));
        Assert.Single(rig.Port.Replies);
        Assert.Contains(rig.SerialLines(), l => l.Contains("reply op=111 len=0 raw=10240 nul=10240", StringComparison.Ordinal));
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_ReadText_NineNulChunks_ThenText_ReturnsText()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        EnqueueUntil111(rig);
        for (int i = 0; i < 9; i++) rig.Port.Replies.Enqueue(new byte[1024]);
        rig.Port.Replies.Enqueue(Text("create_success"));
        await rig.Transport.UploadAsync("/mnt/UDISK/video/clip.mp4", new byte[100], default);
        Assert.Contains(rig.SerialLines(), l => l.Contains("reply op=111 len=14", StringComparison.Ordinal));
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_ReadText_EmptyRead_IsSingleRead()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        EnqueueUntil111(rig);
        rig.Port.Replies.Enqueue(Array.Empty<byte>());
        rig.Port.Replies.Enqueue(Text("create_success"));
        Assert.Equal(DeviceFileOutcome.CreateFailed, await rig.Transport.UploadAsync("/mnt/UDISK/video/clip.mp4", new byte[100], default));
        Assert.Single(rig.Port.Replies);
    }

    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_ReadText_MixedNulAndText_IsSingleRead()
    {
        using var rig = new TraceRig(LogLevel.Debug);
        EnqueueUntil111(rig);
        rig.Port.Replies.Enqueue(Text("\0\0create_success"));
        rig.Port.Replies.Enqueue(Text("sentinel"));
        await rig.Transport.UploadAsync("/mnt/UDISK/video/clip.mp4", new byte[100], default);
        Assert.Contains(rig.SerialLines(), l => l.Contains("reply op=111 len=14", StringComparison.Ordinal));
    }

    // T798: op 132 (Reboot) and op 125 (SaveConfig) run on the caller thread while the frame pump writes
    // packets. A second writer must never tear a write in flight: each command/packet stays atomic.
    [Fact]
    public async System.Threading.Tasks.Task SerialTransport_ConcurrentWriters_NeverInterleavePortWrites()
    {
        var rig = Connected();
        var release = new System.Threading.Tasks.TaskCompletionSource<bool>();
        var seen = new System.Collections.Concurrent.ConcurrentBag<byte[]>();
        // First writer to arrive inside the port waits for the test to release it, widening the window.
        rig.Port.OnWrite = data =>
        {
            seen.Add((byte[])data.Clone());
            if (seen.Count == 1) release.Task.Wait(5000);
        };

        var reboot = System.Threading.Tasks.Task.Run(() => rig.Transport.Reboot());
        var frame = System.Threading.Tasks.Task.Run(() =>
            rig.Transport.Send(FrameDecisionKind.Full, new byte[500]));
        await System.Threading.Tasks.Task.Delay(200);
        release.TrySetResult(true);
        await System.Threading.Tasks.Task.WhenAll(reboot, frame);

        // The op 132 command and the op 0xC8 frame header must both reach the port, whole.
        var writes = rig.Port.Writes.ToArray();
        var rebootWrites = writes.Where(w => w[0] == 132).ToArray();
        Assert.Single(rebootWrites);
        Assert.Equal(SerialProtocol.BuildCommand(132, 1, 0, Array.Empty<byte>()), rebootWrites[0]);
        // op 123 (brightness) is sent by Open(); the frame itself is one op 0xC8 header + 3 data packets.
        var header = Array.FindIndex(writes, w => w[0] == 0xC8 && w[1] == 0xEF && w[2] == 0x69);
        Assert.True(header >= 0);
        uint arg = (uint)(writes[header][3] << 24 | writes[header][4] << 16 | writes[header][5] << 8 | writes[header][6]);
        Assert.Equal(500u, arg);
        // The three 249-byte data packets follow the header directly, with no op 132 write in between.
        var after = writes.Skip(header + 1).Take(3).ToArray();
        Assert.Equal(3, after.Length);
        Assert.All(after, w => Assert.NotEqual((byte)132, w[0]));
        Assert.All(after, w => Assert.All(w, b => Assert.True(b != 0xEF || w[2] != 0x69)));
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

    private static void PinCurrentThreadToFirstCpu() =>
        Assert.NotEqual(UIntPtr.Zero, SetThreadAffinityMask(GetCurrentThread(), (UIntPtr)1u));

    private static bool Blocked(Thread t) =>
        SpinWait.SpinUntil(() => (t.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, 5000);

    private static void AssertClosedForGood(List<string> trace)
    {
        var after = trace.SkipWhile(e => e != "port:close").Skip(1)
            .Where(e => e is "port:open" or "port:write").ToArray();
        Assert.True(after.Length == 0, "port used after Close: " + string.Join(",", after));
    }

    [Fact]
    public void SerialTransport_CloseDuringFrameWrite_WaitsAndNeverReopens()
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("chs_5inch.dev1_rom1.90"));
        Assert.True(rig.Transport.Open());
        rig.ClearLogs();
        rig.Port.FailWhenClosed = true;
        using var inWrite = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        rig.Port.OnWrite = _ =>
        {
            if (inWrite.IsSet) return;
            inWrite.Set();
            release.Wait(5000);
        };
        bool sent = false;
        var sender = new Thread(() => sent = rig.Transport.Send(FrameDecisionKind.Full, new byte[500])) { IsBackground = true };
        var closer = new Thread(rig.Transport.Close) { IsBackground = true };

        sender.Start();
        Assert.True(inWrite.Wait(5000));
        closer.Start();
        Assert.True(Blocked(closer));
        Assert.DoesNotContain("port:close", rig.Trace);
        release.Set();
        Assert.True(sender.Join(5000));
        Assert.True(closer.Join(5000));

        Assert.True(sent);
        Assert.Equal("port:close", rig.Trace[^1]);
        AssertClosedForGood(rig.Trace);
    }

    // The sender queues on _io while Close sends op 0x96. Both threads share one CPU and the sender has the
    // higher priority, so it runs as soon as _io is released: inside any gap Close leaves before it is done.
    [Fact]
    public void SerialTransport_SendWaitingDuringClose_ReturnsFalseAndLeavesPortClosed()
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("chs_5inch.dev1_rom1.90"));
        Assert.True(rig.Transport.Open());
        rig.ClearLogs();
        rig.Port.FailWhenClosed = true;
        using var portClosed = new ManualResetEventSlim();
        bool sent = true;
        bool queued = false;
        var sender = new Thread(() =>
        {
            PinCurrentThreadToFirstCpu();
            sent = rig.Transport.Send(FrameDecisionKind.Full, new byte[500]);
        }) { IsBackground = true, Priority = ThreadPriority.Highest };
        rig.Port.OnClose = portClosed.Set;
        rig.Port.OnWrite = data =>
        {
            if (Thread.CurrentThread == sender) portClosed.Wait(5000);
            else if (data[0] == 0x96)
            {
                sender.Start();
                queued = Blocked(sender);
            }
        };
        var closer = new Thread(() =>
        {
            PinCurrentThreadToFirstCpu();
            rig.Transport.Close();
        }) { IsBackground = true };

        closer.Start();
        Assert.True(closer.Join(10000));
        Assert.True(sender.Join(10000));

        Assert.True(queued);
        AssertClosedForGood(rig.Trace);
        Assert.False(sent);
    }

    [Fact]
    public void SerialTransport_CloseWithoutOpen_SendsNoStopCommandAndIsRepeatable()
    {
        var rig = new Rig();
        rig.Transport.Close();
        rig.Transport.Close();
        Assert.Empty(rig.Port.Writes);
        Assert.Equal(new[] { "port:close", "port:close" }, rig.Trace);
    }

    [Theory]
    [InlineData(FrameDecisionKind.Full)]
    [InlineData(FrameDecisionKind.Delta)]
    public void SerialTransport_ReopenDenied_SendFailsWithoutThrowing(FrameDecisionKind kind)
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("chs_5inch.dev1_rom1.90"));
        Assert.True(rig.Transport.Open());
        rig.Port.FailNextWrites = 1;
        rig.Port.DenyOpen = true;
        Assert.False(rig.Transport.Send(kind, new byte[500]));
    }

    [Fact]
    public void SerialTransport_WriteFailureWhileOpen_ClosesReopensAndResendsOnce()
    {
        var rig = new Rig();
        rig.Port.Replies.Enqueue(Text("chs_5inch.dev1_rom1.90"));
        Assert.True(rig.Transport.Open());
        rig.ClearLogs();
        rig.Port.FailNextWrites = 1;
        Assert.True(rig.Transport.Send(FrameDecisionKind.Full, new byte[500]));
        Assert.Equal(new[] { "port:close", "port:open" }, rig.Trace.Where(e => e is "port:close" or "port:open"));
    }
}
