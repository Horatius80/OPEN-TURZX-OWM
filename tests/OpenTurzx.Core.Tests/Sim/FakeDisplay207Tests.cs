// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Sim;

// T110: FakeDisplay207 behaviour per S38 (wire framing, ops, state). Expected values are literal spec values.
public class FakeDisplay207Tests
{
    private static readonly byte[] Key = { 0x73, 0x6C, 0x76, 0x33, 0x74, 0x75, 0x7A, 0x78 };
    private static readonly Bgra32Image Img = new(2, 2, new uint[4]);
    private static readonly byte[] Tag = { 1, 2, 3, 4 };

    private sealed class NoDelay : IDelay
    {
        public void Sleep(int ms) { }
    }

    private sealed class FakeJpeg : IJpegEncoder
    {
        public byte[] Encode(Bgra32Image image, int quality)
        {
            var b = new byte[16];
            b[0] = 0xFF;
            b[1] = 0xD8;
            return b;
        }
    }

    private sealed class FakePng : IPngEncoder
    {
        public byte[] Encode(Bgra32Image image) =>
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
    }

    private sealed class FixedClock : ILocalClock
    {
        public DateTime Now => new(2026, 11, 13, 14, 5, 9);
    }

    private static (Transport207 T, FakeDisplay207 D) Opened(int pid = 0x0080)
    {
        var d = new FakeDisplay207();
        var t = new Transport207(d, new NoDelay(), new FakeJpeg(), new FakePng(), pid, new FrameDeviceSettings(), new FixedClock());
        Assert.True(t.Open());
        return (t, d);
    }

    // Raw 512-byte packet: pt[0]=op, magic, tag, fill, pt[503]=pad; DES-CBC no padding, trailer A1 1A.
    private static byte[] Packet(byte op, Action<byte[]>? fill = null, byte[]? raw = null,
        bool badMagic = false, bool badTrailer = false, byte pad = 4)
    {
        var pt = new byte[504];
        pt[0] = op;
        pt[2] = (byte)(badMagic ? 0 : 0x1A);
        pt[3] = 0x6D;
        Array.Copy(Tag, 0, pt, 4, 4);
        fill?.Invoke(pt);
        pt[503] = pad;
        using var des = DES.Create();
        des.Key = Key;
        des.IV = Key;
        des.Mode = CipherMode.CBC;
        des.Padding = PaddingMode.None;
        using var enc = des.CreateEncryptor();
        var ct = enc.TransformFinalBlock(pt, 0, 504);
        var pkt = new byte[512 + (raw?.Length ?? 0)];
        Array.Copy(ct, pkt, 504);
        pkt[510] = (byte)(badTrailer ? 0 : 0xA1);
        pkt[511] = 0x1A;
        if (raw != null) Array.Copy(raw, 0, pkt, 512, raw.Length);
        return pkt;
    }

    private static byte[] Send(FakeDisplay207 d, byte[] packet)
    {
        Assert.True(d.Write(packet, 1000));
        return d.Read(512, 1000);
    }

    private static void AssertDefaultReply(byte op, byte[] reply)
    {
        Assert.Equal(512, reply.Length);
        Assert.Equal(op, reply[0]);
        Assert.Equal(0xC8, reply[1]);
        Assert.Equal(Tag, reply.Skip(2).Take(4).ToArray());
    }

    [Fact]
    public void Open_Handshake_VersionAndOpLog()
    {
        var (t, d) = Opened();
        Assert.Equal("turzx_0001_0015", t.Version);
        Assert.Equal(1, t.VersionSub);
        Assert.Equal(15, t.VersionType);
        Assert.Equal(new byte[] { 0x0a, 0x0a, 0x34, 0x66 }, d.OpLog.ToArray());
        Assert.Equal(1, d.PngFrames);
        Assert.Equal(60, d.StoredBrightness);
        Assert.Equal(60, d.Backlight);
        Assert.Equal(0, d.Rotation);
        Assert.Equal(33333, d.IntervalUs);
        Assert.Equal(132, d.Cfg.Length);
        Assert.Equal(0x80, d.Cfg[0]);
        Assert.Equal(0, d.SaveCount);
        Assert.False(d.Halted);
    }

    [Fact]
    public void SetBrightness_StoresAndBlanksKeepingLevel()
    {
        var (t, d) = Opened();
        Assert.True(t.SetBrightness(40));
        Assert.Equal(40, d.Backlight);
        Assert.Equal(40, d.StoredBrightness);
        Assert.True(t.SetBrightness(0));
        Assert.Equal(0, d.Backlight);
        Assert.Equal(40, d.StoredBrightness);
        Assert.True(t.SetBrightness(150));
        Assert.Equal(100, d.Backlight);
        Assert.Equal(100, d.StoredBrightness);
    }

    [Fact]
    public void Raw_Brightness200_ClampsTo100()
    {
        var d = new FakeDisplay207();
        var reply = Send(d, Packet(0x0e, pt => pt[8] = 200));
        AssertDefaultReply(0x0e, reply);
        Assert.Equal(100, d.Backlight);
        Assert.Equal(100, d.StoredBrightness);
    }

    [Fact]
    public void SetRotation_90_SetsLiveAndCfg3_AndSaves()
    {
        var (t, d) = Opened();
        Assert.True(t.SetRotation(90));
        Assert.Equal(1, d.Rotation);
        Assert.Equal(1, d.Cfg[3]);
        Assert.Equal(1, d.SaveCount);
        var log = d.OpLog.ToArray();
        Assert.False(t.SetRotation(45));
        Assert.Equal(log, d.OpLog.ToArray());
        Assert.Equal(1, d.Rotation);
    }

    [Fact]
    public void SaveSettings_WritesCfg0to5_NoLiveRotation()
    {
        var (t, d) = Opened();
        Assert.True(t.SaveSettings(50, 1, 180, 7, 2));
        Assert.Equal(new byte[] { 50, 1, 0, 2, 7, 2 }, d.Cfg.Take(6).ToArray());
        Assert.Equal(1, d.SaveCount);
        Assert.Equal(0, d.Rotation);
        Assert.Equal(60, d.Backlight);
        Assert.Equal(60, d.StoredBrightness);
    }

    [Fact]
    public void Op7d_OverwritesCfg3_WithoutLiveRotation()
    {
        var (t, d) = Opened();
        Assert.True(t.SetRotation(90));
        Assert.True(t.SaveSettings(50, 1, 0, 7, 2));
        Assert.Equal(0, d.Cfg[3]);
        Assert.Equal(1, d.Rotation);
        Assert.Equal(2, d.SaveCount);
    }

    // Raw 0x0d value 7 (>3): live Rotation effective 0, cfg[3] keeps the raw 7, SaveCount++.
    [Fact]
    public void Raw_Rotation0x0d_Value7_EffectiveZero_Cfg3Keeps7()
    {
        var (_, d) = Opened();

        byte[] reply = Send(d, Packet(0x0d, p => p[8] = 7));

        AssertDefaultReply(0x0d, reply);
        Assert.Equal(0, d.Rotation);
        Assert.Equal(7, d.Cfg[3]);
        Assert.Equal(1, d.SaveCount);
    }

    // S38 sec 10: Close()+Open() keeps device state (brightness, rotation, cfg); only open/close counters move.
    [Fact]
    public void CloseThenOpen_KeepsDeviceState_S38Sec10()
    {
        var (t, d) = Opened();
        Assert.True(t.SetBrightness(40));
        Assert.True(t.SetRotation(90));
        byte[] cfg = d.Cfg.ToArray();

        t.Close();
        Assert.True(t.Open());

        Assert.Equal(40, d.StoredBrightness);
        Assert.Equal(1, d.Rotation);
        Assert.Equal(cfg, d.Cfg.ToArray());
        Assert.Equal(1, d.CloseCount);
        Assert.Equal(2, d.OpenCount);
    }

    // Raw 0x0b: RebootCount++, default reply header only.
    [Fact]
    public void Raw_Op0b_IncrementsRebootCount_ReplyHeaderOnly()
    {
        var (_, d) = Opened();
        Assert.Equal(0, d.RebootCount);

        byte[] reply = Send(d, Packet(0x0b));

        AssertDefaultReply(0x0b, reply);
        Assert.Equal(1, d.RebootCount);
    }

    [Fact]
    public void Raw_BadTrailerMagicPadding_NoReply_NoStateChange()
    {
        var d = new FakeDisplay207();
        var bad = new[]
        {
            Packet(0x0e, pt => pt[8] = 10, badTrailer: true),
            Packet(0x0e, pt => pt[8] = 10, badMagic: true),
            Packet(0x0e, pt => pt[8] = 10, pad: 9),
            new byte[100],
        };
        foreach (var p in bad)
        {
            Assert.True(d.Write(p, 1000));
            Assert.Empty(d.Read(512, 1000));
        }
        Assert.Empty(d.OpLog);
        Assert.Empty(d.Requests);
        Assert.Equal(60, d.Backlight);
        Assert.Equal(60, d.StoredBrightness);
        AssertDefaultReply(0x0e, Send(d, Packet(0x0e, pt => pt[8] = 10)));
        Assert.Equal(10, d.Backlight);
    }

    [Fact]
    public void Raw_UnknownAndDefaultOps_ReplyHeaderOnly()
    {
        var d = new FakeDisplay207();
        foreach (byte op in new byte[] { 0x55, 0x33, 0x34 })
        {
            var reply = Send(d, Packet(op, pt => pt[8] = 77));
            AssertDefaultReply(op, reply);
            Assert.All(reply.Skip(8), b => Assert.Equal(0, b));
        }
        Assert.Equal(new byte[] { 0x55, 0x33, 0x34 }, d.OpLog.ToArray());
        Assert.Equal(3, d.Requests.Count);
        Assert.Equal(60, d.Backlight);
        Assert.Equal(0, d.SaveCount);
    }

    [Fact]
    public void Raw_Framerate25_Interval40000_AndInfoOps()
    {
        var d = new FakeDisplay207
        {
            Group = 3,
            Position = 5,
            ChipId = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(),
            StorageTotalKiB = 1000,
            StorageAvailKiB = 400,
        };
        AssertDefaultReply(0x0f, Send(d, Packet(0x0f, pt => pt[8] = 25)));
        Assert.Equal(40000, d.IntervalUs);

        var group = Send(d, Packet(0xc9));
        AssertDefaultReply(0xc9, group);
        Assert.Equal(3, group[8]);
        Assert.Equal(5, group[9]);

        var chip = Send(d, Packet(0xf0));
        AssertDefaultReply(0xf0, chip);
        Assert.Equal(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(), chip.Skip(8).Take(16).ToArray());

        var st = Send(d, Packet(0x64));
        AssertDefaultReply(0x64, st);
        Assert.Equal(1000u, BitConverter.ToUInt32(st, 8));
        Assert.Equal(600u, BitConverter.ToUInt32(st, 12));
        Assert.Equal(400u, BitConverter.ToUInt32(st, 16));
        Assert.Equal(0u, BitConverter.ToUInt32(st, 20));
        Assert.Equal(0u, BitConverter.ToUInt32(st, 28));
    }

    [Fact]
    public void SendImage_JpegAndPng_CountFrames_PowerOff_Halts()
    {
        var (t, d) = Opened();
        Assert.True(t.SendImage(Img, false));
        Assert.Equal(1, d.JpegFrames);
        Assert.Equal(16, d.LastFrame.Length);
        Assert.Equal(0xFF, d.LastFrame[0]);
        Assert.True(t.SendImage(Img, true));
        Assert.Equal(2, d.PngFrames);
        Assert.Equal(16, d.LastFrame.Length);
        Assert.Equal(0x89, d.LastFrame[0]);

        Assert.True(t.PowerOff());
        Assert.Equal(0, d.Backlight);
        Assert.Equal(60, d.StoredBrightness);
        Assert.True(d.Halted);
        var count = d.OpLog.Count;
        Assert.True(d.Write(Packet(0x0e, pt => pt[8] = 30), 1000));
        Assert.Empty(d.Read(512, 1000));
        Assert.Equal(count, d.OpLog.Count);
        Assert.Equal(0, d.Backlight);
    }

    // T133 slice 1: IDeviceFileLink on Transport207 (S38 ops 0x64, 0x26, 0x27).
    private sealed class FailAfterDevice : IBulkDevice, IBulkEndpoint
    {
        private readonly FakeDisplay207 _inner;
        public int WritesLeft = int.MaxValue;
        public FailAfterDevice(FakeDisplay207 inner) => _inner = inner;
        public bool Open() => _inner.Open();
        public void Close() => _inner.Close();
        public IBulkEndpoint? Endpoint => _inner.Endpoint == null ? null : this;
        public bool Write(byte[] data, int timeoutMs) => WritesLeft-- > 0 && _inner.Endpoint!.Write(data, timeoutMs);
        public byte[] Read(int length, int timeoutMs) => _inner.Endpoint!.Read(length, timeoutMs);
    }

    private static int Be(byte[] h, int off) => (h[off] << 24) | (h[off + 1] << 16) | (h[off + 2] << 8) | h[off + 3];

    [Fact]
    public void T133_Transport207_is_IDeviceFileLink()
    {
        var (t, _) = Opened();
        Assert.NotNull(LinkSeams.Find<IDeviceFileLink>(t));
        Assert.True(((object)t) is IDeviceFileLink);
    }

    [Fact]
    public async Task T133_ReadStorage_maps_op64_to_Sd()
    {
        var (t, d) = Opened();
        d.StorageTotalKiB = 8000000;
        d.StorageAvailKiB = 3000000;
        var n = d.OpLog.Count;
        var info = await ((IDeviceFileLink)(object)t).ReadStorageAsync(CancellationToken.None);
        Assert.NotNull(info);
        Assert.Equal(8000000L, info!.SdTotal);
        Assert.Equal(5000000L, info.SdUsed);
        Assert.Equal(3000000L, info.SdFree);
        Assert.Equal(0L, info.InternalTotal + info.InternalUsed + info.InternalFree);
        Assert.Equal(new byte[] { 0x64 }, d.OpLog.Skip(n).ToArray());
    }

    [Fact]
    public async Task T133_Upload_small_file_sends_26_then_27_close()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        var r = await ((IDeviceFileLink)(object)t).UploadAsync("/m/a.bin", new byte[] { 1, 2, 3, 4 }, CancellationToken.None);
        Assert.Equal(DeviceFileOutcome.Ok, r);
        Assert.Equal(new byte[] { 0x26, 0x27, 0x62 }, d.OpLog.Skip(n).ToArray());
        Assert.Equal(8, Be(d.Requests[n], 8));
        Assert.Equal("/m/a.bin", System.Text.Encoding.ASCII.GetString(d.Requests[n], 16, 8));
        Assert.Equal(4, Be(d.Requests[n + 1], 8));
        Assert.Equal(4, Be(d.Requests[n + 1], 12));
        Assert.Equal(1, d.Requests[n + 1][16]);
    }

    [Fact]
    public async Task T133_Upload_large_file_chunks_at_MaxPayload()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        var data = new byte[2 * 1048576 + 5];
        var r = await ((IDeviceFileLink)(object)t).UploadAsync("/m/a.bin", data, CancellationToken.None);
        Assert.Equal(DeviceFileOutcome.Ok, r);
        Assert.Equal(new byte[] { 0x26, 0x27, 0x27, 0x27, 0x62 }, d.OpLog.Skip(n).ToArray());
        var rs = new[] { Be(d.Requests[n + 1], 8), Be(d.Requests[n + 2], 8), Be(d.Requests[n + 3], 8) };
        Assert.Equal(new[] { 1048576, 1048576, 5 }, rs);
        Assert.Equal(new byte[] { 0, 0, 1 }, new[] { d.Requests[n + 1][16], d.Requests[n + 2][16], d.Requests[n + 3][16] });
        Assert.Equal(data.Length, rs.Sum());
    }

    [Fact]
    public async Task T133_Upload_empty_and_exact_boundary()
    {
        var (t, d) = Opened();
        var link = (IDeviceFileLink)(object)t;
        var n = d.OpLog.Count;
        Assert.Equal(DeviceFileOutcome.Ok, await link.UploadAsync("/m/a.bin", Array.Empty<byte>(), CancellationToken.None));
        Assert.Equal(new byte[] { 0x26, 0x27, 0x62 }, d.OpLog.Skip(n).ToArray());
        Assert.Equal(0, Be(d.Requests[n + 1], 8));
        Assert.Equal(1, d.Requests[n + 1][16]);
        n = d.OpLog.Count;
        Assert.Equal(DeviceFileOutcome.Ok, await link.UploadAsync("/m/a.bin", new byte[1048576], CancellationToken.None));
        Assert.Equal(new byte[] { 0x26, 0x27, 0x62 }, d.OpLog.Skip(n).ToArray());
        Assert.Equal(1048576, Be(d.Requests[n + 1], 8));
        Assert.Equal(1, d.Requests[n + 1][16]);
    }

    [Fact]
    public async Task T133_Upload_bad_path_CreateFailed()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        var r = await ((IDeviceFileLink)(object)t).UploadAsync("", new byte[] { 1 }, CancellationToken.None);
        Assert.Equal(DeviceFileOutcome.CreateFailed, r);
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T133_Upload_cancelled_before_start_sends_nothing()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ((IDeviceFileLink)(object)t).UploadAsync("/m/a.bin", new byte[] { 1 }, cts.Token));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T133_Upload_write_failure_Failed()
    {
        var d = new FakeDisplay207();
        var dev = new FailAfterDevice(d);
        var t = new Transport207(dev, new NoDelay(), new FakeJpeg(), new FakePng(), 0x0080, new FrameDeviceSettings(), new FixedClock());
        Assert.True(t.Open());
        dev.WritesLeft = 1;
        var r = await ((IDeviceFileLink)(object)t).UploadAsync("/m/a.bin", new byte[] { 1, 2 }, CancellationToken.None);
        Assert.Equal(DeviceFileOutcome.Failed, r);
        Assert.Equal(0x26, d.OpLog[^1]);
    }

    [Fact]
    public async Task T142_PlayImage_sends_0x71_with_BE_length_and_path()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        Assert.True(await ((IDeviceFileLink)(object)t).PlayImageAsync("/m/a.bin", CancellationToken.None));
        Assert.Equal(new byte[] { 0x71 }, d.OpLog.Skip(n).ToArray());
        Assert.Equal(0x71, d.Requests[n][0]);
        Assert.Equal(8, Be(d.Requests[n], 8));
        Assert.Equal("/m/a.bin", System.Text.Encoding.ASCII.GetString(d.Requests[n], 16, 8));
    }

    [Fact]
    public async Task T142_PlayImage_empty_or_oversize_path_false_and_not_sent()
    {
        var (t, d) = Opened();
        var link = (IDeviceFileLink)(object)t;
        var n = d.OpLog.Count;
        Assert.False(await link.PlayImageAsync("", CancellationToken.None));
        Assert.False(await link.PlayImageAsync(new string('a', 485), CancellationToken.None));
        Assert.Equal(n, d.OpLog.Count);
        Assert.True(await link.PlayImageAsync(new string('a', 484), CancellationToken.None));
        Assert.Equal(n + 1, d.OpLog.Count);
    }

    [Fact]
    public async Task T142_PlayImage_cancelled_throws_and_not_sent()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ((IDeviceFileLink)(object)t).PlayImageAsync("/m/a.bin", cts.Token));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T142_PlayImage_halted_device_false()
    {
        var (t, d) = Opened();
        t.PowerOff();
        Assert.True(d.Halted);
        Assert.False(await ((IDeviceFileLink)(object)t).PlayImageAsync("/m/a.bin", CancellationToken.None));
    }

    private static void PutBe(byte[] b, int off, int v)
    {
        b[off] = (byte)(v >> 24);
        b[off + 1] = (byte)(v >> 16);
        b[off + 2] = (byte)(v >> 8);
        b[off + 3] = (byte)v;
    }

    private static byte[] OpenPkt(string path) => Packet(0x26, h =>
    {
        var p = System.Text.Encoding.UTF8.GetBytes(path);
        PutBe(h, 8, p.Length);
        p.CopyTo(h, 16);
    });

    private static byte[] WritePkt(byte[] raw, int w, bool close) => Packet(0x27, h =>
    {
        PutBe(h, 8, raw.Length);
        PutBe(h, 12, w);
        h[16] = (byte)(close ? 1 : 0);
    }, raw);

    private static int SizeOf(FakeDisplay207 d, string path)
    {
        var r = Send(d, Packet(0x62, h =>
        {
            var p = System.Text.Encoding.UTF8.GetBytes(path);
            PutBe(h, 8, p.Length);
            p.CopyTo(h, 16);
        }));
        return BitConverter.ToInt32(r, 8);
    }

    [Fact]
    public async Task T137_Upload_lands_byte_exact_multichunk()
    {
        var (t, d) = Opened();
        var data = new byte[1048576 + 7];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 31 + 7);
        var r = await ((IDeviceFileLink)(object)t).UploadAsync("/m/a.bin", data, CancellationToken.None);
        Assert.Equal(DeviceFileOutcome.Ok, r);
        Assert.Equal(data, d.Files["/m/a.bin"]);
        Assert.Equal(data.Length, SizeOf(d, "/m/a.bin"));
        Assert.Equal(0, SizeOf(d, "/m/none.bin"));
    }

    [Fact]
    public void T137_Reopen_truncates_and_W_below_R_writes_only_W()
    {
        var d = new FakeDisplay207();
        Send(d, OpenPkt("/m/b.bin"));
        Send(d, WritePkt(new byte[] { 1, 2, 3, 4, 5 }, 3, true));
        Assert.Equal(new byte[] { 1, 2, 3 }, d.Files["/m/b.bin"]);
        Send(d, OpenPkt("/m/b.bin"));
        Assert.Empty(d.Files["/m/b.bin"]);
    }

    [Fact]
    public void T137_Write_without_open_handle_is_logged_not_stored()
    {
        var d = new FakeDisplay207();
        var rep = Send(d, WritePkt(new byte[] { 9, 9 }, 2, false));
        AssertDefaultReply(0x27, rep);
        Assert.Equal(new byte[] { 0x27 }, d.OpLog.ToArray());
        Assert.Empty(d.Files);
        Send(d, OpenPkt("/m/c.bin"));
        Send(d, WritePkt(new byte[] { 1 }, 1, true));
        Send(d, WritePkt(new byte[] { 2 }, 1, false));
        Assert.Equal(new byte[] { 1 }, d.Files["/m/c.bin"]);
    }

    [Fact]
    public void T137_Second_open_drops_previous_handle()
    {
        var d = new FakeDisplay207();
        Send(d, OpenPkt("/m/x.bin"));
        Send(d, OpenPkt("/m/y.bin"));
        Send(d, WritePkt(new byte[] { 5 }, 1, true));
        Assert.Empty(d.Files["/m/x.bin"]);
        Assert.Equal(new byte[] { 5 }, d.Files["/m/y.bin"]);
    }

    private sealed class MangleDevice : IBulkDevice, IBulkEndpoint
    {
        private readonly FakeDisplay207 _inner;
        public Func<byte[], byte[]>? Mangle;
        public MangleDevice(FakeDisplay207 inner) => _inner = inner;
        public bool Open() => _inner.Open();
        public void Close() => _inner.Close();
        public IBulkEndpoint? Endpoint => _inner.Endpoint == null ? null : this;
        public bool Write(byte[] data, int timeoutMs) => _inner.Endpoint!.Write(data, timeoutMs);
        public byte[] Read(int length, int timeoutMs)
        {
            var r = _inner.Endpoint!.Read(length, timeoutMs);
            return Mangle == null ? r : Mangle(r);
        }
    }

    private static (IDeviceFileLink L, FakeDisplay207 D, MangleDevice M) Mangled()
    {
        var d = new FakeDisplay207();
        var m = new MangleDevice(d);
        var t = new Transport207(m, new NoDelay(), new FakeJpeg(), new FakePng(), 0x0080, new FrameDeviceSettings(), new FixedClock());
        Assert.True(t.Open());
        return (t, d, m);
    }

    [Fact]
    public async Task T138_Size_sends_62_and_returns_LE_size()
    {
        var (t, d) = Opened();
        var link = (IDeviceFileLink)(object)t;
        Assert.Equal(DeviceFileOutcome.Ok, await link.UploadAsync("/m/s.bin", new byte[300], CancellationToken.None));
        var n = d.OpLog.Count;
        Assert.Equal(300L, await link.SizeAsync("/m/s.bin", CancellationToken.None));
        Assert.Equal(0L, await link.SizeAsync("/m/none.bin", CancellationToken.None));
        Assert.Equal(new byte[] { 0x62, 0x62 }, d.OpLog.Skip(n).ToArray());
        Assert.Equal(8, Be(d.Requests[n], 8));
        Assert.Equal("/m/s.bin", System.Text.Encoding.ASCII.GetString(d.Requests[n], 16, 8));
    }

    [Fact]
    public async Task T138_Size_short_or_failed_reply_is_zero()
    {
        var (l, _, m) = Mangled();
        Assert.Equal(DeviceFileOutcome.Ok, await l.UploadAsync("/m/s.bin", new byte[300], CancellationToken.None));
        m.Mangle = r => r[0] == 0x62 ? r[..10] : r;
        Assert.Equal(0L, await l.SizeAsync("/m/s.bin", CancellationToken.None));
        m.Mangle = r => Array.Empty<byte>();
        Assert.Equal(0L, await l.SizeAsync("/m/s.bin", CancellationToken.None));
    }

    [Fact]
    public async Task T143_Empty_upload_with_failed_size_reply_is_not_Ok()
    {
        var (l, _, m) = Mangled();
        m.Mangle = r => r[0] == 0x62 ? Array.Empty<byte>() : r;
        var r = await l.UploadAsync("/m/e.bin", Array.Empty<byte>(), CancellationToken.None);
        Assert.NotEqual(DeviceFileOutcome.Ok, r);
    }

    [Fact]
    public async Task T143_Cancel_between_chunks_stops_upload_and_closes_handle()
    {
        var (t, d) = Opened();
        using var cts = new CancellationTokenSource();
        var m = new MangleDevice(d);
        var tr = new Transport207(m, new NoDelay(), new FakeJpeg(), new FakePng(), 0x0080, new FrameDeviceSettings(), new FixedClock());
        Assert.True(tr.Open());
        m.Mangle = r =>
        {
            if (r[0] == 0x27) cts.Cancel();
            return r;
        };
        var n = d.OpLog.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ((IDeviceFileLink)(object)tr).UploadAsync("/m/c.bin", new byte[2 * 1048576 + 1], cts.Token));
        Assert.Equal(1, d.OpLog.Skip(n).Count(b => b == 0x27));
        Assert.False(tr.UploadChunk(new byte[] { 1 }, true));
    }

    [Fact]
    public async Task T138_Upload_checks_size_after_last_chunk()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        var data = new byte[] { 9, 8, 7 };
        Assert.Equal(DeviceFileOutcome.Ok, await ((IDeviceFileLink)(object)t).UploadAsync("/m/u.bin", data, CancellationToken.None));
        Assert.Equal(new byte[] { 0x26, 0x27, 0x62 }, d.OpLog.Skip(n).ToArray());
        Assert.Equal(data, d.Files["/m/u.bin"]);
    }

    [Fact]
    public async Task T138_Upload_wrong_reported_size_is_SizeMismatch()
    {
        var (l, _, m) = Mangled();
        m.Mangle = r =>
        {
            if (r[0] == 0x62) r[8]++;
            return r;
        };
        Assert.Equal(DeviceFileOutcome.SizeMismatch, await l.UploadAsync("/m/u.bin", new byte[] { 1, 2, 3 }, CancellationToken.None));
    }

    [Fact]
    public async Task T138_ReadStorage_short_reply_is_null()
    {
        var (l, _, m) = Mangled();
        m.Mangle = r => r[0] == 0x64 ? r[..16] : r;
        Assert.Null(await l.ReadStorageAsync(CancellationToken.None));
    }

    private static byte[] PathPkt(byte op, string path) => Packet(op, h =>
    {
        var p = System.Text.Encoding.UTF8.GetBytes(path);
        PutBe(h, 8, p.Length);
        p.CopyTo(h, 16);
    });

    private static void Seed(FakeDisplay207 d, params string[] paths)
    {
        foreach (var p in paths)
        {
            Send(d, OpenPkt(p));
            Send(d, WritePkt(new byte[] { 1 }, 1, true));
        }
    }

    private static string ListText(FakeDisplay207 d, string path)
    {
        var all = new byte[0x2800];
        for (int k = 0; k < 20; k++) Send(d, PathPkt(0x63, path)).CopyTo(all, k * 512);
        int n = Array.IndexOf(all, (byte)0);
        return System.Text.Encoding.ASCII.GetString(all, 0, n < 0 ? all.Length : n);
    }

    [Fact]
    public void T139A_Delete_file_removes_only_that_file()
    {
        var d = new FakeDisplay207();
        Seed(d, "/m/a.bin", "/m/b.bin");
        AssertDefaultReply(0x2a, Send(d, PathPkt(0x2a, "/m/a.bin")));
        Assert.Equal(new[] { "/m/b.bin" }, d.Files.Keys.ToArray());
    }

    [Fact]
    public void T139A_Delete_dir_is_recursive_node_stays()
    {
        var d = new FakeDisplay207();
        Seed(d, "/m/d/x", "/m/d/s/y");
        AssertDefaultReply(0x2a, Send(d, PathPkt(0x2a, "/m/d")));
        Assert.DoesNotContain(d.Files.Keys, k => k.StartsWith("/m/d/"));
        Assert.Contains("/m/d", d.Dirs);
        Assert.Equal("result:dir:file:", ListText(d, "/m/d"));
    }

    [Fact]
    public void T139A_Delete_missing_is_noop_default_reply()
    {
        var d = new FakeDisplay207();
        Seed(d, "/m/a.bin");
        AssertDefaultReply(0x2a, Send(d, PathPkt(0x2a, "/m/none")));
        Assert.Single(d.Files);
    }

    [Fact]
    public void T139A_List_reply_is_headerless_512()
    {
        var d = new FakeDisplay207();
        Seed(d, "/m/a.bin", "/m/b.bin", "/m/s/z");
        var r = Send(d, PathPkt(0x63, "/m"));
        Assert.Equal(512, r.Length);
        var exp = "result:dir:s/file:a.bin/b.bin/";
        Assert.Equal(exp, System.Text.Encoding.ASCII.GetString(r, 0, exp.Length));
        Assert.All(r.Skip(exp.Length), b => Assert.Equal(0, b));
        Assert.Equal((byte)'e', r[1]);
    }

    [Fact]
    public void T139A_List_slices_advance_and_wrap()
    {
        var d = new FakeDisplay207();
        var names = Enumerable.Range(1, 39).Select(i => "file" + i.ToString("D8")).ToArray();
        Seed(d, names.Select(n => "/m/" + n).ToArray());
        var full = new byte[0x2800];
        System.Text.Encoding.ASCII.GetBytes("result:dir:file:" + string.Concat(names.Select(n => n + "/"))).CopyTo(full, 0);
        for (int k = 0; k < 20; k++)
        {
            var r = Send(d, PathPkt(0x63, k == 0 ? "/m" : "/other"));
            Assert.Equal(full.Skip(k * 512).Take(512).ToArray(), r);
            Assert.Equal((k + 1) * 512 % 0x2800, d.ListOffset);
        }
        Assert.Equal(full.Take(512).ToArray(), Send(d, PathPkt(0x63, "/m")));
        Assert.Equal(512, d.ListOffset);
    }

    [Fact]
    public void T139A_List_missing_dir_creates_it()
    {
        var d = new FakeDisplay207();
        Assert.Equal("result:nodir-createdone", ListText(d, "/m/new"));
        Assert.Contains("/m/new", d.Dirs);
        var e = new FakeDisplay207 { MkdirFails = true };
        Assert.Equal("result:nodir-createfailed", ListText(e, "/m/new"));
        Assert.DoesNotContain("/m/new", e.Dirs);
    }

    [Fact]
    public void T139A_List_truncates_part_at_0x200()
    {
        var d = new FakeDisplay207();
        var names = Enumerable.Range(1, 60).Select(i => "name" + i.ToString("D6")).ToArray();
        Seed(d, names.Select(n => "/m/" + n).ToArray());
        Assert.Equal("result:dir:file:" + string.Concat(names.Take(46).Select(n => n + "/")), ListText(d, "/m"));
    }

    [Fact]
    public void T139A_List_empty_dir_and_dot_names()
    {
        var d = new FakeDisplay207();
        ListText(d, "/m/e");
        Assert.Equal("result:dir:file:", ListText(d, "/m/e"));
    }

    // T140 slice B: Transport207 DeleteAsync (0x2a) and ListAsync (0x63, 20 slices).
    private static IDeviceFileLink Link(Transport207 t) => (IDeviceFileLink)(object)t;

    private static async Task SeedViaUpload(Transport207 t, params string[] paths)
    {
        foreach (var p in paths)
            Assert.Equal(DeviceFileOutcome.Ok, await Link(t).UploadAsync(p, new byte[] { 1 }, CancellationToken.None));
    }

    private static int Count63(FakeDisplay207 d, int from) => d.OpLog.Skip(from).Count(o => o == 0x63);

    [Fact]
    public async Task T139B_Delete_file_sends_2a_and_removes()
    {
        var (t, d) = Opened();
        await SeedViaUpload(t, "/m/a.bin");
        var n = d.OpLog.Count;
        Assert.True(await Link(t).DeleteAsync("/m/a.bin", CancellationToken.None));
        Assert.Equal(new byte[] { 0x2a }, d.OpLog.Skip(n).ToArray());
        var h = d.Requests[n];
        Assert.Equal(new byte[] { 0, 0, 0, 8 }, h.Skip(8).Take(4).ToArray());
        Assert.Equal("/m/a.bin", System.Text.Encoding.ASCII.GetString(h, 16, 8));
        Assert.DoesNotContain("/m/a.bin", d.Files.Keys);
    }

    [Fact]
    public async Task T139B_Delete_dir_recursive_keeps_node()
    {
        var (t, d) = Opened();
        await SeedViaUpload(t, "/m/d/x", "/m/d/s/y");
        Assert.True(await Link(t).DeleteAsync("/m/d", CancellationToken.None));
        Assert.DoesNotContain(d.Files.Keys, k => k.StartsWith("/m/d"));
        var l = await Link(t).ListAsync("/m/d", CancellationToken.None);
        Assert.NotNull(l);
        Assert.Empty(l!);
    }

    [Fact]
    public async Task T139B_Delete_missing_still_true_acked()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        Assert.True(await Link(t).DeleteAsync("/m/none", CancellationToken.None));
        Assert.Equal(new byte[] { 0x2a }, d.OpLog.Skip(n).ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("485")]
    public async Task T139B_Delete_bad_path_sends_nothing(string kind)
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        var path = kind == "485" ? "/" + new string('a', 484) : "";
        Assert.False(await Link(t).DeleteAsync(path, CancellationToken.None));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T139B_Delete_no_reply_false()
    {
        var d = new FakeDisplay207();
        var dev = new FailAfterDevice(d);
        var t = new Transport207(dev, new NoDelay(), new FakeJpeg(), new FakePng(), 0x0080, new FrameDeviceSettings(), new FixedClock());
        Assert.True(t.Open());
        dev.WritesLeft = 0;
        Assert.False(await Link(t).DeleteAsync("/m/a.bin", CancellationToken.None));
    }

    [Fact]
    public async Task T139B_List_returns_file_names_sends_20_ops_0x63()
    {
        var (t, d) = Opened();
        await SeedViaUpload(t, "/m/a.bin", "/m/b.bin", "/m/s/z");
        var n = d.OpLog.Count;
        var l = await Link(t).ListAsync("/m", CancellationToken.None);
        Assert.NotNull(l);
        Assert.Equal(new[] { "a.bin", "b.bin" }, l!.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal(Enumerable.Repeat((byte)0x63, 20).ToArray(), d.OpLog.Skip(n).ToArray());
        Assert.Equal(0, d.ListOffset);
        for (int i = n; i < n + 20; i++)
            Assert.Equal(new byte[] { 0, 0, 0, 2 }, d.Requests[i].Skip(8).Take(4).ToArray());
    }

    [Fact]
    public async Task T139B_List_multi_slice_39_files()
    {
        var (t, d) = Opened();
        var names = Enumerable.Range(0, 39).Select(i => $"file{i:D3}.bin0").ToArray();
        Seed(d, names.Select(x => "/m/" + x).ToArray());
        var l = await Link(t).ListAsync("/m", CancellationToken.None);
        Assert.NotNull(l);
        Assert.Equal(names.OrderBy(x => x, StringComparer.Ordinal), l!.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public async Task T139B_List_two_consecutive_lists_stay_aligned()
    {
        var (t, d) = Opened();
        Seed(d, "/m/a.bin", "/n/b.bin");
        Assert.Equal(new[] { "a.bin" }, await Link(t).ListAsync("/m", CancellationToken.None));
        Assert.Equal(new[] { "b.bin" }, await Link(t).ListAsync("/n", CancellationToken.None));
        Assert.Equal(0, d.ListOffset);
    }

    [Fact]
    public async Task T139B_List_missing_dir_empty_and_created()
    {
        var (t, d) = Opened();
        var l = await Link(t).ListAsync("/m/new", CancellationToken.None);
        Assert.NotNull(l);
        Assert.Empty(l!);
        Assert.Contains("/m/new", d.Dirs);
        d.MkdirFails = true;
        Assert.Null(await Link(t).ListAsync("/m/x", CancellationToken.None));
    }

    [Fact]
    public async Task T139B_List_short_slice_drains_remaining_then_null()
    {
        var (l, d, m) = Mangled();
        Seed(d, "/m/a.bin");
        var n = d.OpLog.Count;
        int reads = 0;
        m.Mangle = r => ++reads == 3 ? r[..100] : r;
        Assert.Null(await l.ListAsync("/m", CancellationToken.None));
        Assert.Equal(20, Count63(d, n));
        Assert.Equal(0, d.ListOffset);
        m.Mangle = null;
        Assert.Equal(new[] { "a.bin" }, await l.ListAsync("/m", CancellationToken.None));
    }

    [Fact]
    public async Task T139B_List_io_failure_stops_early()
    {
        var d = new FakeDisplay207();
        var dev = new FailAfterDevice(d);
        var t = new Transport207(dev, new NoDelay(), new FakeJpeg(), new FakePng(), 0x0080, new FrameDeviceSettings(), new FixedClock());
        Assert.True(t.Open());
        var n = d.OpLog.Count;
        dev.WritesLeft = 3;
        Assert.Null(await Link(t).ListAsync("/m", CancellationToken.None));
        Assert.Equal(3, Count63(d, n));
    }

    [Theory]
    [InlineData("")]
    [InlineData("485")]
    public async Task T139B_List_bad_path_sends_nothing(string kind)
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        var path = kind == "485" ? "/" + new string('a', 484) : "";
        Assert.Null(await Link(t).ListAsync(path, CancellationToken.None));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T139B_List_cancelled_throws_and_sends_nothing()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Link(t).ListAsync("/m", cts.Token));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T139B_List_concurrent_keeps_slices_contiguous()
    {
        var (t, d) = Opened();
        Seed(d, "/m/a.bin", "/n/b.bin");
        var r = await Task.WhenAll(
            Link(t).ListAsync("/m", CancellationToken.None),
            Link(t).ListAsync("/n", CancellationToken.None));
        Assert.Equal(new[] { "a.bin" }, r[0]);
        Assert.Equal(new[] { "b.bin" }, r[1]);
    }

    // T134 slice A: fake play state 0x6e/0x6f/0x70 (S38 :31-33).
    private static FakeDisplay207 WithFile(string path)
    {
        var d = new FakeDisplay207();
        Send(d, OpenPkt(path));
        Send(d, WritePkt(new byte[] { 1, 2, 3, 4 }, 4, true));
        return d;
    }

    private static int Pf(FakeDisplay207 d) => Send(d, Packet(0x70))[8];

    [Fact]
    public void T134A_Play_existing_file_sets_playing()
    {
        var d = WithFile("/m/v.h264");
        AssertDefaultReply(0x6e, Send(d, PathPkt(0x6e, "/m/v.h264")));
        Assert.True(d.Playing);
        Assert.Equal("/m/v.h264", d.PlayPath);
    }

    [Fact]
    public void T134A_Play_missing_file_stays_idle()
    {
        var d = new FakeDisplay207();
        AssertDefaultReply(0x6e, Send(d, PathPkt(0x6e, "/m/none.h264")));
        Assert.False(d.Playing);
        Assert.Equal(0, Pf(d));
    }

    [Fact]
    public void T134A_Play_while_playing_is_ignored()
    {
        var d = WithFile("/m/v.h264");
        Send(d, OpenPkt("/m/w.h264"));
        Send(d, WritePkt(new byte[] { 5 }, 1, true));
        Send(d, PathPkt(0x6e, "/m/v.h264"));
        AssertDefaultReply(0x6e, Send(d, PathPkt(0x6e, "/m/w.h264")));
        Assert.Equal("/m/v.h264", d.PlayPath);
        Assert.Equal(1, d.IgnoredPlayCount);
    }

    [Fact]
    public void T134A_Stop_then_poll_falls_after_n_polls()
    {
        var d = WithFile("/m/v.h264");
        Send(d, PathPkt(0x6e, "/m/v.h264"));
        AssertDefaultReply(0x6f, Send(d, Packet(0x6f)));
        Assert.Equal(1, Pf(d));
        Assert.Equal(1, Pf(d));
        Assert.Equal(0, Pf(d));
        Assert.False(d.Playing);
    }

    [Fact]
    public void T134A_Stop_idle_is_noop()
    {
        var d = new FakeDisplay207();
        AssertDefaultReply(0x6f, Send(d, Packet(0x6f)));
        Assert.False(d.Playing);
        Assert.Equal(0, Pf(d));
    }

    [Fact]
    public void T134A_Stop_never_completes_with_MaxValue()
    {
        var d = WithFile("/m/v.h264");
        d.StopPollsToZero = int.MaxValue;
        Send(d, PathPkt(0x6e, "/m/v.h264"));
        Send(d, Packet(0x6f));
        for (var i = 0; i < 50; i++) Assert.Equal(1, Pf(d));
        Assert.True(d.Playing);
    }

    private sealed class CountingDelay : IDelay
    {
        public int Sum;
        public Action? OnSleep;
        public void Sleep(int ms)
        {
            Sum += ms;
            OnSleep?.Invoke();
        }
    }

    private static (Transport207 T, FakeDisplay207 D, CountingDelay Dl) OpenedCounting()
    {
        var d = new FakeDisplay207();
        var dl = new CountingDelay();
        var t = new Transport207(d, dl, new FakeJpeg(), new FakePng(), 0x0080, new FrameDeviceSettings(), new FixedClock());
        Assert.True(t.Open());
        return (t, d, dl);
    }

    private static async Task Upload(Transport207 t, string path) =>
        Assert.Equal(DeviceFileOutcome.Ok, await ((IDeviceFileLink)(object)t).UploadAsync(path, new byte[] { 1, 2, 3, 4 }, CancellationToken.None));

    [Fact]
    public void T134B_Transport207_is_IDeviceVideoStartLink()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        var seam = LinkSeams.Find<IDeviceVideoStartLink>(t);
        Assert.NotNull(seam);
        Assert.True(seam!.PrepareVideoStart(0, 0));
        Assert.True(seam.FramesReady());
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T134B_Play_idle_sends_0x70_then_0x6e_and_plays()
    {
        var (t, d) = Opened();
        await Upload(t, "/m/v.h264");
        var n = d.OpLog.Count;
        Assert.True(await ((IDeviceFileLink)(object)t).PlayVideoAsync("/m/v.h264", false, CancellationToken.None));
        Assert.Equal(new byte[] { 0x70, 0x6e, 0x70 }, d.OpLog.Skip(n).ToArray());
        Assert.True(d.Playing);
        Assert.Equal("/m/v.h264", d.PlayPath);
    }

    [Fact]
    public async Task T134B_Play_while_playing_sends_stop_polls_then_play()
    {
        var (t, d) = Opened();
        await Upload(t, "/m/v.h264");
        await Upload(t, "/m/w.h264");
        var link = (IDeviceFileLink)(object)t;
        Assert.True(await link.PlayVideoAsync("/m/v.h264", false, CancellationToken.None));
        var n = d.OpLog.Count;
        Assert.True(await link.PlayVideoAsync("/m/w.h264", false, CancellationToken.None));
        var log = d.OpLog.Skip(n).ToList();
        int stop = log.IndexOf(0x6f);
        int play = log.IndexOf(0x6e);
        Assert.True(stop >= 0 && play > stop);
        Assert.True(log.Skip(stop).Take(play - stop).Count(b => b == 0x70) >= 2);
        Assert.Equal("/m/w.h264", d.PlayPath);
        Assert.Equal(0, d.IgnoredPlayCount);
    }

    [Fact]
    public async Task T134B_Play_stop_never_completes_bounded_false()
    {
        var (t, d, dl) = OpenedCounting();
        await Upload(t, "/m/v.h264");
        var link = (IDeviceFileLink)(object)t;
        Assert.True(await link.PlayVideoAsync("/m/v.h264", false, CancellationToken.None));
        d.StopPollsToZero = int.MaxValue;
        dl.Sum = 0;
        var n = d.OpLog.Count;
        Assert.False(await link.PlayVideoAsync("/m/v.h264", false, CancellationToken.None));
        var log = d.OpLog.Skip(n).ToList();
        Assert.Equal(1, log.IndexOf(0x6f));
        Assert.Equal(20, log.Skip(2).Count(b => b == 0x70));
        Assert.DoesNotContain((byte)0x6e, log);
        Assert.Equal(19 * 400, dl.Sum);
    }

    [Fact]
    public async Task T134B_Play_missing_file_false_after_bounded_confirm()
    {
        var (t, d, dl) = OpenedCounting();
        dl.Sum = 0;
        var n = d.OpLog.Count;
        Assert.False(await ((IDeviceFileLink)(object)t).PlayVideoAsync("/m/none.h264", false, CancellationToken.None));
        var log = d.OpLog.Skip(n).ToList();
        Assert.Contains((byte)0x6e, log);
        Assert.Equal(10, log.Skip(log.IndexOf(0x6e) + 1).Count(b => b == 0x70));
        Assert.Equal(9 * 200, dl.Sum);
        Assert.False(d.Playing);
    }

    [Theory]
    [InlineData("")]
    [InlineData("485")]
    public async Task T134B_Play_bad_path_sends_nothing(string kind)
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        var path = kind == "" ? "" : "/" + new string('a', 484);
        Assert.False(await ((IDeviceFileLink)(object)t).PlayVideoAsync(path, false, CancellationToken.None));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T134B_Play_no_reply_false()
    {
        var (t, d) = Opened();
        Assert.True(t.PowerOff());
        Assert.True(d.Halted);
        Assert.False(await ((IDeviceFileLink)(object)t).PlayVideoAsync("/m/v.h264", false, CancellationToken.None));
    }

    [Fact]
    public async Task T134B_Play_cancelled_throws_and_sends_nothing()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ((IDeviceFileLink)(object)t).PlayVideoAsync("/m/v.h264", false, cts.Token));
        Assert.Equal(n, d.OpLog.Count);
    }

    [Fact]
    public async Task T134B_Play_cancel_during_stop_poll_sends_no_0x6e()
    {
        var (t, d, dl) = OpenedCounting();
        await Upload(t, "/m/v.h264");
        var link = (IDeviceFileLink)(object)t;
        Assert.True(await link.PlayVideoAsync("/m/v.h264", false, CancellationToken.None));
        d.StopPollsToZero = int.MaxValue;
        using var cts = new CancellationTokenSource();
        dl.OnSleep = cts.Cancel;
        var n = d.OpLog.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => link.PlayVideoAsync("/m/v.h264", false, cts.Token));
        Assert.DoesNotContain((byte)0x6e, d.OpLog.Skip(n));
    }

    [Fact]
    public async Task T134B_Stop_idle_sends_only_0x70_true()
    {
        var (t, d) = Opened();
        var n = d.OpLog.Count;
        Assert.True(await ((IDeviceFileLink)(object)t).StopAsync(CancellationToken.None));
        Assert.Equal(new byte[] { 0x70 }, d.OpLog.Skip(n).ToArray());
    }

    [Fact]
    public async Task T134B_Stop_playing_sends_0x6f_polls_true()
    {
        var (t, d) = Opened();
        await Upload(t, "/m/v.h264");
        var link = (IDeviceFileLink)(object)t;
        Assert.True(await link.PlayVideoAsync("/m/v.h264", false, CancellationToken.None));
        var n = d.OpLog.Count;
        Assert.True(await link.StopAsync(CancellationToken.None));
        var log = d.OpLog.Skip(n).ToList();
        Assert.Equal(new byte[] { 0x70, 0x6f }, log.Take(2).ToArray());
        Assert.True(log.Skip(2).Count(b => b == 0x70) >= 1);
        Assert.False(d.Playing);
    }

    [Fact]
    public async Task T134B_Stop_never_completes_false()
    {
        var (t, d) = Opened();
        await Upload(t, "/m/v.h264");
        var link = (IDeviceFileLink)(object)t;
        Assert.True(await link.PlayVideoAsync("/m/v.h264", false, CancellationToken.None));
        d.StopPollsToZero = int.MaxValue;
        var n = d.OpLog.Count;
        Assert.False(await link.StopAsync(CancellationToken.None));
        Assert.Equal(20, d.OpLog.Skip(n + 2).Count(b => b == 0x70));
        Assert.True(d.Playing);
    }
}
