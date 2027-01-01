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

        // Fake clock: each counted read advances it by its timeout.
        public long Now { get; private set; }

        // Set = a read with no scripted reply really blocks, like a silent panel (bounded so no test can hang).
        public ManualResetEventSlim? Waiting { get; set; }

        // Set = the port is gone: a read fails at once, without using any of its timeout.
        public bool Lost { get; set; }

        public void Advance(int ms) => Now += ms;

        public bool Closed { get; private set; }

        public bool Open(SerialPortSettings settings) => true;

        public void Close() => Closed = true;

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
            if (Lost && Replies.Count == 0)
            {
                if (ReadTimeouts.Count > 5000) throw new InvalidOperationException("the wait spins on a lost port");
                return Array.Empty<byte>();
            }
            Now += timeoutMs;
            if (Replies.Count == 0 && Waiting != null)
            {
                Waiting.Set();
                Thread.Sleep(Math.Min(timeoutMs, 4000));
            }
            return Replies.Count == 0 ? Array.Empty<byte>() : Encoding.ASCII.GetBytes(Replies.Dequeue());
        }
    }

    // Fake IDelay: records sleeps instead of waiting.
    private sealed class RecordingDelay : IDelay
    {
        public List<int> Sleeps { get; } = new();

        public Action<int>? OnSleep { get; set; }

        public void Sleep(int ms)
        {
            Sleeps.Add(ms);
            OnSleep?.Invoke(ms);
        }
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
                Clock = () => Port.Now,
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
        Assert.All(rig.Port.ReadTimeouts.Skip(4).SkipLast(1), t => Assert.True(t <= 1000));
        Assert.Equal(1, rig.Delay.Sleeps.Count(s => s == 200));
    }

    [Fact]
    public async Task Upload_SdTarget_PollsFileRevDoneWith10sTimeout()
    {
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "create_success", "file_rev_done", "100");

        var outcome = await rig.Link.UploadAsync(SdPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.Ok, outcome);
        Assert.All(rig.Port.ReadTimeouts.Skip(4).SkipLast(1), t => Assert.True(t <= 1000));
    }

    // Reads up to the wait: storage, stop, list, create.
    private const int ReadsBeforeWait = 4;

    private static string[] Setup(params string[] wait) =>
        new[] { Storage, "media_stop", "nodir-createdone", "create_success" }.Concat(wait).ToArray();

    private static string[] Silence(int reads, string fill = "") => Enumerable.Repeat(fill, reads).ToArray();

    private static void AssertSilence(ScriptedFilePort port, long window)
    {
        var waits = port.ReadTimeouts.Skip(ReadsBeforeWait).ToList();
        Assert.All(waits, t => Assert.True(t <= 1000));
        Assert.InRange(waits.Sum(t => (long)t), window, window + 1999);
    }

    private static (Rig Rig, Task<DeviceFileOutcome> Upload) SilentUpload(CancellationToken ct)
    {
        var rig = new Rig(Setup());
        using var waiting = new ManualResetEventSlim();
        rig.Port.Waiting = waiting;
        var upload = rig.Link.UploadAsync(UdiskPath, Blob(100), ct);
        Assert.True(waiting.Wait(TimeSpan.FromSeconds(10)));
        return (rig, upload);
    }

    [Fact]
    public async Task Upload_CancelDuringWait_EndsWithinOneShortRead()
    {
        using var cts = new CancellationTokenSource();
        var (_, upload) = SilentUpload(cts.Token);

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task Upload_CloseDuringWait_CancelsAndClosesThePort()
    {
        var (rig, upload) = SilentUpload(CancellationToken.None);

        await Task.Run(rig.Transport.Close).WaitAsync(TimeSpan.FromSeconds(3));

        Assert.True(rig.Port.Closed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task Upload_NoReply_GivesNoCompletionAfterTheSilenceLimit()
    {
        var rig = new Rig(Setup());

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoCompletion, outcome);
        AssertSilence(rig.Port, 240000);
    }

    [Fact]
    public async Task Upload_PortLostDuringWait_PausesBetweenReadsAndEndsAtTheLimit()
    {
        var rig = new Rig(Setup());
        rig.Port.Lost = true;
        rig.Delay.OnSleep = rig.Port.Advance;

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoCompletion, outcome);
        Assert.InRange(rig.Port.ReadTimeouts.Count, 2, 1300);
    }

    [Fact]
    public async Task Upload_SdNoReply_WaitsFifteenSilenceWindows()
    {
        var rig = new Rig(Setup());

        var outcome = await rig.Link.UploadAsync(SdPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoCompletion, outcome);
        AssertSilence(rig.Port, 15 * 10000);
    }

    [Fact]
    public async Task Upload_ReplyAfterALongWait_IsOk()
    {
        var rig = new Rig(Setup(Silence(200).Append("file_rev_done").Append("100").ToArray()));

        Assert.Equal(DeviceFileOutcome.Ok, await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None));
    }

    [Fact]
    public async Task Upload_AnyReplyStartsTheSilenceLimitAgain()
    {
        var wait = Silence(200).Append("working").Concat(Silence(200)).Append("file_rev_done").Append("100").ToArray();
        var rig = new Rig(Setup(wait));

        Assert.Equal(DeviceFileOutcome.Ok, await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None));
    }

    [Fact]
    public async Task Upload_NulOnlyReplies_DoNotStartTheSilenceLimitAgain()
    {
        var rig = new Rig(Setup(Silence(300, "\0\0").Append("file_rev_done").Append("100").ToArray()));

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoCompletion, outcome);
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

    // T1229: internal free 0 KB; purge only with permission and only when it helps.
    private const string FullStorage = "4000-1000-512-2000-100-1900";

    [Fact]
    public async Task Upload_FitsOnlyAfterPurge_NotAllowed_DeletesNothing()
    {
        var rig = new Rig(FullStorage, "nodir-createdone", "file:old.mp4/", "1000");

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), false, CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoRoom, outcome);
        Assert.Equal(new[] { 100 }, Ops(rig.Port));
    }

    [Fact]
    public async Task Upload_TooBigEvenAfterPurge_Allowed_DeletesNothing()
    {
        var rig = new Rig(FullStorage, "nodir-createdone", "file:old.mp4/", "100");

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), true, CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoRoom, outcome);
        Assert.Equal(new[] { 100, 101, 101, 110 }, Ops(rig.Port));
    }

    [Fact]
    public async Task Upload_FitsAfterPurge_Allowed_DeletesThenUploads()
    {
        var rig = new Rig(FullStorage, "nodir-createdone", "file:old.mp4/", "1000",
            Storage, "media_stop", "nodir-createdone", "create_success", "file_rev_done", "100");

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), true, CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.Ok, outcome);
        Assert.Equal(new[] { 100, 101, 101, 110, 102, 100, 121, 150, 101, 111, 110 }, Ops(rig.Port));
        Assert.Contains(1000, rig.Delay.Sleeps);
    }

    [Fact]
    public async Task Upload_Fits_Allowed_DeletesNothing()
    {
        var rig = new Rig(Storage, "media_stop", "nodir-createdone", "create_success", "file_rev_done", "100");

        var outcome = await rig.Link.UploadAsync(UdiskPath, Blob(100), true, CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.Ok, outcome);
        Assert.DoesNotContain(102, Ops(rig.Port));
    }

    [Theory]
    [InlineData(Storage, "1000", DeviceFit.Fits)]
    [InlineData(FullStorage, "1000", DeviceFit.FitsAfterPurge)]
    [InlineData(FullStorage, "100", DeviceFit.NoRoom)]
    public async Task QueryFit_ReportsFit_WithoutDeleting(string storage, string size, DeviceFit expected)
    {
        var rig = new Rig(storage, "nodir-createdone", "file:old.mp4/", size);

        var fit = await rig.Link.QueryFitAsync(UdiskPath, 100, CancellationToken.None);

        Assert.Equal(expected, fit);
        Assert.DoesNotContain(102, Ops(rig.Port));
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
    public async Task Stop_StopAndWait_Op121Then200msThenOp150_MediaStopOnFirstPoll_ReturnsTrue()
    {
        var rig = new Rig("media_stop");

        var ok = await rig.Link.StopAsync(CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(new[] { 121, 150 }, Ops(rig.Port));
        Assert.Equal(new[] { 200 }, rig.Delay.Sleeps);
    }

    // StopAsync is the idle path: StopLocked(2) gives up after 2 polls (SerialTransport.cs:570).
    [Fact]
    public async Task Stop_TwoPollsWithoutMediaStop_ReturnsFalse()
    {
        var rig = new Rig();

        var ok = await rig.Link.StopAsync(CancellationToken.None);

        Assert.False(ok);
        Assert.Equal(new[] { 121, 150, 150 }, Ops(rig.Port));
        Assert.Equal(new[] { 200, 100 }, rig.Delay.Sleeps);
    }

    // The 20-poll give-up is the StopLocked() default; PlayImageAsync (SerialTransport.cs:572-573) uses it.
    [Fact]
    public async Task PlayImage_TwentyPollsWithoutMediaStop_ReturnsFalse_NoPlayCommand()
    {
        var rig = new Rig();

        var ok = await rig.Link.PlayImageAsync(UdiskPath, CancellationToken.None);

        Assert.False(ok);
        var ops = Ops(rig.Port);
        Assert.Equal(20, ops.Count(o => o == 150));
        Assert.DoesNotContain(140, ops);
        Assert.Equal(new[] { 200 }.Concat(Enumerable.Repeat(100, 19)), rig.Delay.Sleeps);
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
