// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// T1223: the LOADING picture stays at least 1500 ms when sessions start again after an unlock.
public class LoadingAfterUnlockTests
{
    private const int TickMs = 100;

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

    private class FakeLink : IDeviceLink
    {
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    private sealed class VideoLink : FakeLink, IDeviceFileLink, IDeviceVideoStartLink
    {
        public int Plays;
        public Task<StorageInfo?> ReadStorageAsync(CancellationToken ct) => Task.FromResult<StorageInfo?>(null);
        public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>?>(null);
        public Task<bool> DeleteAsync(string path, CancellationToken ct) => Task.FromResult(false);
        public Task<long> SizeAsync(string path, CancellationToken ct) => Task.FromResult(4096L);
        public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct) => Task.FromResult(DeviceFileOutcome.Ok);
        public Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct) { Interlocked.Increment(ref Plays); return Task.FromResult(true); }
        public Task<bool> PlayImageAsync(string path, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> StopAsync(CancellationToken ct) => Task.FromResult(true);
        public bool PrepareVideoStart(int imageFlip, int sleepDelay) => true;
        public bool FramesReady() => true;
    }

    private sealed class FakeSource : IFrameSource
    {
        private int _renders;
        public int Renders => Volatile.Read(ref _renders);

        public Bgra32Image RenderNext()
        {
            int n = Interlocked.Increment(ref _renders);
            var px = new uint[480 * 320];
            Array.Fill(px, 0xFF000000u | (uint)n);
            return new Bgra32Image(480, 320, px);
        }
    }

    private sealed class Rig
    {
        private readonly List<DeviceCandidate> _found = new();
        private readonly FakeScheduler _runtimeScheduler = new();
        public readonly FakeScheduler Scheduler = new();
        public readonly List<FakeSource> Sources = new();
        public readonly DeviceSessionManager Manager;
        public bool Ready = true;
        public int LoadingFrames;
        public Func<FakeLink> MakeLink = () => new FakeLink();

        public Rig(OpenThemeDocument? theme = null)
        {
            theme ??= new OpenThemeDocument { Name = "A", RefreshMs = TickMs };
            var runtime = new DeviceRuntime(() => _found.ToList(), _ => MakeLink(), _runtimeScheduler);
            Manager = new DeviceSessionManager(
                runtime,
                _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()),
                (_, _) => { var s = new FakeSource(); Sources.Add(s); return s; },
                Scheduler,
                new SchedulerClock(Scheduler),
                videoResolver: _ => ("clip.bin", new byte[] { 1 }),
                isTelemetryReady: () => Ready,
                loadingFrameFactory: _ => { LoadingFrames++; return new Bgra32Image(480, 320, new uint[480 * 320]); });
            runtime.StartDiscovery();
            // The mark is taken at a non-zero clock value.
            Run(10_000);
        }

        public long NowMs => (long)Scheduler.Now.TotalMilliseconds;

        public void Mark(long ageMs = 0) => Manager.MarkUnlockStart(NowMs - ageMs);

        public void Connect(string serial = "SN-A")
        {
            _found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, serial, ""));
            _runtimeScheduler.Advance(TimeSpan.FromSeconds(2));
        }

        public void Disconnect(string serial = "SN-A")
        {
            _found.RemoveAll(c => c.Serial == serial);
            _runtimeScheduler.Advance(TimeSpan.FromSeconds(2));
        }

        public void Run(int ms) => Scheduler.Advance(TimeSpan.FromMilliseconds(ms));
    }

    private static void AssertFloor(Rig rig, FakeSource source)
    {
        rig.Run(TickMs);
        Assert.Equal(1, rig.LoadingFrames);
        Assert.Equal(0, source.Renders);
        rig.Run(1400 - TickMs);
        Assert.Equal(0, source.Renders);
        rig.Run(200);
        Assert.True(source.Renders >= 1, "theme frame expected at 1600 ms");
    }

    private static void AssertNoFloor(Rig rig, FakeSource source)
    {
        rig.Run(TickMs);
        Assert.True(source.Renders >= 1, "theme frame expected on the first tick");
        Assert.Equal(0, rig.LoadingFrames);
    }

    [Fact]
    public void Unlock_with_ready_data_shows_loading_for_1500_ms()
    {
        var rig = new Rig();
        rig.Mark();
        rig.Connect();
        AssertFloor(rig, rig.Sources.Single());
    }

    [Fact]
    public void Unlock_with_video_theme_shows_loading_then_starts_the_video()
    {
        var theme = new OpenThemeDocument
        {
            Name = "V",
            RefreshMs = TickMs,
            Elements = new List<OpenElement> { new OpenVideoElement { Kind = "video", Id = "v1", Title = "", Visible = true, Alpha = 255, Fit = "fill", Source = "a.mp4" } },
        };
        var link = new VideoLink();
        var rig = new Rig(theme) { MakeLink = () => link };
        rig.Mark();
        rig.Connect();
        AssertFloor(rig, rig.Sources.Single());
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref link.Plays) >= 1, TimeSpan.FromSeconds(5)), "video was not started");
    }

    [Fact]
    public void App_start_without_mark_shows_the_theme_at_once()
    {
        var rig = new Rig();
        rig.Connect();
        AssertNoFloor(rig, rig.Sources.Single());
    }

    [Fact]
    public void Theme_change_after_unlock_start_has_no_loading_picture()
    {
        var rig = new Rig();
        rig.Mark();
        rig.Connect();
        rig.Run(2000);
        int loading = rig.LoadingFrames;
        rig.Manager.SetActiveTheme("Wch:SN-A", new OpenThemeDocument { Name = "B", RefreshMs = TickMs });
        rig.Run(TickMs);
        Assert.True(rig.Sources.Last().Renders >= 1);
        Assert.Equal(loading, rig.LoadingFrames);
    }

    [Fact]
    public void Theme_change_while_loading_still_counts_the_first_live_frame()
    {
        var rig = new Rig { Ready = false };
        rig.Connect();
        rig.Manager.SetActiveTheme("Wch:SN-A", new OpenThemeDocument { Name = "B", RefreshMs = TickMs });
        rig.Run(2 * TickMs);

        Assert.True(rig.Sources.Last().Renders >= 1);
        Assert.True(rig.Manager.AllSessionsSentFirstFrame);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Data_never_ready_ends_loading_at_10_s(bool marked)
    {
        var rig = new Rig { Ready = false };
        if (marked) rig.Mark();
        rig.Connect();
        FakeSource source = rig.Sources.Single();
        rig.Run(9900);
        Assert.Equal(0, source.Renders);
        rig.Run(100);
        Assert.True(source.Renders >= 1, "theme frame expected at 10 s");
    }

    [Fact]
    public void Mark_older_than_30_s_is_ignored()
    {
        var rig = new Rig();
        rig.Run(30_000);
        rig.Mark(ageMs: 30_001);
        rig.Connect();
        AssertNoFloor(rig, rig.Sources.Single());
    }

    [Fact]
    public void Mark_of_exactly_30_s_still_counts()
    {
        var rig = new Rig();
        rig.Run(30_000);
        rig.Mark(ageMs: 30_000);
        rig.Connect();
        AssertFloor(rig, rig.Sources.Single());
    }

    [Fact]
    public void Each_panel_gets_the_floor_once()
    {
        var rig = new Rig();
        rig.Mark();
        rig.Connect("SN-A");
        rig.Run(2000);
        rig.Connect("SN-B");
        FakeSource second = rig.Sources.Last();
        rig.Run(1400);
        Assert.Equal(0, second.Renders);
        rig.Run(200);
        Assert.True(second.Renders >= 1);
    }

    [Fact]
    public void Reconnect_without_a_new_unlock_has_no_floor()
    {
        var rig = new Rig();
        rig.Mark();
        rig.Connect();
        rig.Run(2000);
        rig.Disconnect();
        int loading = rig.LoadingFrames;
        rig.Connect();
        FakeSource source = rig.Sources.Last();
        rig.Run(TickMs);
        Assert.True(source.Renders >= 1);
        Assert.Equal(loading, rig.LoadingFrames);
    }

    // Source-text wiring pin: the unlock branch marks before discovery.
    [Fact]
    public void Unlock_branch_marks_the_sessions_before_discovery()
    {
        const string rel = @"OpenTurzx.App\Shell\Adapters.cs";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", rel))) dir = dir.Parent;
        Assert.NotNull(dir);
        string src = File.ReadAllText(Path.Combine(dir!.FullName, "src", rel));
        int at = src.IndexOf("void OnSessionSwitch(", StringComparison.Ordinal);
        int end = src.IndexOf("void OnPowerModeChanged(", StringComparison.Ordinal);
        Assert.True(at >= 0 && end > at, "OnSessionSwitch not found");
        string body = src[at..end];
        string unlock = body[body.IndexOf("SessionSwitchReason.SessionUnlock", StringComparison.Ordinal)..];
        int mark = unlock.IndexOf("Sessions.MarkUnlockStart(System.Environment.TickCount64);", StringComparison.Ordinal);
        int discover = unlock.IndexOf("Runtime.StartDiscovery()", StringComparison.Ordinal);
        Assert.True(mark >= 0 && discover > mark, "mark must come before discovery");
    }
}
