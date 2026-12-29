// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 5.1-5.5 device file ops on the serial transport (RED: IDeviceFileLink / DeviceFileOutcome / StorageInfo do not exist yet).
// Fake ports only: scripted replies, recorded writes, recorded read timeouts. Never real hardware.
public class S01FileOpsTests
{
    private const string UdiskPath = "/mnt/UDISK/video/clip.mp4";
    private const string SdPath = "/mnt/SDCARD/video/clip.mp4";
    private const string Storage = "4000-1000-3000-2000-100-1900";

    private static readonly PanelProfile WideGate = new("88inch", 0, 0, 1920, 480, false, true);

    // Fake ISerialPort: replies are dequeued per Read (empty = timeout). Every Write and Read timeout is recorded.
    private sealed class ScriptedFilePort : ISerialPort
    {
        public List<byte[]> Writes { get; } = new();
        public List<int> ReadTimeouts { get; } = new();
        public Queue<string> Replies { get; } = new();

        // Left-over input already pending on the port; a real port hands it out before any new reply.
        public Queue<string> Stale { get; } = new();

        public bool Open(SerialPortSettings settings) => true;

        public void Close()
        {
        }

        public bool Write(byte[] data, int timeoutMs)
        {
            Writes.Add((byte[])data.Clone());
            return true;
        }

        public byte[] Read(int length, int timeoutMs)
        {
            if (Stale.Count > 0) return Encoding.ASCII.GetBytes(Stale.Dequeue());

            // T967: the 50 ms drain finds nothing pending; scripted replies arrive only after the command.
            if (timeoutMs == 50) return Array.Empty<byte>();
            ReadTimeouts.Add(timeoutMs);
            return Replies.Count == 0 ? Array.Empty<byte>() : Encoding.ASCII.GetBytes(Replies.Dequeue());
        }
    }

    // Fake IDelay: records sleeps instead of waiting.
    private sealed class RecordingDelay : IDelay
    {
        public List<int> Sleeps { get; } = new();

        public void Sleep(int ms) => Sleeps.Add(ms);
    }

    private sealed class NoRestart : IUsbDeviceRestarter
    {
        public bool Restart() => true;
    }

    private sealed class Rig
    {
        public Rig(params string[] replies)
        {
            Port = new ScriptedFilePort();
            foreach (var r in replies) Port.Replies.Enqueue(r);
            Delay = new RecordingDelay();
            Transport = new SerialTransport(Port, new ScriptedFilePort(), Delay, new NoRestart(), new FrameDeviceSettings(SleepMode: false))
            {
                Panel = WideGate,
            };
            Link = Transport;
        }

        public ScriptedFilePort Port { get; }
        public RecordingDelay Delay { get; }
        public SerialTransport Transport { get; }
        public IDeviceFileLink Link { get; }
    }

    // Command packets only: 250 bytes with EF 69 at 1..2. Bulk data packets are excluded.
    private static List<byte[]> Cmds(ScriptedFilePort p) =>
        p.Writes.Where(w => w.Length == 250 && w[1] == 0xEF && w[2] == 0x69).ToList();

    private static List<int> Ops(ScriptedFilePort p) => Cmds(p).Select(c => (int)c[0]).ToList();

    private static uint ArgOf(byte[] c) => ((uint)c[3] << 24) | ((uint)c[4] << 16) | ((uint)c[5] << 8) | c[6];

    private static string TextOf(byte[] c, int len) => Encoding.ASCII.GetString(c, 10, len);

    private static byte[] Blob(int n) => Enumerable.Repeat((byte)0x55, n).ToArray();

    [Fact]
    public async Task ReadStorage_RequestIsOp100Arg1_NoPayload()
    {
        var rig = new Rig(Storage);

        await rig.Link.ReadStorageAsync(CancellationToken.None);

        var c = Cmds(rig.Port);
        Assert.Single(c);
        Assert.Equal(100, c[0][0]);
        Assert.Equal(1u, ArgOf(c[0]));
        Assert.Equal(0, c[0][7]);
        Assert.Equal(0, c[0][10]);
        Assert.Equal(1000, rig.Port.ReadTimeouts.Single());
    }

    [Fact]
    public async Task ReadStorage_ParsesSixValues_SubtractsReservedAreaFromTotalAndFree()
    {
        var rig = new Rig("4000-1000-3000-2000-100-1900");

        var info = await rig.Link.ReadStorageAsync(CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal(3488, info!.InternalTotal);
        Assert.Equal(1000, info.InternalUsed);
        Assert.Equal(2488, info.InternalFree);
        Assert.Equal(2000, info.SdTotal);
        Assert.Equal(100, info.SdUsed);
        Assert.Equal(1900, info.SdFree);
    }

    [Fact]
    public async Task ReadStorage_RetriesUntilSixIntegers_ReturnsNullAfterThreeFailedTries()
    {
        var retry = new Rig("garbage", Storage);
        var retried = await retry.Link.ReadStorageAsync(CancellationToken.None);
        Assert.NotNull(retried);
        Assert.Equal(2, Ops(retry.Port).Count(o => o == 100));

        var fail = new Rig("x", "y", "z");
        var none = await fail.Link.ReadStorageAsync(CancellationToken.None);
        Assert.Null(none);
        Assert.Equal(3, Ops(fail.Port).Count(o => o == 100));
    }

    [Fact]
    public async Task ListAsync_RequestIsOp101ArgPathLengthPayloadPath()
    {
        const string folder = "/mnt/UDISK/video/";
        var rig = new Rig("file:a.mp4");

        await rig.Link.ListAsync(folder, CancellationToken.None);

        var c = Cmds(rig.Port).Single();
        Assert.Equal(101, c[0]);
        Assert.Equal((uint)folder.Length, ArgOf(c));
        Assert.Equal(folder, TextOf(c, folder.Length));
        Assert.Equal(1000, rig.Port.ReadTimeouts.First());
    }

    [Fact]
    public async Task ListAsync_ParsesNamesInDeviceOrder_NoDirReplyGivesEmptyList()
    {
        var rig = new Rig("file:b.mp4/a.jpg/c.png");
        var names = await rig.Link.ListAsync("/mnt/UDISK/video/", CancellationToken.None);
        Assert.Equal(new[] { "b.mp4", "a.jpg", "c.png" }, names);

        var created = new Rig("nodir-createdone");
        var empty = await created.Link.ListAsync("/mnt/UDISK/img/", CancellationToken.None);
        Assert.NotNull(empty);
        Assert.Empty(empty!);
    }

    [Fact]
    public async Task DeleteAsync_RequestIsOp102ArgPathLengthPayloadFullPath_NoReplyRead()
    {
        var rig = new Rig();

        var ok = await rig.Link.DeleteAsync(UdiskPath, CancellationToken.None);

        Assert.True(ok);
        var c = Cmds(rig.Port).Single();
        Assert.Equal(102, c[0]);
        Assert.Equal((uint)UdiskPath.Length, ArgOf(c));
        Assert.Equal(UdiskPath, TextOf(c, UdiskPath.Length));
        Assert.Empty(rig.Port.ReadTimeouts);
    }

    [Fact]
    public async Task SizeAsync_RequestIsOp110_ParsesDecimalSize_Read2000Ms()
    {
        var rig = new Rig("12345");

        var size = await rig.Link.SizeAsync(UdiskPath, CancellationToken.None);

        Assert.Equal(12345L, size);
        var c = Cmds(rig.Port).Single();
        Assert.Equal(110, c[0]);
        Assert.Equal((uint)UdiskPath.Length, ArgOf(c));
        Assert.Equal(UdiskPath, TextOf(c, UdiskPath.Length));
        Assert.Equal(2000, rig.Port.ReadTimeouts.First());
    }

    [Fact]
    public async Task SizeAsync_ZeroReplyMeansMissing()
    {
        var rig = new Rig("0");

        var size = await rig.Link.SizeAsync(UdiskPath, CancellationToken.None);

        Assert.Equal(0L, size);
    }

    [Fact]
    public async Task Upload_OrderIsStorageStopListCreateBulkVerify()
    {
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "create_success", "file_rev_done", "100");

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.Ok, outcome);
        Assert.Equal(new[] { 100, 121, 150, 101, 111, 110 }, Ops(rig.Port));
    }

    [Fact]
    public async Task Upload_CreatePayloadIsPathThenSizeLittleEndian()
    {
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "create_success", "file_rev_done", "100");

        await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        var create = Cmds(rig.Port).Single(c => c[0] == 111);
        Assert.Equal((uint)UdiskPath.Length, ArgOf(create));
        Assert.Equal(UdiskPath, TextOf(create, UdiskPath.Length));
        var sizeAt = 10 + UdiskPath.Length;
        Assert.Equal(new byte[] { 0x64, 0x00, 0x00, 0x00 }, create[sizeAt..(sizeAt + 4)]);
        Assert.Equal(1000, rig.Port.ReadTimeouts[2]);
    }

    [Fact]
    public async Task Upload_BulkPacketsCarryFileBytesInOrderAfterCreate()
    {
        var data = Enumerable.Range(0, 600).Select(i => (byte)(i % 200 + 1)).ToArray();
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "create_success", "file_rev_done", "600");

        await rig.Link.UploadAsync(UdiskPath, data, CancellationToken.None);

        var createIndex = rig.Port.Writes.FindIndex(w => w.Length == 250 && w[0] == 111);
        var bulk = rig.Port.Writes.Skip(createIndex + 1).Where(w => w.Length == 250 && !(w[1] == 0xEF && w[2] == 0x69)).ToList();
        var joined = bulk.SelectMany(p => p.Take(249)).Take(data.Length).ToArray();
        Assert.Equal(data, joined);
    }

    [Fact]
    public async Task Upload_InternalTarget_PollsFileRevDoneWith240sTimeoutAnd200msGaps()
    {
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "create_success", "", "", "file_rev_done", "100");

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.Ok, outcome);
        Assert.Contains(240000, rig.Port.ReadTimeouts);
        Assert.Equal(2, rig.Delay.Sleeps.Count(s => s == 200));
    }

    [Fact]
    public async Task Upload_SdTarget_PollsFileRevDoneWith10sTimeout()
    {
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "create_success", "file_rev_done", "100");

        var outcome = await rig.Link.UploadAsync(SdPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.Ok, outcome);
        Assert.Contains(10000, rig.Port.ReadTimeouts);
        Assert.DoesNotContain(240000, rig.Port.ReadTimeouts);
    }

    [Fact]
    public async Task Upload_CreateWithoutCreateSuccess_FailsBeforeBulkAndVerify()
    {
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "error");

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.CreateFailed, outcome);
        Assert.Equal(new[] { 100, 121, 150, 101, 111 }, Ops(rig.Port));
        Assert.DoesNotContain(rig.Port.Writes, w => w.Length == 250 && w[1] != 0xEF);
    }

    [Theory]
    [InlineData("99")]
    [InlineData("0")]
    public async Task Upload_SizeVerifyMismatchOrMissing_ReturnsSizeMismatch(string reply)
    {
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "create_success", "file_rev_done", reply);

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.SizeMismatch, outcome);
        Assert.Equal(110, Ops(rig.Port).Last());
    }

    [Fact]
    public async Task Upload_NoRoom_PurgesOnceThenFailsWithoutCreate()
    {
        var rig = new Rig("1000-500-100-0-0-0", "", "", "1000-500-100-0-0-0");

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoRoom, outcome);
        Assert.DoesNotContain(111, Ops(rig.Port));
        Assert.DoesNotContain(rig.Port.Writes, w => w.Length == 250 && w[1] != 0xEF);
    }

    [Fact]
    public async Task Upload_StopAndWaitExhausted_FailsBeforeListOrCreate()
    {
        var rig = new Rig(Storage);

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.StopFailed, outcome);
        Assert.Equal(20, Ops(rig.Port).Count(o => o == 150));
        Assert.DoesNotContain(111, Ops(rig.Port));
        Assert.DoesNotContain(101, Ops(rig.Port));
    }

    [Fact]
    public async Task PlayVideo_Theme_ProbesSizeThenSendsOp120WithExtraOne()
    {
        var rig = new Rig("0", "play_video_success");

        var ok = await rig.Link.PlayVideoAsync(UdiskPath, themeVideo: true, CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(new[] { 110, 120 }, Ops(rig.Port));
        var play = Cmds(rig.Port).Last();
        Assert.Equal((uint)UdiskPath.Length, ArgOf(play));
        Assert.Equal(1, play[7]);
        Assert.Equal(UdiskPath, TextOf(play, UdiskPath.Length));
        Assert.Equal(6000, rig.Port.ReadTimeouts.Last());
    }

    [Fact]
    public async Task PlayVideo_Theme_TwoFailedTriesReturnFalse()
    {
        var rig = new Rig();

        var ok = await rig.Link.PlayVideoAsync(UdiskPath, themeVideo: true, CancellationToken.None);

        Assert.False(ok);
        Assert.Equal(2, Ops(rig.Port).Count(o => o == 120));
    }

    [Fact]
    public async Task PlayImage_StopAndWaitThenOp140ExpectsPlayImgOkWithin3s()
    {
        var rig = new Rig("media_stop", "play_img_ok");

        var ok = await rig.Link.PlayImageAsync(UdiskPath, CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(new[] { 121, 150, 140 }, Ops(rig.Port));
        Assert.Equal(3000, rig.Port.ReadTimeouts.Last());
    }

    [Fact]
    public async Task Stop_StopAndWait_Op121Then200msThenOp150UntilMediaStop_400msBetweenTries()
    {
        var rig = new Rig("", "", "media_stop");

        var ok = await rig.Link.StopAsync(CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(new[] { 121, 150, 150, 150 }, Ops(rig.Port));
        Assert.Equal(new[] { 200, 400, 400 }, rig.Delay.Sleeps);
        Assert.Equal(new[] { 1000, 1000, 1000 }, rig.Port.ReadTimeouts);
    }

    [Fact]
    public async Task Stop_TwentyPollsWithoutMediaStop_ReturnsFalse()
    {
        var rig = new Rig();

        var ok = await rig.Link.StopAsync(CancellationToken.None);

        Assert.False(ok);
        Assert.Equal(20, Ops(rig.Port).Count(o => o == 150));
    }

    [Fact]
    public async Task ListAsync_StaleReplyPending_ReturnsRealListAtFirstCall()
    {
        var rig = new Rig("file:a.mp4/b.mp4");
        rig.Port.Stale.Enqueue("media_stop");

        var names = await rig.Link.ListAsync("/mnt/UDISK/video/", CancellationToken.None);

        Assert.Equal(new[] { "a.mp4", "b.mp4" }, names);
        Assert.Single(Cmds(rig.Port));
    }

    [Fact]
    public async Task SizeAsync_StaleReplyPending_ReturnsRealSize()
    {
        var rig = new Rig("12345");
        rig.Port.Stale.Enqueue("media_stop");

        var size = await rig.Link.SizeAsync(UdiskPath, CancellationToken.None);

        Assert.Equal(12345L, size);
        Assert.Single(rig.Port.Writes);
    }

    [Fact]
    public async Task ReadStorageAsync_StaleReplyPending_ReturnsRealValues()
    {
        var rig = new Rig(Storage);
        rig.Port.Stale.Enqueue("media_stop");

        var info = await rig.Link.ReadStorageAsync(CancellationToken.None);

        Assert.NotNull(info);
        Assert.Equal(3488, info!.InternalTotal);
        Assert.Single(rig.Port.Writes);
    }
}
