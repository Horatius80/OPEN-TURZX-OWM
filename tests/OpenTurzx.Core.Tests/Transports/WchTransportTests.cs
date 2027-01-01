// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 0 (common contract, 0.1 USB ID table) + sec 1.9 W1-W12 (WCH acceptance, fake bus, no hardware).
// Oracle: DES-ECB from System.Security.Cryptography with the S01 1.3 key. Fake bus scripts replies and records writes.
public class WchTransportTests
{
    private static readonly byte[] WchKey = { 0x41, 0x5F, 0xD9, 0xFA, 0x13, 0x42, 0x58, 0xB7 };

    private static byte[] Des(byte[] block, bool encrypt)
    {
        using var des = DES.Create();
        des.Key = WchKey;
        des.Mode = CipherMode.ECB;
        des.Padding = PaddingMode.None;
        using var t = encrypt ? des.CreateEncryptor() : des.CreateDecryptor();
        return t.TransformFinalBlock(block, 0, block.Length);
    }

    // Reply: bytes 2..9 hold DES-ECB(block8). Other reply bytes are not specified by S01 and stay 0.
    private static byte[] MakeReply(params byte[] block8)
    {
        var r = new byte[32];
        Array.Copy(Des(block8, true), 0, r, 2, 8);
        return r;
    }

    private static byte[] Pattern(int n) =>
        Enumerable.Range(0, n).Select(i => (byte)(i % 251 + 1)).ToArray();

    private static byte[] ValidHandshake(byte panel = 0x06) =>
        MakeReply(0x41, 0x01, 0x02, panel, 0, 0, 0, 0);

    private static byte[] BrightnessAck() => MakeReply(0x54, 0, 0, 0, 0, 0, 0, 0);

    // Fake raw IO: one object is device, endpoint and delay. Records every event in order.
    private sealed class FakeBus : IBulkDevice, IBulkEndpoint, IDelay
    {
        public List<string> Events { get; } = new();
        public List<byte[]> Writes { get; } = new();
        public List<int> WriteTimeouts { get; } = new();
        public List<(int Len, int TimeoutMs)> Reads { get; } = new();
        public Queue<byte[]> Replies { get; } = new();
        public int FailNextWrites { get; set; }
        public bool OpenResult { get; set; } = true;
        public int Opens { get; private set; }
        public Action? OnWriteFail { get; set; }
        public IBulkEndpoint? Endpoint => this;

        public bool Open()
        {
            Opens++;
            Events.Add("open");
            return OpenResult;
        }

        public void Close() => Events.Add("close");

        public void Sleep(int ms) => Events.Add($"delay:{ms}");

        public bool Write(byte[] data, int timeoutMs)
        {
            Writes.Add((byte[])data.Clone());
            WriteTimeouts.Add(timeoutMs);
            if (data.Length == 32 && data[10] == 0x01)
                Events.Add("cmd:" + Des(data[2..10], false)[0].ToString("X2"));
            else
                Events.Add("data");
            if (FailNextWrites > 0)
            {
                FailNextWrites--;
                OnWriteFail?.Invoke();
                return false;
            }
            return true;
        }

        public byte[] Read(int length, int timeoutMs)
        {
            Reads.Add((length, timeoutMs));
            Events.Add($"read:{length}@{timeoutMs}");
            // Default when script is exhausted: decrypts to 0x00 (not a valid handshake, not 0x60).
            return Replies.Count > 0 ? Replies.Dequeue() : MakeReply(new byte[8]);
        }
    }

    private static (WchTransport T, FakeBus Bus) NewTransport(bool sleepMode = false)
    {
        var bus = new FakeBus();
        var settings = new FrameDeviceSettings(SleepMode: sleepMode);
        return (new WchTransport(bus, bus, settings), bus);
    }

    // Connected transport: handshake (panel 6) + brightness ack scripted, then script cleared.
    private static (WchTransport T, FakeBus Bus) Connected(bool sleepMode = false)
    {
        var (t, bus) = NewTransport(sleepMode);
        bus.Replies.Enqueue(ValidHandshake());
        bus.Replies.Enqueue(BrightnessAck());
        Assert.True(t.Open());
        bus.Replies.Clear();
        return (t, bus);
    }

    private static IEnumerable<object[]> Pairs(int vid, params int[] pids) =>
        pids.Select(p => new object[] { vid, p });

    public static IEnumerable<object[]> Dev207Ids() => Pairs(0x1CBE,
        0x0088, 0x0080, 0x0050, 0x0046, 0x0123, 0x0005, 0x0016, 0xA065, 0xB065, 0x0035,
        0x0021, 0x0092, 0xA062, 0xB062, 0x0068, 0xA068, 0x0040, 0x0028, 0x0288, 0x0034);

    public static IEnumerable<object[]> WchIds() => Pairs(0x43A8, 0x0E61, 0x0E6D, 0x0E64, 0x0E5E);

    public static IEnumerable<object[]> SerialIds() => new[]
    {
        new object[] { 0x1CBE, 0x0062 },
        new object[] { 0x1D6B, 0xA065 }, new object[] { 0x1D6B, 0xA068 }, new object[] { 0x1D6B, 0x0124 },
        new object[] { 0x1D6B, 0x0127 }, new object[] { 0x1D6B, 0xA080 }, new object[] { 0x1D6B, 0x0321 },
        new object[] { 0x125F, 0x7903 }, new object[] { 0x125F, 0x7304 }, new object[] { 0x7304, 0x125F },
        new object[] { 0x1A86, 0x5722 }, new object[] { 0x0525, 0xA4A7 },
    };

    // ---------- S01 sec 0: common contract, USB ID table (0.1) ----------

    [Theory]
    [MemberData(nameof(Dev207Ids))]
    public void S0_1_207_pairs_resolve_to_Dev207(int vid, int pid) =>
        Assert.Equal(TransportChoice.Dev207, UsbIdTable.Resolve(vid, pid));

    [Theory]
    [MemberData(nameof(WchIds))]
    public void S0_1_WCH_pairs_resolve_to_Wch(int vid, int pid) =>
        Assert.Equal(TransportChoice.Wch, UsbIdTable.Resolve(vid, pid));

    [Fact]
    public void S0_1_1A86_AD11_resolves_to_HID_mode_switch() =>
        Assert.Equal(TransportChoice.HidModeSwitch, UsbIdTable.Resolve(0x1A86, 0xAD11));

    [Theory]
    [MemberData(nameof(SerialIds))]
    public void S0_1_listed_other_pairs_resolve_to_Serial(int vid, int pid) =>
        Assert.Equal(TransportChoice.Serial, UsbIdTable.Resolve(vid, pid));

    [Fact]
    public void S0_1_unknown_pair_falls_back_to_Serial() =>
        Assert.Equal(TransportChoice.Serial, UsbIdTable.Resolve(0xFFFF, 0x0001));

    [Fact]
    public void S0_1_matching_is_VID_scoped_pair_not_PID_alone()
    {
        // PID A065 exists under 1CBE (207) and 1D6B (Serial): the pair decides.
        Assert.Equal(TransportChoice.Dev207, UsbIdTable.Resolve(0x1CBE, 0xA065));
        Assert.Equal(TransportChoice.Serial, UsbIdTable.Resolve(0x1D6B, 0xA065));
    }

    [Fact]
    public void S0_1_1_serial_is_third_hash_segment_of_device_path() =>
        Assert.Equal("5&1A2B3C4D&0&1",
            UsbIdTable.SerialFromDevicePath(@"\\?\USB#VID_43A8&PID_0E61#5&1A2B3C4D&0&1#{a5dcbf10-6530-11d2-901f-00c04fb951ed}"));

    [Fact]
    public void S0_4_WCH_transport_implements_IDeviceLink_with_Wch_kind()
    {
        var (t, _) = NewTransport();
        IDeviceLink link = t;
        Assert.Equal(DeviceTransportKind.Wch, link.Kind);
    }

    [Fact]
    public void S0_6_WCH_min_period_is_1000_ms()
    {
        var (t, _) = NewTransport();
        IDeviceLink link = t;
        Assert.Equal(1000, link.MinPeriodMs);
    }

    [Fact]
    public void S0_4_connect_failure_is_reported_as_false_not_thrown()
    {
        var (t, bus) = NewTransport();
        // No scripted replies: every 0x40 handshake sees a non-valid reply.
        bool ok = t.Open();
        Assert.False(ok);
        Assert.Contains("cmd:40", bus.Events);
    }

    [Theory]
    [InlineData(4, "3.38")]
    [InlineData(5, "2.8")]
    [InlineData(6, "2.8")]
    [InlineData(8, "2.4")]
    public void S0_9_known_panel_ids_name_their_size(int id, string size) =>
        Assert.Contains(size, WchProtocol.DescribePanel(id));

    [Fact]
    public void S0_9_panel_6_is_square_and_panel_5_is_not()
    {
        Assert.Contains("square", WchProtocol.DescribePanel(6), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("square", WchProtocol.DescribePanel(5), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void S0_9_unknown_panel_id_gives_generic_name_and_connect_still_succeeds()
    {
        string name = WchProtocol.DescribePanel(99);
        Assert.False(string.IsNullOrWhiteSpace(name));

        var (t, bus) = NewTransport();
        bus.Replies.Enqueue(ValidHandshake(0x63));
        bus.Replies.Enqueue(BrightnessAck());
        Assert.True(t.Open());
        Assert.Equal(99, t.Identity.PanelId);
    }

    // ---------- S01 sec 1.9 acceptance tests W1-W12 ----------

    // W1: command packet framing and DES block for opcode 0x40 arg 0.
    [Fact]
    public void W1_command_packet_0x40_has_framing_and_DES_block()
    {
        byte[] pkt = WchProtocol.BuildCommand(0x40, 0x00);
        Assert.Equal(32, pkt.Length);
        Assert.Equal((byte)0xAA, pkt[0]);
        Assert.Equal((byte)0x55, pkt[1]);
        Assert.Equal((byte)0x01, pkt[10]);
        Assert.Equal((byte)0xBB, pkt[31]);
        Assert.Equal(new byte[20], pkt[11..31]);
        Assert.Equal(Des(new byte[] { 0x40, 0, 0, 0, 0, 0, 0, 0 }, true), pkt[2..10]);
    }

    // W2: other opcodes decrypt back to [op][arg][00 x6].
    [Theory]
    [InlineData(0x54, 0x80)]
    [InlineData(0x56, 0x01)]
    [InlineData(0x58, 0x00)]
    public void W2_command_block_decrypts_to_op_arg_zeros(int op, int arg)
    {
        byte[] pkt = WchProtocol.BuildCommand((byte)op, (byte)arg);
        Assert.Equal((byte)0xAA, pkt[0]);
        Assert.Equal((byte)0xBB, pkt[31]);
        Assert.Equal(new byte[] { (byte)op, (byte)arg, 0, 0, 0, 0, 0, 0 }, Des(pkt[2..10], false));
    }

    // W3: reply parser, valid and invalid handshake.
    [Fact]
    public void W3_valid_handshake_reply_gives_version_1_2_and_panel_6()
    {
        WchHandshake h = WchProtocol.ParseHandshake(ValidHandshake());
        Assert.True(h.Valid);
        Assert.Equal("1.2", h.Version);
        Assert.Equal(6, h.PanelId);
    }

    [Fact]
    public void W3_reply_with_code_not_0x41_is_invalid_handshake()
    {
        WchHandshake h = WchProtocol.ParseHandshake(MakeReply(0x42, 0x01, 0x02, 0x06, 0, 0, 0, 0));
        Assert.False(h.Valid);
    }

    // W4: empty first reply -> wait 200, close, reopen, second 0x40 succeeds.
    [Fact]
    public void W4_empty_first_reply_closes_reopens_and_second_0x40_connects()
    {
        var (t, bus) = NewTransport();
        bus.Replies.Enqueue(Array.Empty<byte>());
        bus.Replies.Enqueue(ValidHandshake());
        bus.Replies.Enqueue(BrightnessAck());

        Assert.True(t.Open());
        string[] expected =
        {
            "open", "cmd:40", "read:32@100", "delay:200", "close", "open", "cmd:40", "read:32@100",
        };
        Assert.Equal(expected, bus.Events.Take(8).ToArray());
        Assert.Equal(6, t.Identity.PanelId);
    }

    // W5: data packet split, 480 payload bytes -> 1 packet; 481 -> 2 packets with index 00 01 / 00 02.
    [Fact]
    public void W5_480_bytes_gives_one_512_byte_packet()
    {
        byte[] payload = Pattern(480);
        IReadOnlyList<byte[]> pk = WchProtocol.BuildDataPackets(payload);
        Assert.Single(pk);
        Assert.Equal(512, pk[0].Length);
        Assert.Equal(new byte[] { 0xAA, 0x55 }, pk[0][0..2]);
        Assert.Equal((byte)0x02, pk[0][10]);
        Assert.Equal(new byte[] { 0x00, 0x01 }, pk[0][11..13]);
        Assert.Equal((byte)0xBB, pk[0][31]);
        Assert.Equal(payload, pk[0][32..512]);
    }

    [Fact]
    public void W5_481_bytes_gives_two_packets_with_index_1_and_2_and_zero_padding()
    {
        byte[] payload = Pattern(481);
        IReadOnlyList<byte[]> pk = WchProtocol.BuildDataPackets(payload);
        Assert.Equal(2, pk.Count);
        Assert.Equal(new byte[] { 0x00, 0x01 }, pk[0][11..13]);
        Assert.Equal(new byte[] { 0x00, 0x02 }, pk[1][11..13]);
        Assert.Equal((byte)0x02, pk[1][10]);
        Assert.Equal(new byte[] { 0xAA, 0x55 }, pk[1][0..2]);
        Assert.Equal((byte)0xBB, pk[1][31]);
        Assert.Equal(payload[480], pk[1][32]);
        Assert.Equal(new byte[479], pk[1][33..512]);
    }

    // W6: whole frame goes out in 4096-byte writes, final write zero padded.
    [Fact]
    public void W6_frame_written_in_4096_byte_writes_last_zero_padded()
    {
        var (t, bus) = Connected();
        bus.Writes.Clear();
        Assert.True(t.Send(FrameDecisionKind.Full, Pattern(9000)));
        // 9000 bytes -> 19 packets -> 9728 bytes -> padded to 12288 -> 3 writes.
        Assert.Equal(3, bus.Writes.Count);
        Assert.All(bus.Writes, w => Assert.Equal(4096, w.Length));
        Assert.Equal(new byte[2560], bus.Writes[2][1536..4096]);
    }

    // W7: pixel bytes (B,G,R, stride padded) travel verbatim in the first chunk.
    [Fact]
    public void W7_2x1_bgr24_frame_bytes_carried_in_first_chunk()
    {
        var (t, bus) = Connected();
        bus.Writes.Clear();
        byte[] bgr = { 0x03, 0x02, 0x01, 0x06, 0x05, 0x04, 0x00, 0x00 };
        Assert.True(t.Send(FrameDecisionKind.Full, bgr));
        Assert.Single(bus.Writes);
        Assert.Equal(bgr, bus.Writes[0][32..40]);
        Assert.Equal(new byte[472], bus.Writes[0][40..512]);
    }

    // W8: reply code 0x60 after a frame -> opcode 0x58 then wait 300.
    [Fact]
    public void W8_reply_0x60_after_frame_sends_0x58_then_waits_300()
    {
        var (t, bus) = Connected();
        bus.Events.Clear();
        bus.Replies.Enqueue(MakeReply(0x60, 0, 0, 0, 0, 0, 0, 0));
        t.Send(FrameDecisionKind.Full, Pattern(480));

        int read = bus.Events.IndexOf("read:32@100");
        int cmd = bus.Events.IndexOf("cmd:58");
        Assert.True(read >= 0, "frame reply read not seen");
        Assert.True(cmd > read, "0x58 must follow the frame reply");
        Assert.Equal("delay:300", bus.Events[cmd + 1]);
    }

    // W9: write error -> exactly one close/reopen/rewrite; second failure returns false, no third attempt.
    [Fact]
    public void W9a_two_write_failures_return_false_with_one_reopen_and_no_third_attempt()
    {
        var (t, bus) = Connected();
        bus.Events.Clear();
        bus.Writes.Clear();
        bus.FailNextWrites = 2;
        Assert.False(t.Send(FrameDecisionKind.Full, Pattern(480)));
        Assert.Equal(2, bus.Writes.Count);
        Assert.Equal(1, bus.Events.Count(e => e == "close"));
        Assert.Equal(1, bus.Events.Count(e => e == "open"));
    }

    // T1220: Close lands while the write is failing; the port must stay closed.
    [Fact]
    public void W9c_close_during_a_failing_write_does_not_reopen_the_port()
    {
        var (t, bus) = Connected();
        bus.Events.Clear();
        bus.Writes.Clear();
        bus.FailNextWrites = 1;
        bus.OnWriteFail = t.Close;
        Assert.False(t.Send(FrameDecisionKind.Full, Pattern(480)));
        Assert.DoesNotContain("open", bus.Events);
        Assert.Single(bus.Writes);
    }

    [Fact]
    public void W9b_single_write_failure_rewrites_once_and_succeeds()
    {
        var (t, bus) = Connected();
        bus.Events.Clear();
        bus.Writes.Clear();
        bus.FailNextWrites = 1;
        Assert.True(t.Send(FrameDecisionKind.Full, Pattern(480)));
        Assert.Equal(2, bus.Writes.Count);
        Assert.Equal(1, bus.Events.Count(e => e == "close"));
    }

    // W10: frame loop start sends 0x58 and waits 200 before the first frame.
    [Fact]
    public void W10_frame_loop_start_sends_0x58_and_waits_200_before_first_frame()
    {
        var (t, bus) = Connected();
        Assert.True(t.Send(FrameDecisionKind.Full, Pattern(480)));
        int cmd = bus.Events.IndexOf("cmd:58");
        int delay = bus.Events.IndexOf("delay:200");
        int data = bus.Events.IndexOf("data");
        Assert.True(cmd >= 0, "0x58 not sent on connect");
        Assert.Equal("delay:200", bus.Events[cmd + 1]);
        Assert.True(data > delay, "first frame must come after the 200 ms wait");
    }

    // W11: shutdown with sleep mode off -> brightness 0; sleep mode on -> nothing.
    [Fact]
    public void W11a_power_off_with_sleep_mode_off_sends_brightness_0()
    {
        var (t, bus) = Connected(sleepMode: false);
        bus.Events.Clear();
        bus.Writes.Clear();
        t.PowerOff();
        Assert.Single(bus.Writes);
        byte[] block = Des(bus.Writes[0][2..10], false);
        Assert.Equal((byte)0x54, block[0]);
        Assert.Equal((byte)0x00, block[1]);
    }

    [Fact]
    public void W11b_power_off_with_sleep_mode_on_sends_nothing()
    {
        var (t, bus) = Connected(sleepMode: true);
        bus.Writes.Clear();
        t.PowerOff();
        Assert.Empty(bus.Writes);
    }

    // W12: write timeout 2000; read size 32, read timeout 100.
    [Fact]
    public void W12_endpoint_timeouts_write_2000_read_32_bytes_100_ms()
    {
        var (t, bus) = Connected();
        Assert.True(t.Send(FrameDecisionKind.Full, Pattern(480)));
        Assert.NotEmpty(bus.WriteTimeouts);
        Assert.All(bus.WriteTimeouts, ms => Assert.Equal(2000, ms));
        Assert.NotEmpty(bus.Reads);
        Assert.All(bus.Reads, r => Assert.Equal((32, 100), r));
    }

    // W13: StopVideo = op 0x38 arg 0 (UNVERIFIED by USB capture), one write then one read, reply ignored.
    [Fact]
    public void W13a_stop_video_sends_0x38_arg_0_command_packet()
    {
        var (t, bus) = Connected();
        bus.Events.Clear();
        bus.Writes.Clear();
        Assert.True(t.StopVideo());
        byte[] w = Assert.Single(bus.Writes);
        Assert.Equal(32, w.Length);
        Assert.Equal((byte)0xAA, w[0]);
        Assert.Equal((byte)0x55, w[1]);
        Assert.Equal(Des(new byte[] { 0x38, 0, 0, 0, 0, 0, 0, 0 }, true), w[2..10]);
        Assert.Equal((byte)0x01, w[10]);
        Assert.All(w[11..31], b => Assert.Equal((byte)0, b));
        Assert.Equal((byte)0xBB, w[31]);
    }

    [Fact]
    public void W13b_stop_video_reads_32_at_100_after_write()
    {
        var (t, bus) = Connected();
        bus.Events.Clear();
        Assert.True(t.StopVideo());
        Assert.Equal(new[] { "cmd:38", "read:32@100" }, bus.Events);
    }

    [Fact]
    public void W13c_stop_video_ignores_sleep_mode()
    {
        var (t, bus) = Connected(sleepMode: true);
        bus.Writes.Clear();
        Assert.True(t.StopVideo());
        Assert.Single(bus.Writes);
    }

    [Fact]
    public void W13d_stop_video_write_failure_returns_false_without_reopen()
    {
        var (t, bus) = Connected();
        bus.Events.Clear();
        bus.Writes.Clear();
        bus.FailNextWrites = 1;
        Assert.False(t.StopVideo());
        Assert.Single(bus.Writes);
        Assert.DoesNotContain("open", bus.Events);
    }

    [Fact]
    public void W13e_stop_video_write_timeout_is_2000()
    {
        var (t, bus) = Connected();
        bus.WriteTimeouts.Clear();
        Assert.True(t.StopVideo());
        Assert.Equal(new[] { 2000 }, bus.WriteTimeouts);
    }

    [Fact]
    public void W13f_set_brightness_after_stop_video_still_sends_0x54_scaled_arg()
    {
        var (t, bus) = Connected();
        Assert.True(t.StopVideo());
        bus.Writes.Clear();
        Assert.True(t.SetBrightness(40));
        byte[] w = Assert.Single(bus.Writes);
        Assert.Equal(Des(new byte[] { 0x54, 102, 0, 0, 0, 0, 0, 0 }, true), w[2..10]);
    }

    [Fact]
    public void W13g_stop_video_with_0x60_reply_returns_true_and_sends_no_0x58()
    {
        var (t, bus) = Connected();
        bus.Events.Clear();
        bus.Replies.Enqueue(MakeReply(0x60, 0, 0, 0, 0, 0, 0, 0));
        Assert.True(t.StopVideo());
        Assert.DoesNotContain("cmd:58", bus.Events);
    }

    // S01 1.2: open budget (2 attempts, then retries) ends in false, never a throw.
    [Fact]
    public void S1_2_open_failure_retries_and_returns_false()
    {
        var (t, bus) = NewTransport();
        bus.OpenResult = false;
        Assert.False(t.Open());
        Assert.True(bus.Opens >= 2, $"expected at least 2 open attempts, got {bus.Opens}");
    }
}
