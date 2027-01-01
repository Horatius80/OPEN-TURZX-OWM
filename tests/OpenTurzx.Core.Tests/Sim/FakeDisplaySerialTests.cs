// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Sim;

// T170 (S01 5.3-5.9): protocol order and device state of the serial wide-panel video start, driven through the real SerialTransport.
public class FakeDisplaySerialTests
{
    private const string Dir = "/mnt/UDISK/video/";
    private const string Target = Dir + "sim.mp4";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed class NoDelay : IDelay
    {
        // The fake panel answers at once, so only the pauses move the clock.
        public long Now { get; private set; }

        public void Sleep(int ms) => Now += ms;
    }

    private sealed class NoRestart : IUsbDeviceRestarter
    {
        public bool Restart() => true;
    }

    private static (SerialTransport T, FakeDisplaySerial D) Opened()
    {
        var d = new FakeDisplaySerial();
        var delay = new NoDelay();
        var t = new SerialTransport(d, new FakeDisplaySerial(), delay, new NoRestart(), new FrameDeviceSettings(SleepMode: false))
        { Panel = SerialPanelTable.ByName("88inch"), Clock = () => delay.Now };
        Assert.True(t.Open());
        d.OpLog.Clear();
        d.Commands.Clear();
        return (t, d);
    }

    private static byte[] Data(int n) => Enumerable.Range(0, n).Select(i => (byte)(i * 7 % 256)).ToArray();

    private static async Task<DeviceFileOutcome> UploadAndPlay(SerialTransport t)
    {
        var o = await t.UploadAsync(Target, Data(500), Ct);
        Assert.True(await t.PlayVideoAsync(Target, true, Ct));
        return o;
    }

    [Fact]
    public void Open_Handshake_ReadsRomAndSendsBrightness()
    {
        var d = new FakeDisplaySerial();
        var t = new SerialTransport(d, new FakeDisplaySerial(), new NoDelay(), new NoRestart(), new FrameDeviceSettings(SleepMode: false))
        { Panel = SerialPanelTable.ByName("88inch") };

        Assert.True(t.Open());

        Assert.Equal("chs_88inch.dev1_rom1.90", t.HandshakeText);
        Assert.Equal(new Version(1, 90), t.RomVersion);
        Assert.Equal(new byte[] { 1, 123 }, d.OpLog);
        Assert.Equal(1, d.OpenCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(249)]
    [InlineData(250)]
    [InlineData(1000)]
    public async Task Upload_StoresExactBytes(int length)
    {
        var (t, d) = Opened();
        var data = Data(length);

        Assert.Equal(DeviceFileOutcome.Ok, await t.UploadAsync(Target, data, Ct));

        Assert.Equal(length, d.FileSizes[Target]);
        Assert.Equal(data, d.LastUploadBytes);
    }

    [Fact]
    public async Task Upload_DataWithCommandBytes_StaysData()
    {
        var (t, d) = Opened();
        var data = Enumerable.Repeat((byte)0xAB, 600).ToArray();
        data[0] = 120; data[1] = 0xEF; data[2] = 0x69;
        data[249] = 102; data[250] = 0xEF; data[251] = 0x69;

        Assert.Equal(DeviceFileOutcome.Ok, await t.UploadAsync(Target, data, Ct));

        Assert.Equal(new byte[] { 100, 121, 150, 101, 111, 110 }, d.OpLog);
        Assert.Equal(data, d.LastUploadBytes);
        Assert.False(d.Playing);
    }

    [Fact]
    public async Task Size_PreloadedFile_ReusedWithoutCreate()
    {
        var (t, d) = Opened();

        Assert.Equal(0, await t.SizeAsync("/tmp/video/2.mp4", Ct));
        Assert.Equal(20973939, await t.SizeAsync(Dir + "2.mp4", Ct));

        Assert.DoesNotContain((byte)111, d.OpLog);
    }

    [Fact]
    public async Task Size_MissingEverywhere_UploadTargetIsInternalVideoFolder()
    {
        var (t, _) = Opened();
        var paths = DeviceVideoPaths.Lookup(true, "new.mp4", false);

        foreach (var p in paths) Assert.Equal(0, await t.SizeAsync(p, Ct));

        Assert.Equal(Dir + "new.mp4", DeviceVideoPaths.UploadTarget(true, "new.mp4", false));
    }

    [Fact]
    public async Task Play_MissingFile_TwoTriesThenFalse()
    {
        var (t, d) = Opened();

        Assert.False(await t.PlayVideoAsync(Dir + "nope.mp4", true, Ct));

        Assert.Equal(2, d.PlayRequests);
        Assert.False(d.Playing);
    }

    [Fact]
    public async Task Upload_RejectedCreate_ReportsCreateFailedWithoutBulk()
    {
        var (t, d) = Opened();
        d.RejectCreate = true;

        Assert.Equal(DeviceFileOutcome.CreateFailed, await t.UploadAsync(Target, Data(500), Ct));

        Assert.Equal((byte)111, d.OpLog[^1]);
        Assert.False(d.FileSizes.ContainsKey(Target));
        Assert.Equal(d.OpLog.Count, d.Commands.Count);
    }

    [Fact]
    public async Task Upload_WithheldDone_ReportsNoCompletion()
    {
        var (t, d) = Opened();
        d.WithholdDone = true;

        Assert.Equal(DeviceFileOutcome.NoCompletion, await t.UploadAsync(Target, Data(500), Ct));
    }

    [Fact]
    public async Task Upload_StopNeverCompletes_ReportsStopFailedAfter20Polls()
    {
        var (t, d) = Opened();
        d.StopNeverCompletes = true;

        Assert.Equal(DeviceFileOutcome.StopFailed, await t.UploadAsync(Target, Data(500), Ct));

        Assert.Equal(20, d.StopPolls);
    }

    [Fact]
    public async Task Upload_LowSpace_PurgesAllVideosThenNoRoom()
    {
        var (t, d) = Opened();
        d.StorageReply = "1000-500-100-0-0-0";

        Assert.Equal(DeviceFileOutcome.NoRoom, await t.UploadAsync(Target, Data(500), true, Ct));

        Assert.Equal(9, d.DeleteCount);
        Assert.Equal(9, d.OpLog.Count(o => o == 102));
        Assert.False(d.FileSizes.ContainsKey(Dir + "2.mp4"));
    }

    [Fact]
    public async Task Frames_WhilePlaying_FullTwiceDeltaSequenced()
    {
        var (t, d) = Opened();
        await UploadAndPlay(t);
        var full = Data(1000);
        for (int i = 3; i < full.Length; i += 4) full[i] = 0;
        d.NeedResend = true;
        d.RenderCount = 7;

        Assert.True(t.Send(FrameDecisionKind.Full, full));
        Assert.Equal(2, d.FullFrames);
        Assert.Equal(full, d.LastFullFramePayload);

        Assert.True(t.Send(FrameDecisionKind.Delta, Data(300)));
        Assert.Equal(1, d.DeltaFrames);
        Assert.Equal(0, d.LastDeltaSeq);
        Assert.True(t.Send(FrameDecisionKind.Delta, Data(300)));
        Assert.Equal(1, d.LastDeltaSeq);

        var st = t.Poll();
        Assert.NotNull(st);
        Assert.True(st!.NeedResend);
        Assert.Equal(7, st.RenderCount);
        Assert.True(d.Playing);
    }

    [Fact]
    public async Task Stop_AfterPlay_StopsAndIsIdempotent()
    {
        var (t, d) = Opened();
        await UploadAndPlay(t);
        Assert.True(d.Playing);
        Assert.Equal(Target, d.PlayPath);

        Assert.True(await t.StopAsync(Ct));
        Assert.False(d.Playing);
        Assert.True(await t.StopAsync(Ct));
    }

    [Fact]
    public async Task ThemeVideoStart_FullOrder_MatchesSessionManagerCalls()
    {
        var (t, d) = Opened();
        bool wide = true;
        var st = await t.ReadStorageAsync(Ct);
        bool sd = st is { SdTotal: > 1024 };
        string? path = null;
        foreach (var p in DeviceVideoPaths.Lookup(wide, "sim.mp4", sd))
            if (await t.SizeAsync(p, Ct) > 0) { path = p; break; }
        Assert.Null(path);
        path = DeviceVideoPaths.UploadTarget(wide, "sim.mp4", sd);
        Assert.Equal(DeviceFileOutcome.Ok, await t.UploadAsync(path, Data(500), Ct));
        Assert.True(t.PrepareVideoStart(0, 0));
        Assert.True(await t.PlayVideoAsync(path, true, Ct));
        Assert.True(t.FramesReady());

        Assert.Equal(new byte[] { 100, 110, 110, 100, 121, 150, 101, 111, 110, 125, 110, 120, 134 }, d.OpLog);
        Assert.True(d.Playing);
        Assert.Equal(1, d.FramesReadyCount);
        Assert.Equal(0, d.Cfg5[2]);
        Assert.Equal(0, d.Cfg5[3]);
        Assert.Equal(0, d.Cfg5[4]);
    }
}
