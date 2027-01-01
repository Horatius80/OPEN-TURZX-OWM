// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// T102 S1 / S01 5.9: non-wide serial panels (restart before play, one-poll upload, SD-only purge, op125/op134 start steps).
public class NonWideVideoTests
{
    private const string Mp4 = "/root/video/a.mp4";
    private const string Hello = "x chs_5inch.dev1 rom1.92";
    private const string Storage = "4000-1000-3000-2000-100-1900";
    private const string TinyStorage = "1000-500-100-0-0-0";

    private static readonly PanelProfile NonWide = new("5inch", 0, 0, 800, 480, false, false);
    private static readonly PanelProfile Wide = new("88inch", 0, 0, 1920, 480, false, true);

    private sealed class ScriptedFilePort : ISerialPort
    {
        public List<byte[]> Writes { get; } = new();
        public List<int> ReadTimeouts { get; } = new();
        public Queue<string> Replies { get; } = new();
        public long Now { get; private set; } // fake clock, advanced by each counted read
        public bool Open(SerialPortSettings settings) => true;
        public void Close() { }
        public bool Write(byte[] data, int timeoutMs) { Writes.Add((byte[])data.Clone()); return true; }
        public byte[] Read(int length, int timeoutMs)
        {
            // T967: the 50 ms drain finds nothing pending; scripted replies arrive only after the command.
            if (timeoutMs == 50) return Array.Empty<byte>();
            ReadTimeouts.Add(timeoutMs);
            Now += timeoutMs;
            return Replies.Count == 0 ? Array.Empty<byte>() : Encoding.ASCII.GetBytes(Replies.Dequeue());
        }
    }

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
        public Rig(PanelProfile panel, params string[] replies)
        {
            Port = new ScriptedFilePort();
            foreach (var r in replies) Port.Replies.Enqueue(r);
            Delay = new RecordingDelay();
            Transport = new SerialTransport(Port, new ScriptedFilePort(), Delay, new NoRestart(), new FrameDeviceSettings(SleepMode: false)) { Panel = panel, Clock = () => Port.Now };
            Link = Transport;
        }

        public ScriptedFilePort Port { get; }
        public RecordingDelay Delay { get; }
        public SerialTransport Transport { get; }
        public IDeviceFileLink Link { get; }
    }

    private static List<byte[]> Cmds(ScriptedFilePort p) => p.Writes.Where(w => w.Length == 250 && w[1] == 0xEF && w[2] == 0x69).ToList();
    private static List<int> Ops(ScriptedFilePort p) => Cmds(p).Select(c => (int)c[0]).ToList();
    private static uint ArgOf(byte[] c) => ((uint)c[3] << 24) | ((uint)c[4] << 16) | ((uint)c[5] << 8) | c[6];
    private static byte[] Blob(int n) => Enumerable.Repeat((byte)0x55, n).ToArray();

    private static bool CallBool(object target, string name, params object[] args)
    {
        var m = target.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(m != null, $"SerialTransport.{name} is missing (T102 S1 must add it)");
        return (bool)m!.Invoke(target, args)!;
    }

    [Fact]
    public async Task PlayVideo_NonWide_Theme_RestartsWithOp130ThenProbesAndPlays()
    {
        var rig = new Rig(NonWide, Hello, "0", "play_video_success");

        var ok = await rig.Link.PlayVideoAsync(Mp4, themeVideo: true, CancellationToken.None);

        Assert.True(ok);
        var ops = Ops(rig.Port);
        Assert.Equal(130, ops.First());
        Assert.Equal(new[] { 110, 120 }, ops.Skip(ops.Count - 2).ToArray());
        Assert.Equal(1u, ArgOf(Cmds(rig.Port).First()));
        Assert.Contains(2000, rig.Delay.Sleeps);
        var play = Cmds(rig.Port).Last();
        Assert.Equal((uint)Mp4.Length, ArgOf(play));
        Assert.Equal(1, play[7]);
        Assert.Equal(6000, rig.Port.ReadTimeouts.Last());
    }

    [Fact]
    public async Task PlayVideo_NonWide_Theme_TwoFailedTriesRestartTwiceAndReturnFalse()
    {
        var rig = new Rig(NonWide);

        var ok = await rig.Link.PlayVideoAsync(Mp4, themeVideo: true, CancellationToken.None);

        Assert.False(ok);
        var ops = Ops(rig.Port);
        Assert.Equal(2, ops.Count(o => o == 130));
        Assert.True(ops.Count(o => o == 120) <= 2);
    }

    [Fact]
    public async Task PlayVideo_Wide_Theme_NeverSendsOp130()
    {
        var rig = new Rig(Wide, "0", "play_video_success");

        var ok = await rig.Link.PlayVideoAsync("/mnt/UDISK/video/clip.mp4", themeVideo: true, CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(new[] { 110, 120 }, Ops(rig.Port));
        Assert.DoesNotContain(2000, rig.Delay.Sleeps);
    }

    [Fact]
    public async Task Upload_NonWide_WaitsOnlyOnePollForFileRevDone()
    {
        var rig = new Rig(NonWide, Storage, "media_stop", "nodir-createdone", "create_success");

        var outcome = await rig.Link.UploadAsync(Mp4, Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoCompletion, outcome);
        var waits = rig.Port.ReadTimeouts.Skip(4).ToList();
        Assert.All(waits, t => Assert.True(t <= 1000));
        Assert.InRange(waits.Sum(), 240000, 241999);
    }

    [Fact]
    public async Task Upload_Wide_StillPollsFifteenTimes()
    {
        var rig = new Rig(Wide, Storage, "media_stop", "nodir-createdone", "create_success");

        var outcome = await rig.Link.UploadAsync("/mnt/UDISK/video/a.mp4", Blob(100), CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoCompletion, outcome);
        var waits = rig.Port.ReadTimeouts.Skip(4).ToList();
        Assert.All(waits, t => Assert.True(t <= 1000));
        Assert.InRange(waits.Sum(), 240000, 241999);
    }

    [Fact]
    public async Task Upload_NonWide_NoRoom_PurgesSdFolderOnly()
    {
        var rig = new Rig(NonWide, TinyStorage, "file:old.mp4/", "1000", TinyStorage);

        var outcome = await rig.Link.UploadAsync("/mnt/SDCARD/video/a.mp4", Blob(100), true, CancellationToken.None);

        Assert.Equal(DeviceFileOutcome.NoRoom, outcome);
        var lists = Cmds(rig.Port).Where(c => c[0] == 101).ToList();
        Assert.Single(lists);
        Assert.Equal((uint)"/mnt/SDCARD/video/".Length, ArgOf(lists[0]));
        Assert.Equal(1, Ops(rig.Port).Count(o => o == 102));
        Assert.Contains(1000, rig.Delay.Sleeps);
    }

    [Fact]
    public void PrepareVideoStart_WritesOp125WithFlipAndSleepDelay()
    {
        var rig = new Rig(NonWide);
        Assert.True(CallBool(rig.Transport, "SetBrightness", 0));
        rig.Port.Writes.Clear();

        var ok = CallBool(rig.Transport, "PrepareVideoStart", 1, 30);

        Assert.True(ok);
        var cmd = Cmds(rig.Port).Single();
        Assert.Equal(125, cmd[0]);
        Assert.Equal(SerialProtocol.BuildSaveConfig(0, 0, 1, 30).ToList(), rig.Port.Writes.Single().ToList());
    }

    [Fact]
    public void FramesReady_WritesOp134Arg1NoPayload()
    {
        var rig = new Rig(NonWide);

        var ok = CallBool(rig.Transport, "FramesReady");

        Assert.True(ok);
        var cmd = Cmds(rig.Port).Single();
        Assert.Equal(134, cmd[0]);
        Assert.Equal(1u, ArgOf(cmd));
        Assert.Equal(0, cmd[7]);
        Assert.Equal(0, cmd[10]);
    }
}
