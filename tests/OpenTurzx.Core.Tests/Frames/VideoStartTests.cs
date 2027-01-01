// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T100 RED: device video start on theme apply (S01 5.4/5.5/5.8/5.9; CEO addendum 2026-12-03).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

public class VideoStartTests
{
    // Fixture sources (copied from code, never guessed):
    // - "5inch" = non-wide serial row: Transports/SerialLiveAmendments.cs:20 (WideGate=false).
    // - "4inch" = wide serial row:     Transports/SerialLiveAmendments.cs:27 (WideGate=true).
    // - Kind Wch: existing FakeLink, DeviceSessionManagerTests.cs:80.
    // - Rescan 2 s / SerialA "SN-A" / Id "Wch:SN-A": DeviceSessionManagerTests.cs:19-20, 808.
    // - VideoDoc shape: OvRig.Doc, DeviceSessionManagerTests.cs:796-803 (Visible, Alpha 255, Fit "fill").
    // - Flip default 0: DeviceSessionConfig.Flip default, Frames/DeviceSessionManager.cs:19.
    // - StorageInfo fields not used by the logic (internal/SD used/free) = 0, test-owned.
    // - Default replies (Ok / true) are test-owned; upload/play outcomes are not in code.
    // - Video name "a.mp4" = test-owned; resolver wiring that maps VideoDoc to it is GREEN work.
    private const string NonWide = "5inch";
    private const string Wide = "4inch";
    private const string SerialA = "SN-A";
    private const string Id = "Wch:SN-A";
    private const string Clip = "a.mp4";
    private static readonly TimeSpan Rescan = TimeSpan.FromSeconds(2);

    // Fake scheduler, same contract as DeviceSessionManagerTests.FakeScheduler (copied: private there).
    private sealed class FakeScheduler : IDeviceScheduler
    {
        private sealed class Job
        {
            public TimeSpan Period;
            public TimeSpan Due;
            public Action Tick = () => { };
            public bool Cancelled;
        }

        private readonly List<Job> _jobs = new();
        public TimeSpan Now { get; private set; } = TimeSpan.Zero;

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var job = new Job { Period = period, Due = Now + period, Tick = tick };
            _jobs.Add(job);
            return new Handle(() => job.Cancelled = true);
        }

        public void Advance(TimeSpan by)
        {
            TimeSpan end = Now + by;
            while (true)
            {
                Job? next = _jobs.Where(j => !j.Cancelled && j.Due <= end).OrderBy(j => j.Due).FirstOrDefault();
                if (next is null) break;
                Now = next.Due;
                next.Due += next.Period;
                next.Tick();
            }
            Now = end;
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _cancel;
            public Handle(Action cancel) => _cancel = cancel;
            public void Dispose() => _cancel();
        }
    }

    private sealed class SchedulerClock : ITimeSource
    {
        private readonly FakeScheduler _s;
        public SchedulerClock(FakeScheduler s) => _s = s;
        public long MonotonicMs => (long)_s.Now.TotalMilliseconds;
    }

    // Fake render source: every render differs so idle-skip never drops a frame.
    private sealed class StubSource : IFrameSource
    {
        private int _renders;
        public StubSource(OpenThemeDocument doc) => Doc = doc;
        public OpenThemeDocument Doc { get; }

        public Bgra32Image RenderNext()
        {
            _renders++;
            var px = new uint[64 * 32];
            Array.Fill(px, 0xFF000000u | (uint)_renders);
            return new Bgra32Image(64, 32, px);
        }
    }

    // Fake file link: serial panel with the file seams (IDeviceFileLink + IDeviceVideoStartLink + IDeviceIdentity).
    // Records ordered ops; Snapshot is the only reader (lock-guarded, the session runs on the thread pool).
    private sealed class FileLink : IDeviceLink, IDeviceIdentity, IDeviceFileLink, IDeviceVideoStartLink, IDeviceStatusPollLink
    {
        private readonly object _gate = new();
        private readonly List<string> _ops = new();
        private int _playInFlight;
        public int MaxPlayInFlight { get; private set; }

        public string? PanelName { get; init; }
        public string? RomVersion => null;
        public DeviceTransportKind Kind { get; init; } = DeviceTransportKind.Wch;
        public int MinPeriodMs { get; init; }
        public Dictionary<string, long> RemoteSize { get; } = new();   // missing path = 0 (test-owned default)
        public long SdTotal { get; set; }                               // 0 = no SD card (sdUsable false)
        public DeviceFileOutcome UploadReply { get; set; } = DeviceFileOutcome.Ok;   // test-owned default
        public bool PlayReply { get; set; } = true;                     // test-owned default
        public bool StopReply { get; set; } = true;                     // T966: StopAsync outcome, test-owned default
        public TaskCompletionSource<DeviceFileOutcome>? UploadHold { get; init; }   // T925: keeps UploadAsync pending
        public TaskCompletionSource? PlayEntered { get; init; }         // T966: signals when the first Play starts
        public TaskCompletionSource? ReleasePlay { get; init; }         // T966: lets the test hold the first Play open

        public IReadOnlyList<string> Snapshot() { lock (_gate) return _ops.ToList(); }

        private void Record(string op) { lock (_gate) _ops.Add(op); }

        private volatile bool _needResend;
        public bool NeedResend { set => _needResend = value; }   // T149: one-shot, consumed by the next poll
        public DevicePollResult? PollDeviceStatus()
        {
            Record("poll");
            bool n = _needResend; _needResend = false;
            return new DevicePollResult(n, 0);
        }

        public int FailOpens;   // T148: Open returns false (and decrements) while > 0

        public bool Open()
        {
            Record("open");
            lock (_gate) { if (FailOpens > 0) { FailOpens--; return false; } }
            return true;
        }
        public void Close() => Record("close");
        public bool SetBrightness(int percent) { Record($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { Record($"rotation:{degrees}"); return true; }
        public bool PowerOff() => true;
        public bool Wake() => true;

        public int FailSends;   // T118: Send returns false (and decrements) while > 0, forcing close + reopen

        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            lock (_gate) { if (FailSends > 0) { FailSends--; return false; } }
            Record($"frames:{kind}");
            return true;
        }

        public Task<StorageInfo?> ReadStorageAsync(CancellationToken ct) =>
            Task.FromResult<StorageInfo?>(new StorageInfo(0, 0, 0, SdTotal, 0, 0));

        public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>?>(Array.Empty<string>());

        public Task<bool> DeleteAsync(string path, CancellationToken ct) { Record($"Delete:{path}"); return Task.FromResult(false); }

        public Task<long> SizeAsync(string path, CancellationToken ct)
        {
            Record($"Size:{path}");
            return Task.FromResult(RemoteSize.TryGetValue(path, out long s) ? s : 0L);
        }

        public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct)
        {
            Record($"Upload:{path}");
            return UploadHold?.Task ?? Task.FromResult(UploadReply);
        }

        public async Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct)
        {
            Record($"Play:{path}:{themeVideo}");
            lock (_gate) { _playInFlight++; MaxPlayInFlight = Math.Max(MaxPlayInFlight, _playInFlight); }
            PlayEntered?.TrySetResult();
            if (ReleasePlay is { } hold) await hold.Task.ConfigureAwait(false);
            await Task.Delay(20, ct);   // fake I/O latency (external boundary)
            lock (_gate) _playInFlight--;
            return PlayReply;
        }

        public Task<bool> PlayImageAsync(string path, CancellationToken ct) => Task.FromResult(false);

        public Task<bool> StopAsync(CancellationToken ct) { Record("Stop"); return Task.FromResult(StopReply); }

        public bool PrepareVideoStart(int imageFlip, int sleepDelay) { Record($"Prepare:flip={imageFlip}:sleep={sleepDelay}"); return true; }

        public bool FramesReady() { Record("FramesReady"); return true; }
    }

    // Plain link: no file seams (Wch/HID-like). Used for the "no calls, no throw" guard.
    private sealed class PlainLink : IDeviceLink, IDeviceIdentity
    {
        private int _sends;
        public string? PanelName { get; init; }
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs { get; init; }
        public int Sends => Volatile.Read(ref _sends);

        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) { Interlocked.Increment(ref _sends); return true; }
    }

    // Rig builds the manager with the 8-arg ctor that compiles today (no videoResolver yet).
    // GREEN must add the resolver param (LAST, optional) and pass it here.
    private sealed class Rig : IDisposable
    {
        public readonly List<DeviceCandidate> Found = new();
        public readonly FakeScheduler Rt = new();
        public readonly FakeScheduler Ss = new();
        public readonly List<IDeviceLink> Links = new();
        public readonly DeviceSessionManager Mgr;
        public readonly DeviceRuntime Runtime;
        public OpenThemeDocument? Theme;

        public Rig(OpenThemeDocument? theme, Func<IDeviceLink> make, int sleepDelayMin = 0, int rotation = 0, int flip = 0,
            Func<OpenThemeDocument, (string Name, byte[] Data)?>? resolver = null, OpenTurzx.Core.Logging.RollingLog? log = null)
        {
            Theme = theme;
            Runtime = new DeviceRuntime(() => Found.ToList(),
                c => { IDeviceLink l = make(); Links.Add(l); return l; }, Rt);
            Mgr = new DeviceSessionManager(Runtime,
                _ => new DeviceSessionConfig(Theme, rotation, new FrameDeviceSettings(), SleepDelayMin: sleepDelayMin, Flip: flip),
                (d, _) => new StubSource(d),
                Ss, new SchedulerClock(Ss),
                videoResolver: resolver ?? (d => (Clip, new byte[] { 1 })), log: log);
            Runtime.StartDiscovery();
            Found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, SerialA, ""));
            Rt.Advance(Rescan);
        }

        public FileLink File => (FileLink)Links[0];

        // Bounded poll: advances the session clock (frames) and checks the condition; no fixed sleep.
        // 10 s default: the video start runs on the thread pool and can lag under full-suite load.
        // Absence checks (settle windows) pass a shorter limit because they always run it out.
        public bool Pump(Func<bool> until, int limitSeconds = 10)
        {
            DateTime limit = DateTime.UtcNow + TimeSpan.FromSeconds(limitSeconds);
            do
            {
                Ss.Advance(TimeSpan.FromMilliseconds(500));
                if (until()) return true;
                Thread.Sleep(10);
            } while (DateTime.UtcNow < limit);
            return until();
        }

        public void Dispose() => Mgr.Dispose();
    }

    private static OpenThemeDocument VideoDoc(bool visible = true)
    {
        // Shape copied from OvRig.Doc (DeviceSessionManagerTests.cs:796-803); Source = Clip (test-owned name).
        var d = new OpenThemeDocument { Name = "v", Background = "#336699", Canvas = new OpenCanvas { Width = 64, Height = 32 } };
        d.Elements = new List<OpenElement>
        {
            new OpenVideoElement { Kind = "video", Id = "v1", Title = "", Visible = visible, Alpha = 255, Fit = "fill", Source = Clip },
        };
        return d;
    }

    private static OpenThemeDocument PlainDoc()
    {
        var d = new OpenThemeDocument { Name = "p", Background = "#336699", Canvas = new OpenCanvas { Width = 64, Height = 32 } };
        d.Elements = new List<OpenElement>();
        return d;
    }

    private static int CountPrefix(IReadOnlyList<string> ops, string prefix) =>
        ops.Count(o => o.StartsWith(prefix, StringComparison.Ordinal));

    // T997 (S01 5.4 steps 2-3, 5.8): the local file is needed only for the upload. Names and paths are test-owned.
    private static OpenThemeDocument ExternalVideoDoc(string fileName)
    {
        OpenThemeDocument d = VideoDoc();
        string missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "t997-" + Guid.NewGuid().ToString("N"), fileName);
        d.Elements = new List<OpenElement>
        {
            new OpenVideoElement { Kind = "video", Id = "v1", Title = "", Visible = true, Alpha = 255, Fit = "fill", ExternalPath = missing },
        };
        return d;
    }

    [Fact]
    public void VideoStart_LocalFileMissing_NameOnPanel_StopThenPlayNoUpload()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/AMD.mp4"] = 4096;
        using var rig = new Rig(ExternalVideoDoc("AMD.mp4"), () => link, resolver: ThemeVideoResolver.Resolve);
        bool played = rig.Pump(() => rig.File.Snapshot().Contains("FramesReady"));
        List<string> ops = rig.File.Snapshot().ToList();

        Assert.True(played, "panel video not started: " + string.Join(",", ops));
        int play = ops.IndexOf("Play:/tmp/video/AMD.mp4:True");
        int stop = ops.IndexOf("Stop");
        Assert.True(stop >= 0 && stop < play, "stop must precede play: " + string.Join(",", ops));
        Assert.Equal(0, CountPrefix(ops, "Upload:"));
    }

    [Fact]
    public void VideoStart_LocalFileMissing_NameNotOnPanel_StopAndWarnNoUploadNoPlay()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "t997-log-" + Guid.NewGuid().ToString("N"));
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir });
        try
        {
            var link = new FileLink { PanelName = NonWide };
            using var rig = new Rig(ExternalVideoDoc("AMD.mp4"), () => link, resolver: ThemeVideoResolver.Resolve, log: log);
            string Text() => string.Concat(System.IO.Directory.GetFiles(dir).Select(System.IO.File.ReadAllText));
            bool warned = rig.Pump(() => Text().Contains("video not available"));
            List<string> ops = rig.File.Snapshot().ToList();

            Assert.True(warned, "no warning: " + string.Join(",", ops));
            Assert.Contains("Size:/tmp/video/AMD.mp4", ops);
            Assert.Contains("Stop", ops);
            Assert.Equal(0, CountPrefix(ops, "Upload:"));
            Assert.Equal(0, CountPrefix(ops, "Play:"));
        }
        finally { log.Dispose(); try { System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { } }
    }

    [Fact]
    public void VideoStart_NoUsableName_StopSentNoLookup()
    {
        var link = new FileLink { PanelName = NonWide };
        using var rig = new Rig(ExternalVideoDoc("AMD.avi"), () => link, resolver: ThemeVideoResolver.Resolve);
        bool stopped = rig.Pump(() => rig.File.Snapshot().Contains("Stop"));
        IReadOnlyList<string> ops = rig.File.Snapshot();

        Assert.True(stopped, "no Stop: " + string.Join(",", ops));
        Assert.Equal(0, CountPrefix(ops, "Size:"));
        Assert.Equal(0, CountPrefix(ops, "Upload:"));
        Assert.Equal(0, CountPrefix(ops, "Play:"));
    }

    // T1230: the automatic theme upload never deletes anything on a full panel.
    [Fact]
    public void VideoStart_FullPanel_NoDeleteOneLogLineOneUpload()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "t1230-log-" + Guid.NewGuid().ToString("N"));
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir });
        try
        {
            var link = new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial, UploadReply = DeviceFileOutcome.NoRoom };
            using var rig = new Rig(VideoDoc(), () => link, log: log);
            string Text() => string.Concat(System.IO.Directory.GetFiles(dir).Select(System.IO.File.ReadAllText));
            bool warned = rig.Pump(() => Text().Contains("video upload failed"));
            bool retried = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Upload:") > 1, 1);
            IReadOnlyList<string> ops = rig.File.Snapshot();

            Assert.True(warned, "no warning: " + string.Join(",", ops));
            Assert.False(retried, "upload retried: " + string.Join(",", ops));
            Assert.Equal(1, CountPrefix(ops, "Upload:"));
            Assert.Equal(0, CountPrefix(ops, "Delete:"));
            Assert.Equal(0, CountPrefix(ops, "Play:"));
            Assert.Equal(2, Text().Split("video upload failed").Length);
        }
        finally { log.Dispose(); try { System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { } }
    }

    // RED seam: the resolver ctor param does not exist yet. Reflection only asserts existence.
    [Fact]
    public void VideoStart_VideoResolverCtorParam_Exists()
    {
        IEnumerable<ParameterInfo> ps = typeof(DeviceSessionManager).GetConstructors().SelectMany(c => c.GetParameters());
        Assert.True(ps.Any(p => p.Name == "videoResolver"), "videoResolver ctor param missing (T100 seam not added yet)");
    }

    // Test 1: remote size 0 -> Upload to /root/video/ (UploadTarget non-wide, no SD), then Play(theme) after first Full frame.
    [Fact]
    public void VideoStart_VideoTheme_RemoteSizeZero_UploadThenPlayAfterFirstFullFrame()
    {
        using var rig = new Rig(VideoDoc(), () => new FileLink { PanelName = NonWide });
        bool played = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1);
        IReadOnlyList<string> ops = rig.File.Snapshot();
        int full = ops.ToList().IndexOf("frames:Full");
        int upload = ops.ToList().FindIndex(o => o.StartsWith("Upload:", StringComparison.Ordinal));
        int play = ops.ToList().FindIndex(o => o.StartsWith("Play:", StringComparison.Ordinal));

        Assert.True(played, "no Play:* op recorded within 2 s (video start missing)");
        Assert.True(full >= 0, "no frames:Full recorded (frame pipeline did not run)");
        Assert.True(upload >= 0, "no Upload:* op (remote size 0 must trigger upload)");
        Assert.Equal("Upload:/root/video/a.mp4", ops[upload]);
        Assert.True(upload < play, $"Upload must precede Play (upload={upload}, play={play})");
        Assert.Equal("Play:/root/video/a.mp4:True", ops[play]);
        Assert.True(play > full, $"Play must be recorded AFTER first Full frame (full={full}, play={play})");
    }

    // Test 2: remote size > 0 on the first probe (/tmp/video/) -> no Upload, Play only.
    [Fact]
    public void VideoStart_RemoteSizePositive_NoUploadPlayOnly()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;   // test-owned size value (any > 0)
        using var rig = new Rig(VideoDoc(), () => link);
        bool played = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1);
        IReadOnlyList<string> ops = rig.File.Snapshot();

        Assert.True(played, "no Play:* op recorded within 2 s (video start missing)");
        Assert.Equal(0, CountPrefix(ops, "Upload:"));
        Assert.Contains("Play:/tmp/video/a.mp4:True", ops);
        Assert.True(CountPrefix(ops, "Size:") >= 1, "no Size:* probe recorded");
    }

    // T160 (S01 5.8): after op 134 (FramesReady) two further full frames follow, 100 ms apart.
    [Fact]
    public void VideoStart_VideoTheme_TwoFullFramesAfterFramesReady()
    {
        using var rig = new Rig(VideoDoc(), () => new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial });
        int Fulls() => rig.File.Snapshot().SkipWhile(o => o != "FramesReady").Count(o => o == "frames:Full");
        bool ok = rig.Pump(() => Fulls() >= 2);
        List<string> ops = rig.File.Snapshot().ToList();

        Assert.True(ok, "fewer than 2 frames:Full after FramesReady: " + string.Join(",", ops));
        Assert.Contains("FramesReady", ops);
    }

    // T160 iter2: play or upload failure -> no extra full frames after the start attempt.
    [Fact]
    public void VideoStart_PlayFails_NoExtraFullFrames()
    {
        using var rig = new Rig(VideoDoc(), () => new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial, PlayReply = false });
        bool played = rig.Pump(() => rig.File.Snapshot().Any(o => o.StartsWith("Play:", StringComparison.Ordinal)));
        Thread.Sleep(300);
        rig.Ss.Advance(TimeSpan.FromMilliseconds(500));
        List<string> ops = rig.File.Snapshot().ToList();

        Assert.True(played, "no Play recorded");
        Assert.DoesNotContain("FramesReady", ops);
        Assert.True(ops.Count(o => o == "frames:Full") <= 1, "extra full frames: " + string.Join(",", ops));
    }

    [Fact]
    public void VideoStart_UploadFails_NoExtraFullFrames()
    {
        using var rig = new Rig(VideoDoc(), () => new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial, UploadReply = DeviceFileOutcome.Failed });
        bool up = rig.Pump(() => rig.File.Snapshot().Any(o => o.StartsWith("Upload:", StringComparison.Ordinal)));
        Thread.Sleep(300);
        rig.Ss.Advance(TimeSpan.FromMilliseconds(500));
        List<string> ops = rig.File.Snapshot().ToList();

        Assert.True(up, "no Upload recorded");
        Assert.DoesNotContain("FramesReady", ops);
        Assert.True(ops.Count(o => o == "frames:Full") <= 1, "extra full frames: " + string.Join(",", ops));
    }

    // T160 iter2: theme superseded during the 100 ms delay -> the second request is dropped (at most one full after FramesReady).
    [Fact]
    public void VideoStart_SupersededDuringDelay_NoSecondFullFrame()
    {
        using var rig = new Rig(VideoDoc(), () => new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial });
        DateTime limit = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (!rig.File.Snapshot().Contains("FramesReady") && DateTime.UtcNow < limit)
        {
            rig.Ss.Advance(TimeSpan.FromMilliseconds(500));
            Thread.Sleep(2);
        }
        Assert.Contains("FramesReady", rig.File.Snapshot());
        rig.Mgr.SetActiveTheme("Wch:" + SerialA, PlainDoc());
        Thread.Sleep(300);
        rig.Pump(() => false, 2);
        List<string> ops = rig.File.Snapshot().ToList();
        int afterReady = ops.SkipWhile(o => o != "FramesReady").Count(o => o == "frames:Full");

        Assert.True(afterReady <= 1, "second request not dropped: " + string.Join(",", ops));
    }

    // T160 iter2: session dropped (device removed) during the 100 ms delay -> no further request, no exception.
    [Fact]
    public void VideoStart_SessionDroppedDuringDelay_NoSecondFullFrame()
    {
        using var rig = new Rig(VideoDoc(), () => new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial });
        DateTime limit = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (!rig.File.Snapshot().Contains("FramesReady") && DateTime.UtcNow < limit)
        {
            rig.Ss.Advance(TimeSpan.FromMilliseconds(500));
            Thread.Sleep(2);
        }
        Assert.Contains("FramesReady", rig.File.Snapshot());
        rig.Found.Clear();
        rig.Rt.Advance(Rescan);
        Thread.Sleep(300);
        rig.Ss.Advance(TimeSpan.FromMilliseconds(500));
        int afterReady = rig.File.Snapshot().SkipWhile(o => o != "FramesReady").Count(o => o == "frames:Full");

        Assert.True(afterReady <= 1, "request after drop: " + afterReady);
    }

    // T117: saved sleep delay (minutes, clamped to the 1-byte wire field) reaches PrepareVideoStart.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(15, 15)]
    [InlineData(255, 255)]
    [InlineData(256, 255)]
    [InlineData(-1, 0)]
    [InlineData(int.MaxValue, 255)]
    public void VideoStart_SleepDelayMin_ClampedAndPassedToPrepareVideoStart(int configured, int expected)
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link, sleepDelayMin: configured);
        bool played = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1);
        IReadOnlyList<string> ops = rig.File.Snapshot();

        Assert.True(played, "no Play:* op recorded within 2 s (video start missing)");
        Assert.Equal(1, CountPrefix(ops, "Prepare:"));
        Assert.Contains($"Prepare:flip=0:sleep={expected}", ops);
    }

    // T963: op-125 video flip byte follows rotation only (180 = 1, else 0), never the saved album flip.
    [Theory]
    [InlineData(180, 0, 1)]
    [InlineData(180, 1, 1)]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1, 0)]
    public void VideoStart_FlipByteFollowsRotationOnly(int rotation, int savedFlip, int expected)
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link, rotation: rotation, flip: savedFlip);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");

        Assert.Equal($"Prepare:flip={expected}:sleep=0", Assert.Single(rig.File.Snapshot(), o => o.StartsWith("Prepare:", StringComparison.Ordinal)));
    }

    [Fact]
    public void VideoStart_LiveRotation_SendsOnlyOp125_NoStopNoReplay()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => rig.File.Snapshot().Contains("FramesReady")), "video start not finished");
        int before = rig.File.Snapshot().Count;
        List<string> VideoOps() => rig.File.Snapshot().Skip(before)
            .Where(o => o == "Stop" || o.StartsWith("Prepare:", StringComparison.Ordinal) || o.StartsWith("Play:", StringComparison.Ordinal)).ToList();

        rig.Mgr.SetRotation(Id, 180);
        rig.Pump(() => false, 1);
        Assert.Equal(new[] { "Prepare:flip=1:sleep=0" }, VideoOps());

        rig.Mgr.SetRotation(Id, 180);      // unchanged: nothing
        rig.Mgr.SetFlip(Id, 1);            // stored only: nothing
        rig.Pump(() => false, 1);
        Assert.Equal(new[] { "Prepare:flip=1:sleep=0" }, VideoOps());

        rig.Mgr.SetRotation(Id, 0);
        rig.Pump(() => false, 1);
        Assert.Equal(new[] { "Prepare:flip=1:sleep=0", "Prepare:flip=0:sleep=0" }, VideoOps());
    }

    [Theory]
    [InlineData(false)]   // theme without video element
    [InlineData(true)]    // hidden video element
    public void VideoStart_LiveRotation_WithoutVisibleVideo_NoOp125(bool hiddenVideo)
    {
        using var rig = new Rig(hiddenVideo ? VideoDoc(visible: false) : PlainDoc(), () => new FileLink { PanelName = NonWide });

        rig.Mgr.SetRotation(Id, 180);
        Assert.True(rig.Pump(() => rig.File.Snapshot().Contains("rotation:180")), "rotation 180 never reached the link");
        rig.Pump(() => false, 1);

        Assert.Equal(0, CountPrefix(rig.File.Snapshot(), "Prepare:"));
    }

    [Fact]
    public void VideoStart_ReconnectAt180_KeepsFlip1()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link, rotation: 180);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");

        link.FailSends = 1;
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 2), "Play not re-issued after link reopen");

        Assert.Equal("Prepare:flip=1:sleep=0", rig.File.Snapshot().Last(o => o.StartsWith("Prepare:", StringComparison.Ordinal)));
    }

    // Test 3: video -> non-video calls StopAsync and no Play; non-video -> video plays again.
    [Fact]
    public void VideoStart_SetActiveTheme_VideoToNonVideo_StopNoPlay_ThenVideoPlaysAgain()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");

        rig.Mgr.SetActiveTheme(Id, PlainDoc());
        Assert.True(rig.Pump(() => rig.File.Snapshot().Contains("Stop")), "StopAsync not recorded after video->non-video");
        int playsAfterStop = CountPrefix(rig.File.Snapshot(), "Play:");
        int stopAt = rig.File.Snapshot().ToList().IndexOf("Stop");
        Assert.Equal(1, playsAfterStop);
        Assert.True(stopAt >= 0);

        rig.Mgr.SetActiveTheme(Id, VideoDoc());
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 2), "Play not re-issued after non-video->video");
    }

    // Test 4: SetFlip / ApplyGlobalUnits / ApplyDisplayOptions with the same video theme -> no second Upload, no concurrent Play.
    [Fact]
    public void VideoStart_SameVideoTheme_SetFlipUnitsDisplay_NoSecondUpload_NoConcurrentPlay()
    {
        var link = new FileLink { PanelName = NonWide };   // size 0 -> first start uploads once
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");
        Assert.Equal(1, CountPrefix(rig.File.Snapshot(), "Upload:"));

        rig.Mgr.SetFlip(Id, 1);            // flip fixture 1, copied from DeviceSessionManagerTests.cs:870
        rig.Mgr.ApplyGlobalUnits(false);
        rig.Mgr.ApplyDisplayOptions(Id, true);
        rig.Pump(() => false, 2);             // bounded 2 s settle window: no condition exists for "no further ops"

        Assert.Equal(1, CountPrefix(rig.File.Snapshot(), "Upload:"));
        Assert.True(link.MaxPlayInFlight <= 1, $"Play overlapped (max in flight {link.MaxPlayInFlight})");
    }

    // Test 5 (guard, GREEN today by design): link without IDeviceFileLink/IDeviceVideoStartLink -> no calls, no throw.
    [Fact]
    public void VideoStart_LinkWithoutFileSeams_NoCallsNoThrow()
    {
        PlainLink? plain = null;
        using var rig = new Rig(VideoDoc(), () => plain = new PlainLink { PanelName = NonWide });
        bool sent = rig.Pump(() => plain!.Sends >= 1);

        Assert.True(sent, "frames not sent on plain link (session did not run)");
        Assert.True(plain!.Sends >= 1);
        Assert.False(rig.Links[0] is IDeviceFileLink, "guard precondition: plain link must not expose file seams");
        Assert.False(rig.Links[0] is IDeviceVideoStartLink, "guard precondition: plain link must not expose video start seam");
    }

    // Addendum test (RED): wide panel (WideGate=true) probes /mnt/UDISK/video/ after /tmp/video/ and plays the hit, no upload.
    [Fact]
    public void VideoStart_WidePanel_ProbesUdiskVideoPath_PlaysHitWithoutUpload()
    {
        var link = new FileLink { PanelName = Wide };
        link.RemoteSize["/mnt/UDISK/video/a.mp4"] = 4096;   // test-owned size (any > 0)
        using var rig = new Rig(VideoDoc(), () => link);
        bool played = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1);
        IReadOnlyList<string> ops = rig.File.Snapshot();

        Assert.True(played, "no Play:* op recorded for wide panel within 2 s");
        Assert.Contains("Size:/tmp/video/a.mp4", ops);
        Assert.Contains("Size:/mnt/UDISK/video/a.mp4", ops);
        Assert.Equal(0, CountPrefix(ops, "Upload:"));
        Assert.Contains("Play:/mnt/UDISK/video/a.mp4:True", ops);
    }

    // T118: a real link reopen (send failure -> Close + Open) replays the video start (S01:616); first Open is a no-op.
    [Fact]
    public void VideoStart_LinkReopenAfterSendFailure_ReplaysVideoStart()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");

        link.FailSends = 1;
        bool replayed = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 2);
        IReadOnlyList<string> ops = rig.File.Snapshot();

        Assert.True(replayed, "Play not re-issued after link reopen");
        Assert.Equal(2, CountPrefix(ops, "Play:"));
        Assert.Equal(0, CountPrefix(ops, "Upload:"));
        int close = ops.ToList().IndexOf("close");
        Assert.True(close >= 0 && ops.ToList().IndexOf("open", close) > close, "close then open not recorded");
        Assert.True(link.MaxPlayInFlight <= 1, $"Play overlapped (max in flight {link.MaxPlayInFlight})");
    }

    // T118 guard: no reopen -> exactly one Play (first Open at session start must not restart the video).
    [Fact]
    public void VideoStart_NoReopen_PlayStaysOne()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");
        rig.Pump(() => false, 2);   // bounded 2 s settle window

        Assert.Equal(1, CountPrefix(rig.File.Snapshot(), "Play:"));
    }

    // T149: poll NeedResend (device lost video state, S01:572) replays the video start without a link reopen.
    [Fact]
    public void VideoStart_NeedResendPoll_ReplaysVideoStart()
    {
        var link = new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");

        link.NeedResend = true;
        bool replayed = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 2);
        IReadOnlyList<string> ops = rig.File.Snapshot();

        Assert.True(replayed, "Play not re-issued after NeedResend poll");
        Assert.Equal(2, CountPrefix(ops, "Play:"));
        Assert.Equal(0, CountPrefix(ops, "Upload:"));
        Assert.DoesNotContain("close", ops);
        Assert.True(link.MaxPlayInFlight <= 1, $"Play overlapped (max in flight {link.MaxPlayInFlight})");
    }

    // T149: NeedResend with a non-video theme -> Stop re-sent, no Play.
    [Fact]
    public void VideoStart_NeedResendPoll_NonVideoTheme_StopResent()
    {
        var link = new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial };
        using var rig = new Rig(PlainDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Stop") >= 1), "first Stop missing");

        link.NeedResend = true;
        bool again = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Stop") >= 2);

        Assert.True(again, "Stop not re-sent after NeedResend poll");
        Assert.Equal(0, CountPrefix(rig.File.Snapshot(), "Play:"));
    }

    // T149 guard: polls without NeedResend -> exactly one Play.
    [Fact]
    public void VideoStart_PollNoResend_PlayStaysOne()
    {
        var link = new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");
        rig.Pump(() => false, 2);   // bounded 2 s settle window

        Assert.Equal(1, CountPrefix(rig.File.Snapshot(), "Play:"));
    }

    // T118: non-video theme + reopen -> Stop re-sent (StopSent reset), no Play.
    [Fact]
    public void VideoStart_NonVideoTheme_LinkReopen_StopResent()
    {
        var link = new FileLink { PanelName = NonWide };
        using var rig = new Rig(PlainDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Stop") >= 1), "first Stop missing");

        link.FailSends = 1;
        bool again = rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Stop") >= 2);
        IReadOnlyList<string> ops = rig.File.Snapshot();

        Assert.True(again, "Stop not re-sent after link reopen");
        Assert.Equal(0, CountPrefix(ops, "Play:"));
    }

    // T148: inner Open fails on reopen -> no replay (Play stays 1) even though a reopen was attempted.
    [Fact]
    public void VideoStart_ReopenOpenFails_NoReplay()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");

        link.FailOpens = 1000;
        link.FailSends = 1;
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "open") >= 2), "reopen not attempted");
        rig.Pump(() => false, 2);   // bounded 2 s settle window

        Assert.Equal(1, CountPrefix(rig.File.Snapshot(), "Play:"));
    }

    // T148: session without theme + reopen -> no Play, no exception on the reopen path.
    [Fact]
    public void VideoStart_ThemeNullAtReopen_NoPlayNoThrow()
    {
        var link = new FileLink { PanelName = NonWide };
        using var rig = new Rig(null, () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "frames:") >= 1), "first frame missing");

        link.FailSends = 1;
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "open") >= 2), "reopen not attempted");
        rig.Pump(() => false, 2);   // bounded 2 s settle window

        Assert.Equal(0, CountPrefix(rig.File.Snapshot(), "Play:"));
    }

    // T148: reopen of the wrapped link after the session was dropped -> no Play (video token cancelled).
    [Fact]
    public void VideoStart_ReopenAfterSessionDropped_NoPlay()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "first Play missing");

        // Counting wrapper owned by the session controller (private; reached by reflection, test-only).
        var sessions = (System.Collections.IDictionary)typeof(DeviceSessionManager)
            .GetField("_sessions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig.Mgr)!;
        object session = sessions[Id]!;
        object controller = session.GetType().GetProperty("Controller")!.GetValue(session)!;
        var counting = (IDeviceLink)controller.GetType()
            .GetField("_link", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!;

        // T1215: a runtime remove retires the link (Open refused), so drop the session by a per-device stop.
        Assert.True(rig.Mgr.SetRunState(Id, false));
        Assert.Equal(0, rig.Mgr.ActiveSessionCount);   // session really dropped before the reopen

        int opensBefore = CountPrefix(rig.File.Snapshot(), "open");
        counting.Close();
        Assert.True(counting.Open());
        Assert.Equal(opensBefore + 1, CountPrefix(rig.File.Snapshot(), "open"));   // real reopen happened on the dropped session
        rig.Pump(() => false, 2);   // bounded 2 s settle window

        Assert.Equal(1, CountPrefix(rig.File.Snapshot(), "Play:"));
    }

    // T966: a video theme start must stop any running video before it prepares and plays the next one.
    [Fact]
    public void VideoStart_VideoTheme_StopsBeforePrepareAndPlay()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => rig.File.Snapshot().Contains("FramesReady")), "video start not finished");

        IReadOnlyList<string> ops = rig.File.Snapshot();
        int stop = ops.ToList().FindIndex(o => o == "Stop");
        int prepare = ops.ToList().FindIndex(o => o.StartsWith("Prepare:", StringComparison.Ordinal));
        int play = ops.ToList().FindIndex(o => o.StartsWith("Play:", StringComparison.Ordinal));
        int ready = ops.ToList().FindIndex(o => o == "FramesReady");

        Assert.True(stop >= 0, "no Stop before video play");
        Assert.True(prepare >= 0 && play >= 0 && ready >= 0, "prepare/play/ready missing");
        Assert.True(stop < prepare, $"Stop must precede Prepare (stop={stop}, prepare={prepare})");
        Assert.True(prepare < play, $"Prepare must precede Play (prepare={prepare}, play={play})");
        Assert.True(play < ready, $"Play must precede FramesReady (play={play}, ready={ready})");
    }

    // T966: switching between two video themes sends Stop before the second Play.
    [Fact]
    public void VideoStart_SwitchTheme_SendsStopBeforeSecondPlay()
    {
        var link = new FileLink { PanelName = NonWide };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => rig.File.Snapshot().Contains("FramesReady")), "first video start not finished");

        rig.Mgr.SetActiveTheme(Id, VideoDoc());
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 2), "second Play missing");

        List<string> ops = rig.File.Snapshot().ToList();
        int secondPlay = ops.FindLastIndex(o => o.StartsWith("Play:", StringComparison.Ordinal));
        int lastStop = ops.FindLastIndex(o => o == "Stop");
        Assert.True(lastStop >= 0, "no Stop on theme switch");
        Assert.True(lastStop < secondPlay, $"Stop must precede the second Play (stop={lastStop}, play={secondPlay})");
    }

    // T966: StopAsync false = warning and continue with play.
    [Fact]
    public void VideoStart_StopFails_StillPlays()
    {
        var link = new FileLink { PanelName = NonWide, StopReply = false };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 1), "Play missing after failed Stop");
        Assert.Contains("Play:/tmp/video/a.mp4:True", rig.File.Snapshot());
    }

    // T966: Stop on a serial panel with a running video theme stops the panel video once.
    [Fact]
    public void SetRunState_False_SerialVideoTheme_SendsStopOnce()
    {
        var link = new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => rig.File.Snapshot().Contains("FramesReady")), "video start not finished");
        int before = rig.File.Snapshot().Count;

        Assert.True(rig.Mgr.SetRunState(Id, false));
        Assert.True(rig.Pump(() => rig.File.Snapshot().Skip(before).Contains("Stop")), "no Stop after SetRunState(false)");
        rig.Pump(() => false, 1);

        Assert.Equal(1, rig.File.Snapshot().Skip(before).Count(o => o == "Stop"));
    }

    // T966: Stop during a running chain, then Start: the stop goes out after that chain and before the new play.
    [Fact]
    public void SetRunState_StartRightAfterStop_StopGoesOutBeforeNewPlay()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var link = new FileLink { PanelName = NonWide, Kind = DeviceTransportKind.Serial, PlayEntered = entered, ReleasePlay = release };
        link.RemoteSize["/tmp/video/a.mp4"] = 4096;
        using var rig = new Rig(VideoDoc(), () => link);
        Assert.True(rig.Pump(() => entered.Task.IsCompleted), "first Play not entered");
        int before = rig.File.Snapshot().Count;

        Assert.True(rig.Mgr.SetRunState(Id, false));
        Assert.True(rig.Mgr.SetRunState(Id, true));
        rig.Pump(() => false, 1);
        Assert.DoesNotContain(rig.File.Snapshot().Skip(before), o => o == "Stop" || o.StartsWith("Play:", StringComparison.Ordinal));
        release.SetResult();
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Play:") >= 2), "second Play missing");
        rig.Pump(() => false, 1);

        List<string> ops = rig.File.Snapshot().Skip(before)
            .Where(o => o == "Stop" || o.StartsWith("Play:", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { "Stop", "Stop", "Play:/tmp/video/a.mp4:True" }, ops);   // Stop button, then pre-play stop
    }

    // T925: a live rotation is kept by the session; later theme (re)applies must not fall back to the start value.
    [Fact]
    public void LiveRotation_KeptByLaterThemeFlipAndDisplayOptions()
    {
        using var rig = new Rig(PlainDoc(), () => new FileLink { PanelName = NonWide });

        Assert.True(rig.Mgr.SetRotation(Id, 90));
        Assert.True(rig.Pump(() => rig.File.Snapshot().Contains("rotation:90")), "rotation 90 never reached the link");
        rig.Mgr.SetActiveTheme(Id, PlainDoc());
        rig.Mgr.SetFlip(Id, 1);
        rig.Mgr.ApplyDisplayOptions(Id, true);
        rig.Pump(() => false, 1);

        Assert.Equal("rotation:90", rig.File.Snapshot().Last(o => o.StartsWith("rotation:", StringComparison.Ordinal)));
    }

    // T925: a controller reconnect (send failure -> close + reopen) sends the live brightness.
    [Fact]
    public void LiveBrightness_SentAgainAfterReconnect()
    {
        using var rig = new Rig(PlainDoc(), () => new FileLink { PanelName = NonWide });

        Assert.True(rig.Mgr.SetBrightness(Id, 30));
        Assert.True(rig.Pump(() => rig.File.Snapshot().Contains("brightness:30")), "brightness 30 never reached the link");
        int before = rig.File.Snapshot().Count;
        rig.File.FailSends = 1;
        rig.Mgr.SetActiveTheme(Id, PlainDoc());   // forces a full frame, which fails
        bool resent = rig.Pump(() => rig.File.Snapshot().Skip(before).SkipWhile(o => o != "open").Contains("brightness:30"));

        Assert.True(resent, "no brightness:30 after the reopen");
    }

    [Fact]
    public void LiveSettings_UnknownDevice_False()
    {
        using var rig = new Rig(PlainDoc(), () => new FileLink { PanelName = NonWide });

        Assert.False(rig.Mgr.SetBrightness("nope", 30));
        Assert.False(rig.Mgr.SetRotation("nope", 90));
    }

    // T925: the transport holds the port during an upload, so ticks must not wait for it under the manager lock.
    [Theory]
    [InlineData(DeviceFileOutcome.Ok)]
    [InlineData(null)]
    public async Task Upload_Blocked_CallsReturnAndNoFrames_FramesContinueAfter(DeviceFileOutcome? reply)
    {
        var hold = new TaskCompletionSource<DeviceFileOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var rig = new Rig(VideoDoc(), () => new FileLink { PanelName = NonWide, UploadHold = hold });
        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "Upload:") == 1), "upload never started");
        int frames = CountPrefix(rig.File.Snapshot(), "frames:");

        Task calls = Task.Run(() =>
        {
            rig.Mgr.SetBrightness(Id, 30);
            rig.Mgr.SetActiveTheme(Id, VideoDoc());
            for (int i = 0; i < 5; i++) rig.Ss.Advance(TimeSpan.FromMilliseconds(500));
        });
        await calls.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(frames, CountPrefix(rig.File.Snapshot(), "frames:"));

        if (reply is { } outcome) hold.SetResult(outcome);
        else hold.SetException(new IOException("upload"));

        Assert.True(rig.Pump(() => CountPrefix(rig.File.Snapshot(), "frames:") > frames), "frames did not continue");
    }
}
