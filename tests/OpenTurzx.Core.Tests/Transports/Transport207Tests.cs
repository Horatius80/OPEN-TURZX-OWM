// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Tests.Sim;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 4.7 T1-T13 (207 acceptance, fake bulk endpoint, no hardware).
// RED: Transport207.cs is signature-only; tests are expected to fail with NotImplementedException.
// T8 (ILocalClock seam), T11 (SaveSettings), T13 (UploadChunk) are RED. T3/T4 use the IDeviceLink domain (percent, degrees).
// Oracle: DES-CBC from System.Security.Cryptography, key = IV = S01 4.2 key. Expected values are literal spec values.
public class Transport207Tests
{
    private static readonly byte[] Key = { 0x73, 0x6C, 0x76, 0x33, 0x74, 0x75, 0x7A, 0x78 };
    private const int CommandSize = 512;
    private const int HeaderSize = 504;
    private const int MaxPayload = 1048576;
    private static readonly Bgra32Image Img = new(2, 2, new uint[4]);

    private static byte[] DecryptHeader(byte[] packet)
    {
        using var des = DES.Create();
        des.Key = Key;
        des.IV = Key;
        des.Mode = CipherMode.CBC;
        des.Padding = PaddingMode.PKCS7;
        using var dec = des.CreateDecryptor();
        return dec.TransformFinalBlock(packet, 0, HeaderSize);
    }

    private static int Opcode(byte[] packet) => DecryptHeader(packet)[0];

    // Plain 512-byte reply (S38 sec 5): [0] = echo opcode, [1] = 0xC8, [2..5] = request tag (stamped by FakeBulk), ASCII at [8..].
    private static byte[] Reply(byte op, string ascii = "")
    {
        var r = new byte[CommandSize];
        r[0] = op;
        r[1] = 0xC8;
        var text = System.Text.Encoding.ASCII.GetBytes(ascii);
        Array.Copy(text, 0, r, 8, text.Length);
        return r;
    }

    // Fake bulk device + endpoint: records writes (with timeout) and reads; default reply echoes the last opcode.
    private sealed class FakeBulk : IBulkDevice, IBulkEndpoint
    {
        private byte _lastOp;
        private byte[] _lastTag = new byte[4];

        public bool StampTag { get; set; } = true;
        public List<byte[]> Writes { get; } = new();
        public List<int> WriteTimeouts { get; } = new();
        public List<(int Length, int Timeout)> Reads { get; } = new();
        public Queue<byte[]> Replies { get; } = new();
        public int OpenCount { get; private set; }
        public int CloseCount { get; private set; }
        public bool FailWrites { get; set; }

        public bool Open()
        {
            OpenCount++;
            return true;
        }

        public void Close() => CloseCount++;

        public IBulkEndpoint? Endpoint => this;

        public bool Write(byte[] data, int timeoutMs)
        {
            Writes.Add(data);
            WriteTimeouts.Add(timeoutMs);
            var plain = DecryptHeader(data);
            _lastOp = plain[0];
            _lastTag = plain[4..8];
            return !FailWrites;
        }

        public byte[] Read(int length, int timeoutMs)
        {
            Reads.Add((length, timeoutMs));
            var r = Replies.Count > 0 ? Replies.Dequeue() : Reply(_lastOp, _lastOp == 10 ? "ABC_1_2" : "");
            if (StampTag) Array.Copy(_lastTag, 0, r, 2, 4);
            return r;
        }
    }

    private sealed class NoDelay : IDelay
    {
        public void Sleep(int ms) { }
    }

    // Fake S02 IJpegEncoder: output starts FF D8, length = Size; records the requested quality.
    private sealed class FakeJpeg : IJpegEncoder
    {
        public int Size { get; set; } = 16;
        public int LastQuality { get; private set; } = -1;

        public byte[] Encode(Bgra32Image image, int quality)
        {
            LastQuality = quality;
            var b = new byte[Size];
            for (int i = 0; i < b.Length; i++) b[i] = i == 0 ? (byte)0xFF : i == 1 ? (byte)0xD8 : (byte)i;
            return b;
        }
    }

    // Fake PNG encoder: output starts 89 50 4E 47, length 16.
    private sealed class FakePng : IPngEncoder
    {
        public byte[] Encode(Bgra32Image image) =>
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
    }

    // Fixed local clock for T8 (2026-11-13 14:05:09).
    private sealed class FixedClock : ILocalClock
    {
        public DateTime Now => new(2026, 11, 13, 14, 5, 9);
    }

    private static (Transport207 T, FakeBulk Bus, FakeJpeg Jpeg) New(int pid = 0x0080)
    {
        var bus = new FakeBulk();
        var jpeg = new FakeJpeg();
        var t = new Transport207(bus, new NoDelay(), jpeg, new FakePng(), pid, new FrameDeviceSettings(), new FixedClock());
        return (t, bus, jpeg);
    }

    private static (Transport207 T, FakeDisplay207 D) NewSim(int pid = 0x0080)
    {
        var d = new FakeDisplay207();
        var t = new Transport207(d, new NoDelay(), new FakeJpeg(), new FakePng(), pid, new FrameDeviceSettings(), new FixedClock());
        return (t, d);
    }

    private static List<int> Ops(FakeDisplay207 d) => d.OpLog.Select(b => (int)b).ToList();

    [Fact]
    public void T1_every_command_is_512_bytes_with_A1_1A_trailer_and_zero_gap()
    {
        var (t, bus, _) = New();
        Assert.True(t.Open());
        Assert.NotEmpty(bus.Writes);
        foreach (var w in bus.Writes)
        {
            Assert.True(w.Length >= CommandSize);
            Assert.Equal(0xA1, w[510]);
            Assert.Equal(0x1A, w[511]);
            for (int i = 504; i <= 509; i++) Assert.Equal(0, w[i]);
        }
    }

    [Fact]
    public void T2_op10_header_decrypts_to_500_bytes_with_fixed_fields()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        Assert.Equal(1, d.OpenCount);
        var plain = d.Requests[0];
        Assert.Equal(500, plain.Length);
        Assert.Equal(0x0A, plain[0]);
        Assert.Equal(0x00, plain[1]);
        Assert.Equal(0x1A, plain[2]);
        Assert.Equal(0x6D, plain[3]);
        for (int i = 8; i < plain.Length; i++) Assert.Equal(0, plain[i]);
    }

    // T503: PID 0x0123 -> brightness limit 80, others 100 (op 14 and op 125 byte [8])
    [Fact]
    public void T503_pid0123_brightness_limit_80_op14()
    {
        var (t, d) = NewSim(0x0123);
        Assert.True(t.Open());
        Assert.True(t.SetBrightness(100));
        Assert.Equal(80, d.Requests[^1][8]);
        Assert.True(t.SetBrightness(50));
        Assert.Equal(40, d.Requests[^1][8]);
        Assert.True(t.SetBrightness(0));
        Assert.Equal(0, d.Requests[^1][8]);
    }

    [Fact]
    public void T503_pid0123_brightness_limit_80_op125()
    {
        var (t, d) = NewSim(0x0123);
        Assert.True(t.Open());
        Assert.True(t.SaveSettings(100, 1, 90, 5, 2));
        var p = d.Requests[^1];
        Assert.Equal(125, p[0]);
        Assert.Equal(80, p[8]);
    }

    [Fact]
    public void T503_pid0080_brightness_unchanged()
    {
        var (t, d) = NewSim(0x0080);
        Assert.True(t.Open());
        Assert.True(t.SetBrightness(100));
        Assert.Equal(100, d.Requests[^1][8]);
        Assert.True(t.SetBrightness(50));
        Assert.Equal(50, d.Requests[^1][8]);
        Assert.True(t.SaveSettings(100, 1, 90, 5, 2));
        var p = d.Requests[^1];
        Assert.Equal(125, p[0]);
        Assert.Equal(100, p[8]);
    }

    // S01 4.6 (line 305): op 14 byte = percent. IDeviceLink already supplies percent 0..100, so 207 sends it unchanged.
    [Fact]
    public void T3_brightness_op14_byte8_equals_percent_as_is()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        Assert.True(t.SetBrightness(100));
        var p = d.Requests[^1];
        Assert.Equal(14, p[0]);
        Assert.Equal(100, p[8]);
        Assert.Equal(100, d.Backlight);
        Assert.Equal(100, d.StoredBrightness);
        Assert.True(t.SetBrightness(50));
        Assert.Equal(50, d.Requests[^1][8]);
        Assert.Equal(50, d.Backlight);
        Assert.Equal(50, d.StoredBrightness);
        Assert.True(t.SetBrightness(0));
        Assert.Equal(0, d.Requests[^1][8]);
        Assert.Equal(0, d.Backlight);
        Assert.Equal(50, d.StoredBrightness);
    }

    // IDeviceLink domain: rotation is degrees 0/90/180/270. Codes: 0->0, 90->1, 180->2, 270->3; PID 0x0035 swaps codes 0 and 2.
    [Fact]
    public void T4_rotation_op13_byte8_degrees_to_codes_with_PID_0035_swap()
    {
        var (swap, swapDev) = NewSim(0x0035);
        Assert.True(swap.Open());
        Assert.True(swap.SetRotation(0));
        var p = swapDev.Requests[^1];
        Assert.Equal(13, p[0]);
        Assert.Equal(2, p[8]);
        Assert.Equal(2, swapDev.Rotation);
        Assert.Equal(2, swapDev.Cfg[3]);
        Assert.True(swap.SetRotation(180));
        Assert.Equal(0, swapDev.Requests[^1][8]);
        Assert.Equal(0, swapDev.Rotation);
        Assert.Equal(0, swapDev.Cfg[3]);

        var (plain, plainDev) = NewSim(0x0080);
        Assert.True(plain.Open());
        Assert.True(plain.SetRotation(0));
        Assert.Equal(0, plainDev.Requests[^1][8]);
        Assert.Equal(0, plainDev.Rotation);
        Assert.Equal(0, plainDev.Cfg[3]);
        Assert.True(plain.SetRotation(90));
        Assert.Equal(1, plainDev.Requests[^1][8]);
        Assert.Equal(1, plainDev.Rotation);
        Assert.Equal(1, plainDev.Cfg[3]);
        Assert.True(plain.SetRotation(180));
        Assert.Equal(2, plainDev.Requests[^1][8]);
        Assert.Equal(2, plainDev.Rotation);
        Assert.Equal(2, plainDev.Cfg[3]);
        Assert.True(plain.SetRotation(270));
        Assert.Equal(3, plainDev.Requests[^1][8]);
        Assert.Equal(3, plainDev.Rotation);
        Assert.Equal(3, plainDev.Cfg[3]);

        // A wire code is not a degree value: out of domain, nothing written.
        int before = plainDev.Requests.Count;
        int saves = plainDev.SaveCount;
        Assert.False(plain.SetRotation(2));
        Assert.Equal(before, plainDev.Requests.Count);
        Assert.Equal(saves, plainDev.SaveCount);
    }

    [Fact]
    public void T5_frame_op101_jpeg_q95_and_op102_png_payload_layout()
    {
        var (t, bus, jpeg) = New();
        Assert.True(t.Open());
        Assert.True(t.SendImage(Img, false));
        var w = bus.Writes[^1];
        var p = DecryptHeader(w);
        Assert.Equal(101, p[0]);
        Assert.Equal(95, jpeg.LastQuality);
        int len = (p[8] << 24) | (p[9] << 16) | (p[10] << 8) | p[11];
        Assert.Equal(jpeg.Size, len);
        Assert.Equal(CommandSize + jpeg.Size, w.Length);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, w[512..514]);

        Assert.True(t.SendImage(Img, true));
        var w2 = bus.Writes[^1];
        Assert.Equal(102, DecryptHeader(w2)[0]);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, w2[512..516]);
    }

    [Fact]
    public void T6_encoded_frame_over_950000_bytes_is_not_written_and_returns_false()
    {
        var d = new FakeDisplay207();
        var jpeg = new FakeJpeg();
        var t = new Transport207(d, new NoDelay(), jpeg, new FakePng(), 0x0080, new FrameDeviceSettings(), new FixedClock());
        Assert.True(t.Open());
        int before = d.Requests.Count;
        int ops = d.OpLog.Count;
        int frames = d.JpegFrames;
        jpeg.Size = 950001;
        Assert.False(t.SendImage(Img, false));
        Assert.Equal(before, d.Requests.Count);
        Assert.Equal(ops, d.OpLog.Count);
        Assert.Equal(frames, d.JpegFrames);
    }

    // T969 (VND3 row 21, original value): a 950000-byte JPEG is sent (op 101), the frame lands byte-exact.
    [Fact]
    public void T6_encoded_frame_at_950000_bytes_is_sent()
    {
        var (t, bus, jpeg) = New();
        Assert.True(t.Open());
        jpeg.Size = 950000;
        Assert.True(t.SendImage(Img, false));
        var p = DecryptHeader(bus.Writes[^1]);
        Assert.Equal(101, p[0]);
        Assert.Equal(95, jpeg.LastQuality);
        Assert.Equal(950000, (p[8] << 24) | (p[9] << 16) | (p[10] << 8) | p[11]);
        Assert.Equal(CommandSize + 950000, bus.Writes[^1].Length);
    }

    [Fact]
    public void T7_version_reply_ABC_1_2_parses_to_version_and_trailing_ints()
    {
        var (t, bus, _) = New();
        bus.Replies.Enqueue(Reply(10, "ABC_1_2"));
        Assert.True(t.Open());
        Assert.Equal("ABC_1_2", t.Version);
        Assert.Equal(1, t.VersionSub);
        Assert.Equal(2, t.VersionType);
    }

    [Fact]
    public void T7_reply_with_wrong_op_byte_returns_null_result()
    {
        var (t, bus, _) = New();
        Assert.True(t.Open());
        bus.Replies.Enqueue(Reply(99));
        Assert.False(t.SetBrightness(50));
    }

    [Fact]
    public void T7_reply_with_status_not_C8_returns_null_result()
    {
        var (t, bus, _) = New();
        Assert.True(t.Open());
        var r = Reply(14);
        r[1] = 0x00;
        bus.Replies.Enqueue(r);
        Assert.False(t.SetBrightness(50));
    }

    [Fact]
    public void T7_reply_with_stale_tag_returns_null_result()
    {
        var (t, bus, _) = New();
        Assert.True(t.Open());
        bus.StampTag = false;
        bus.Replies.Enqueue(Reply(14));
        Assert.False(t.SetBrightness(50));
    }

    [Fact]
    public void T7_liveness_op10_reply_not_10_closes_and_reopens_the_device()
    {
        var (t, bus, _) = New();
        bus.Replies.Enqueue(Reply(10, "ABC_1_2"));
        bus.Replies.Enqueue(Reply(0x00));
        _ = t.Open();
        Assert.InRange(bus.CloseCount, 1, int.MaxValue);
        Assert.InRange(bus.OpenCount, 2, int.MaxValue);
    }

    [Fact]
    public void T9_three_consecutive_write_failures_reconnect_fourth_raises_connect_failed()
    {
        var (t, bus, _) = New();
        Assert.True(t.Open());
        bus.FailWrites = true;
        for (int i = 0; i < 3; i++) Assert.False(t.SendImage(Img, false));
        Assert.InRange(bus.CloseCount, 3, int.MaxValue);
        var ex = Assert.ThrowsAny<Exception>(() => t.SendImage(Img, false));
        Assert.Contains("connect failed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void T10_startup_order_46inch_has_time_sync_then_op52_then_blank_png_then_frame()
    {
        var (t, d) = NewSim(0x0046);
        Assert.True(t.Open());
        Assert.True(t.SendImage(Img, false));
        var ops = Ops(d);
        Assert.Equal(1, ops.Count(o => o == 51));
        int i51 = ops.IndexOf(51), i52 = ops.IndexOf(52), i102 = ops.IndexOf(102), i101 = ops.IndexOf(101);
        Assert.True(i51 >= 0);
        Assert.True(i52 > i51);
        Assert.True(i102 > i52);
        Assert.True(i101 > i102);
        Assert.Equal(1, d.JpegFrames);
    }

    [Fact]
    public void T10_startup_order_non46_has_no_time_sync_and_blank_png_before_frame()
    {
        var (t, d) = NewSim(0x0080);
        Assert.True(t.Open());
        Assert.True(t.SendImage(Img, false));
        var ops = Ops(d);
        Assert.DoesNotContain(51, ops);
        Assert.Contains(52, ops);
        Assert.Contains(102, ops);
        Assert.True(ops.IndexOf(52) < ops.IndexOf(102));
        Assert.True(ops.IndexOf(102) < ops.IndexOf(101));
        Assert.Equal(1, d.JpegFrames);
    }

    [Fact]
    public void T12_write_timeout_2000_read_timeout_2000_512_byte_read_after_every_write()
    {
        var (t, bus, _) = New();
        Assert.True(t.Open());
        Assert.True(t.SendImage(Img, false));
        Assert.NotEmpty(bus.Writes);
        Assert.All(bus.WriteTimeouts, to => Assert.Equal(2000, to));
        Assert.All(bus.Reads, r =>
        {
            Assert.Equal(512, r.Length);
            Assert.Equal(2000, r.Timeout);
        });
        Assert.Equal(bus.Writes.Count, bus.Reads.Count);
    }

    // S01 4.4 step 4 / T8: time sync params from the injected ILocalClock (2026-11-13 14:05:09, flag 0).
    [Fact]
    public void T8_time_sync_op51_params_from_injected_clock_on_46inch()
    {
        var (t, d) = NewSim(0x0046);
        Assert.True(t.Open());
        var p = d.Requests.Single(q => q[0] == 51);
        Assert.Equal(1, Ops(d).Count(o => o == 51));
        Assert.Equal(new byte[] { 0x07, 0xEA, 0x0B, 0x0D, 0x0E, 0x05, 0x09, 0x00 }, p[8..16]);
    }

    // S01 4.6 (line 320) / T11: op 125 params [8..13] = brightness percent, start mode, 0, rotate code, sleep delay, offline mode.
    [Fact]
    public void T11_save_settings_op125_params_8_to_13()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        Assert.True(t.SaveSettings(brightnessPercent: 100, startMode: 1, rotateDegrees: 90, sleepDelay: 5, offlineMode: 2));
        var p = d.Requests[^1];
        Assert.Equal(125, p[0]);
        Assert.Equal(new byte[] { 100, 1, 0, 1, 5, 2 }, p[8..14]);
        Assert.Equal(new byte[] { 100, 1, 0, 1, 5, 2 }, d.Cfg[0..6]);
        Assert.Equal(1, d.SaveCount);
        Assert.Equal(0, d.Rotation);
    }

    // S38 op 0x27 / T13 (T114): [8..11] = raw byte count R = chunk.Length BE; [12..15] = W = chunk.Length BE; [16] = 1 only on the last chunk.
    [Fact]
    public void T13_chunk_upload_op39_size_field_and_last_flag()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        var chunk = new byte[] { 1, 2, 3, 4 };
        Assert.True(t.BeginUpload("/m/a.bin"));
        Assert.True(t.UploadChunk(chunk, false));
        var p = d.Requests[^1];
        Assert.Equal(39, p[0]);
        Assert.Equal(new byte[] { 0, 0, 0, 4 }, p[8..12]);
        Assert.Equal(new byte[] { 0, 0, 0, 4 }, p[12..16]);
        Assert.Equal(0, p[16]);
        Assert.True(t.UploadChunk(chunk, true));
        Assert.Equal(1, d.Requests[^1][16]);
        Assert.Equal(39, d.OpLog[^1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(MaxPayload)]
    public void T114_chunk_upload_op39_raw_count_equals_chunk_length_at_bounds(int length)
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        Assert.True(t.BeginUpload("/m/a.bin"));
        Assert.True(t.UploadChunk(new byte[length], false));
        var p = d.Requests[^1];
        Assert.Equal(new byte[] { (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length }, p[8..12]);
        Assert.Equal(39, d.OpLog[^1]);
    }

    // S38 op 0x26: [8..11] = n UTF-8 path bytes BE, [12..15] = 0, path at 0x10; op 0x27 only after it (T132).
    [Fact]
    public void T132_BeginUpload_sends_op26_with_path_layout()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        Assert.True(t.BeginUpload("/m/a.bin"));
        var p = d.Requests[^1];
        Assert.Equal(0x26, d.OpLog[^1]);
        Assert.Equal(new byte[] { 0, 0, 0, 8 }, p[8..12]);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, p[12..16]);
        Assert.Equal(System.Text.Encoding.ASCII.GetBytes("/m/a.bin"), p[16..24]);
    }

    [Fact]
    public void T132_BeginUpload_non_ascii_length_is_utf8_bytes()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        Assert.True(t.BeginUpload("/m/\u00e9"));
        Assert.Equal(new byte[] { 0, 0, 0, 5 }, d.Requests[^1][8..12]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(485)]
    public void T132_BeginUpload_bad_path_length_false_and_nothing_sent(int len)
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        var n = d.OpLog.Count;
        Assert.False(t.BeginUpload(new string('a', len)));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public void T132_BeginUpload_484_byte_path_ok()
    {
        var (t, _) = NewSim();
        Assert.True(t.Open());
        Assert.True(t.BeginUpload(new string('a', 484)));
    }

    [Fact]
    public void T132_UploadChunk_without_BeginUpload_false_and_no_op27()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        var n = d.OpLog.Count;
        Assert.False(t.UploadChunk(new byte[] { 1 }, false));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public void T144_BeginUpload_reply_status_not_C8_false_and_following_chunk_sends_no_op27()
    {
        var (t, bus, _) = New();
        Assert.True(t.Open());
        var r = Reply(0x26);
        r[1] = 0x00;
        bus.Replies.Enqueue(r);
        Assert.False(t.BeginUpload("/m/a.bin"));
        var n = bus.Writes.Count;
        Assert.False(t.UploadChunk(new byte[] { 1 }, false));
        Assert.Equal(n, bus.Writes.Count);
        Assert.DoesNotContain(bus.Writes, w => Opcode(w) == 0x27);
    }

    [Fact]
    public void T144_BeginUpload_without_reply_false_and_following_chunk_sends_no_op27()
    {
        var (t, bus, _) = New();
        Assert.True(t.Open());
        bus.FailWrites = true;
        Assert.False(t.BeginUpload("/m/a.bin"));
        bus.FailWrites = false;
        var n = bus.Writes.Count;
        Assert.False(t.UploadChunk(new byte[] { 1 }, false));
        Assert.Equal(n, bus.Writes.Count);
        Assert.DoesNotContain(bus.Writes, w => Opcode(w) == 0x27);
    }

    [Fact]
    public void T132_one_open_then_chunks_last_flag_on_last_only()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        var n = d.OpLog.Count;
        Assert.True(t.BeginUpload("/m/a.bin"));
        Assert.True(t.UploadChunk(new byte[] { 1, 2, 3, 4 }, false));
        Assert.True(t.UploadChunk(new byte[] { 1, 2, 3, 4 }, false));
        Assert.True(t.UploadChunk(new byte[] { 1, 2, 3 }, true));
        Assert.Equal(new byte[] { 0x26, 0x27, 0x27, 0x27 }, d.OpLog.Skip(n).ToArray());
        Assert.Equal(0, d.Requests[n + 1][16]);
        Assert.Equal(0, d.Requests[n + 2][16]);
        Assert.Equal(1, d.Requests[n + 3][16]);
        Assert.Equal(new byte[] { 0, 0, 0, 3 }, d.Requests[n + 3][8..12]);
    }

    [Fact]
    public void T132_after_last_chunk_needs_new_BeginUpload()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        Assert.True(t.BeginUpload("/m/a.bin"));
        Assert.True(t.UploadChunk(new byte[] { 1 }, true));
        var n = d.OpLog.Count;
        Assert.False(t.UploadChunk(new byte[] { 1 }, false));
        Assert.Equal(n, d.OpLog.Count);
        Assert.True(t.BeginUpload("/m/b.bin"));
        Assert.True(t.UploadChunk(new byte[] { 1 }, true));
        Assert.Equal(new byte[] { 0x26, 0x27 }, d.OpLog.Skip(n).ToArray());
    }

    [Fact]
    public void T132_oversize_chunk_false_and_nothing_sent()
    {
        var (t, d) = NewSim();
        Assert.True(t.Open());
        Assert.True(t.BeginUpload("/m/a.bin"));
        var n = d.OpLog.Count;
        Assert.False(t.UploadChunk(new byte[MaxPayload + 1], false));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public void Dm02_SwitchToDesktopMode_sends_op150_then_op11_and_returns_false_if_op150_fails()
    {
        var (t, dev, _) = New();
        Assert.True(t.SwitchToDesktopMode());
        Assert.Equal(2, dev.Writes.Count);
        var h1 = DecryptHeader(dev.Writes[0]);
        var h2 = DecryptHeader(dev.Writes[1]);
        Assert.Equal(new byte[] { 0x96, 0x00, 0x1A, 0x6D }, h1[..4]);
        Assert.Equal(new byte[] { 0x0B, 0x00, 0x1A, 0x6D }, h2[..4]);

        var (t2, dev2, _) = New();
        dev2.FailWrites = true;
        Assert.False(t2.SwitchToDesktopMode());
        Assert.Single(dev2.Writes);
    }

    [Fact]
    public void S4_transport_implements_IDeviceLink_with_Dev207_kind_and_1000_ms_period()
    {
        var (t, _, _) = New();
        IDeviceLink link = t;
        Assert.Equal(DeviceTransportKind.Dev207, link.Kind);
        Assert.Equal(1000, link.MinPeriodMs);
    }

    private sealed class TickClock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    private sealed class StillTheme : IFrameSource
    {
        public Bgra32Image RenderNext() => Img;
    }

    private static (FramePipelineController Ctrl, TickClock Clock) Pipe(Transport207 t, bool video = false)
    {
        var clock = new TickClock();
        var ctrl = new FramePipelineController(clock, () => TimeSpan.FromHours(12), t, new FrameDeviceSettings());
        ctrl.SetThemeHasVideo(video);
        ctrl.Start(new StillTheme(), 0);
        return (ctrl, clock);
    }

    [Theory]
    [InlineData(false, 101)]
    [InlineData(true, 102)]
    public void T1214_one_tick_delivers_one_image_and_no_reopen(bool video, int op)
    {
        var (t, d) = NewSim();
        var (ctrl, _) = Pipe(t, video);
        int sent = d.OpLog.Count, opens = d.OpenCount, closes = d.CloseCount;

        ctrl.Tick();

        Assert.Equal(new[] { op }, Ops(d).Skip(sent));
        Assert.Equal(opens, d.OpenCount);
        Assert.Equal(closes, d.CloseCount);
        Assert.Equal(PipelineState.Active, ctrl.State);
    }

    private sealed class ChangingTheme : IFrameSource
    {
        private uint _n;
        public Bgra32Image RenderNext()
        {
            var px = new uint[64 * 64];
            px[0] = 0xFF000000u + ++_n;
            return new(64, 64, px);
        }
    }

    // S01 4.4: a running theme video keeps the PNG overlay for every frame, not only the first one.
    [Theory]
    [InlineData(false, 101)]
    [InlineData(true, 102)]
    public void T1329_later_frames_keep_the_picture_format_of_the_theme(bool video, int op)
    {
        var (t, d) = NewSim();
        var clock = new TickClock();
        var ctrl = new FramePipelineController(clock, () => TimeSpan.FromHours(12), t, new FrameDeviceSettings());
        ctrl.SetThemeHasVideo(video);
        ctrl.Start(new ChangingTheme(), 0);
        ctrl.Tick();
        int sent = d.OpLog.Count;

        clock.MonotonicMs += 1000;
        ctrl.Tick();

        Assert.Equal(new[] { op }, Ops(d).Skip(sent));
    }

    [Fact]
    public void T1214_dead_panel_ends_disconnected_without_throwing()
    {
        var (t, bus, _) = New();
        var (ctrl, clock) = Pipe(t);
        bus.FailWrites = true;

        for (int i = 0; i < 10; i++) { ctrl.Tick(); clock.MonotonicMs += 1000; }

        Assert.Equal(PipelineState.Disconnected, ctrl.State);
    }
}
