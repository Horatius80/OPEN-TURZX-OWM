// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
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

// S02 sec 3.5, 4 (controller per device); S08 4.3 (per-device activeTheme, rotation), 5.5 (multi-device).
// GREEN: DeviceSessionManager and DeviceRuntime.TryGetLink are implemented.
public class DeviceSessionManagerTests
{
    private static readonly TimeSpan Rescan = TimeSpan.FromSeconds(2);
    private const string SerialA = "SN-A";
    private const string SerialB = "SN-B";

    // Fake scheduler (same contract as DeviceRuntimeTests): Advance runs due ticks in due-time order.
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
        public int ActiveJobs => _jobs.Count(j => !j.Cancelled);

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

    // Clock view over the session scheduler so frame ticks see the scheduler's current time.
    private sealed class SchedulerClock : ITimeSource
    {
        private readonly FakeScheduler _s;
        public SchedulerClock(FakeScheduler s) => _s = s;
        public long MonotonicMs => (long)_s.Now.TotalMilliseconds;
    }

    // Fake link: always opens, records control calls, counts frame sends.
    private class FakeLink : IDeviceLink, IDeviceIdentity
    {
        public string? PanelName { get; init; }
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs { get; init; }
        public List<string> Log { get; } = new();
        public int SendCount { get; private set; }
        public bool FailSend { get; set; }
        public List<byte[]> Payloads { get; } = new();

        public bool Open() { Log.Add("open"); return true; }
        public void Close() => Log.Add("close");
        public bool SetBrightness(int percent) { Log.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { Log.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() { Log.Add("poweroff"); return true; }
        public bool Wake() { Log.Add("wake"); return true; }

        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            SendCount++;
            Payloads.Add(payload);
            return !FailSend;
        }
    }

    private sealed class StopLink : FakeLink, IVideoStopLink
    {
        public int StopCalls { get; private set; }
        public bool StopOk { get; set; } = true;
        public bool StopThrows { get; set; }
        public Action? OnStop { get; set; }

        public bool StopVideo()
        {
            StopCalls++;
            OnStop?.Invoke();
            if (StopThrows) throw new InvalidOperationException();
            return StopOk;
        }
    }

    // Fake render source: every render differs so idle-skip never drops a frame. Counts renders.
    private sealed class FakeSource : IFrameSource
    {
        private readonly int W;
        private readonly int H;

        public FakeSource(OpenThemeDocument doc, int w = 64, int h = 32) { Doc = doc; W = w; H = h; }
        public OpenThemeDocument Doc { get; }
        public int Renders { get; private set; }

        public Bgra32Image RenderNext()
        {
            Renders++;
            var px = new uint[W * H];
            Array.Fill(px, 0xFF000000u | (uint)Renders);
            return new Bgra32Image(W, H, px);
        }
    }

    private sealed class Rig
    {
        public readonly List<DeviceCandidate> Found = new();
        public readonly FakeScheduler RuntimeScheduler = new();
        public readonly FakeScheduler SessionScheduler = new();
        public readonly Dictionary<string, List<FakeLink>> Links = new();
        public readonly List<FakeSource> Sources = new();
        public readonly List<OpenThemeDocument> FactoryDocs = new();
        public readonly DeviceRuntime Runtime;
        public Func<string, DeviceSessionConfig?> Config = _ => null;
        public string? Panel;
        public int CanvasW = 64;
        public int CanvasH = 32;
        public bool StopSeam;
        public Func<FakeLink>? MakeLink;
        public Func<OpenThemeDocument, (string, byte[])?>? VideoResolver;
        public DeviceSessionManager? Manager;
        public readonly List<List<TelemetryBinding>> Demand = new();

        public Rig()
        {
            Runtime = new DeviceRuntime(
                () => Found.ToList(),
                c =>
                {
                    string id = IdOf(c.Serial);
                    FakeLink link = MakeLink is not null
                        ? MakeLink()
                        : StopSeam
                        ? new StopLink { MinPeriodMs = LinkMinPeriodMs, PanelName = Panel }
                        : new FakeLink { MinPeriodMs = LinkMinPeriodMs, PanelName = Panel };
                    if (!Links.TryGetValue(id, out List<FakeLink>? list)) Links[id] = list = new List<FakeLink>();
                    list.Add(link);
                    return link;
                },
                RuntimeScheduler);
        }

        public static string IdOf(string serial) => $"Wch:{serial}";

        public FakeLink LastLink(string serial) => Links[IdOf(serial)].Last();

        public int LinkMinPeriodMs;

        public void Start(IDeviceScheduler? sessionScheduler = null)
        {
            Manager = new DeviceSessionManager(
                Runtime,
                id => Config(id),
                (doc, _) =>
                {
                    FactoryDocs.Add(doc);
                    var src = new FakeSource(doc, CanvasW, CanvasH);
                    Sources.Add(src);
                    return src;
                },
                sessionScheduler ?? SessionScheduler,
                new SchedulerClock(SessionScheduler),
                demandSink: set => Demand.Add(set.ToList()),
                videoResolver: VideoResolver);
            Runtime.StartDiscovery();
        }

        public void Add(string serial) =>
            Found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, serial, ""));

        public void Remove(string serial) => Found.RemoveAll(c => c.Serial == serial);

        // One runtime rescan: opens new candidates, closes vanished ones.
        public void Discover() => RuntimeScheduler.Advance(Rescan);

        public void Run(TimeSpan by) => SessionScheduler.Advance(by);
    }

    [Fact]
    public void Connected_device_starts_one_session_that_drives_frames_and_rotation_to_its_link()
    {
        var theme = new OpenThemeDocument { Name = "A" };
        var rig = new Rig { Config = _ => new DeviceSessionConfig(theme, 90, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        Assert.Equal(DeviceRuntimeState.Connected, rig.Runtime.Devices.Single().State);

        rig.Run(TimeSpan.FromSeconds(5));

        FakeLink link = rig.LastLink(SerialA);
        Assert.Equal(1, rig.Manager!.ActiveSessionCount);
        Assert.Same(theme, rig.FactoryDocs.Single());
        Assert.Contains("rotation:90", link.Log);
        Assert.True(link.SendCount >= 2, $"expected frames on the link, got {link.SendCount}");
        Assert.True(rig.Sources.Single().Renders >= 2, "session source was never rendered");
    }

    [Fact]
    public void Connected_device_without_active_theme_runs_black_frames_and_never_builds_a_theme_source()
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(null, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();

        rig.Run(TimeSpan.FromSeconds(5));

        Assert.Equal(1, rig.Manager!.ActiveSessionCount);
        Assert.Empty(rig.FactoryDocs);
        Assert.True(rig.LastLink(SerialA).SendCount >= 1, "S02 C7: no theme must still send a black FULL frame");
    }

    [Fact]
    public void Connected_device_without_config_has_no_session_and_no_frames()
    {
        var rig = new Rig { Config = _ => null };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();

        rig.Run(TimeSpan.FromSeconds(5));

        Assert.Contains("open", rig.LastLink(SerialA).Log);
        Assert.Equal(0, rig.Manager!.ActiveSessionCount);
        Assert.Equal(0, rig.SessionScheduler.ActiveJobs);
        Assert.Equal(0, rig.LastLink(SerialA).SendCount);
    }

    [Fact]
    public void Disconnect_stops_session_timer_and_no_further_frames_reach_the_link()
    {
        var theme = new OpenThemeDocument { Name = "A" };
        var rig = new Rig { Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        FakeLink link = rig.LastLink(SerialA);
        int sendsBefore = link.SendCount;
        Assert.True(sendsBefore >= 1, "precondition: frames flowing before disconnect");

        rig.Remove(SerialA);
        rig.Discover();
        Assert.Contains("close", link.Log);
        Assert.Equal(0, rig.Manager!.ActiveSessionCount);
        Assert.Equal(0, rig.SessionScheduler.ActiveJobs);

        rig.Run(TimeSpan.FromSeconds(5));
        Assert.Equal(sendsBefore, link.SendCount);
    }

    [Fact]
    public void Reconnect_creates_a_new_session_with_a_new_source_and_frames_flow_again()
    {
        var theme = new OpenThemeDocument { Name = "A" };
        var rig = new Rig { Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        rig.Remove(SerialA);
        rig.Discover();

        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));

        Assert.Equal(2, rig.Links[Rig.IdOf(SerialA)].Count);
        Assert.Equal(2, rig.FactoryDocs.Count);
        Assert.Equal(2, rig.Sources.Count);
        Assert.Equal(1, rig.Manager!.ActiveSessionCount);
        Assert.Equal(1, rig.SessionScheduler.ActiveJobs);
        Assert.True(rig.Sources[1].Renders >= 1, "new session source was never rendered");
        Assert.True(rig.LastLink(SerialA).SendCount >= 1, "reconnected link received no frames");
    }

    [Fact]
    public void Known_panel_88inch_session_with_rotation_180_sends_480x1920_mapped_frame_and_device_rotation_once()
    {
        // S02 2.2a: 1920x480 theme on 88inch (B 480x1920), u=180 -> mapped buffer 480x1920. The session must
        // forward the panel identity through its link wrapper, otherwise the known-panel rule is skipped.
        var doc = new OpenThemeDocument { Name = "Wide" };
        var rig = new Rig
        {
            Panel = "88inch",
            CanvasW = 1920,
            CanvasH = 480,
            Config = _ => new DeviceSessionConfig(doc, 180, new FrameDeviceSettings()),
        };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(5));

        FakeLink link = rig.LastLink(SerialA);
        Assert.Equal(1, link.Log.Count(l => l == "rotation:180"));
        Assert.NotEmpty(link.Payloads);
        Assert.Equal(480 * 1920 * 4, link.Payloads[0].Length);
    }

    [Fact]
    public void Two_devices_run_independent_sessions_each_with_its_own_theme_and_rotation()
    {
        var docA = new OpenThemeDocument { Name = "A" };
        var docB = new OpenThemeDocument { Name = "B" };
        var rig = new Rig
        {
            Config = id => id == Rig.IdOf(SerialA)
                ? new DeviceSessionConfig(docA, 0, new FrameDeviceSettings())
                : new DeviceSessionConfig(docB, 180, new FrameDeviceSettings()),
        };
        rig.Start();
        rig.Add(SerialA);
        rig.Add(SerialB);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(5));

        FakeLink a = rig.LastLink(SerialA);
        FakeLink b = rig.LastLink(SerialB);
        Assert.Equal(2, rig.Manager!.ActiveSessionCount);
        Assert.Contains(docA, rig.FactoryDocs);
        Assert.Contains(docB, rig.FactoryDocs);
        Assert.Contains("rotation:0", a.Log);
        Assert.Contains("rotation:180", b.Log);
        Assert.True(a.SendCount >= 1 && b.SendCount >= 1, "both devices must receive frames");

        int aBefore = a.SendCount;
        int bBefore = b.SendCount;
        rig.Remove(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(5));

        Assert.Equal(1, rig.Manager!.ActiveSessionCount);
        Assert.Equal(aBefore, a.SendCount);
        Assert.True(b.SendCount > bBefore, "removing device A must not stop device B");
    }

    [Fact]
    public void SetActiveTheme_on_connected_device_makes_next_frames_come_from_the_new_theme()
    {
        var docA = new OpenThemeDocument { Name = "A" };
        var docB = new OpenThemeDocument { Name = "B" };
        var rig = new Rig { Config = _ => new DeviceSessionConfig(docA, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        FakeSource srcA = rig.Sources.Single();
        FakeLink link = rig.LastLink(SerialA);
        int rendersABefore = srcA.Renders;
        int sendsBefore = link.SendCount;

        rig.Manager!.SetActiveTheme(Rig.IdOf(SerialA), docB);
        rig.Run(TimeSpan.FromSeconds(5));

        FakeSource srcB = rig.Sources.Single(s => s.Doc == docB);
        Assert.Contains(docB, rig.FactoryDocs);
        Assert.True(srcB.Renders >= 1, "new theme source was never rendered");
        Assert.Equal(rendersABefore, srcA.Renders);
        Assert.True(link.SendCount > sendsBefore, "frames must keep flowing after the theme switch");
        Assert.Equal(1, rig.Manager.ActiveSessionCount);
    }

    [Fact]
    public void Dispose_stops_all_sessions_and_their_timers()
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(new OpenThemeDocument { Name = "X" }, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Add(SerialB);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        FakeLink a = rig.LastLink(SerialA);
        FakeLink b = rig.LastLink(SerialB);
        int aBefore = a.SendCount;
        int bBefore = b.SendCount;
        Assert.True(aBefore >= 1 && bBefore >= 1, "precondition: both sessions sending before dispose");

        rig.Manager!.Dispose();

        Assert.Equal(0, rig.Manager.ActiveSessionCount);
        Assert.Equal(0, rig.SessionScheduler.ActiveJobs);
        rig.Run(TimeSpan.FromSeconds(5));
        Assert.Equal(aBefore, a.SendCount);
        Assert.Equal(bBefore, b.SendCount);
    }

    [Fact]
    public void Stop_ends_the_session_without_closing_the_link_and_survives_reconnect()
    {
        var theme = DemandTheme("A", BarOn("cpu.load"));
        var rig = new Rig { Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        FakeLink first = rig.LastLink(SerialA);
        int sent = first.SendCount;
        Assert.True(sent >= 1, "precondition: session sending before stop");

        Assert.True(rig.Manager!.SetRunState(Rig.IdOf(SerialA), false));
        Assert.True(rig.Manager.SetRunState(Rig.IdOf(SerialA), false));
        rig.Run(TimeSpan.FromSeconds(5));

        Assert.Equal(0, rig.Manager.ActiveSessionCount);
        Assert.Equal(0, rig.SessionScheduler.ActiveJobs);
        Assert.Equal(sent, first.SendCount);
        Assert.DoesNotContain("close", first.Log);
        Assert.Empty(rig.Demand.Last());

        rig.Remove(SerialA);
        rig.Discover();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(5));

        FakeLink second = rig.LastLink(SerialA);
        Assert.NotSame(first, second);
        Assert.Equal(0, rig.Manager.ActiveSessionCount);
        Assert.Equal(0, second.SendCount);
    }

    private static (Rig rig, StopLink link) StopFixture()
    {
        var theme = DemandTheme("A", BarOn("cpu.load"));
        var rig = new Rig { StopSeam = true, Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        var link = (StopLink)rig.LastLink(SerialA);
        Assert.Equal(1, link.StopCalls); // the runtime's own stop on connect
        Assert.Equal(1, rig.Manager!.ActiveSessionCount);
        return (rig, link);
    }

    [Fact]
    public void Stop_sends_the_video_stop_before_the_session_is_dropped()
    {
        var (rig, link) = StopFixture();
        int sessions = -1, jobs = -1;
        link.OnStop = () =>
        {
            sessions = rig.Manager!.ActiveSessionCount;
            jobs = rig.SessionScheduler.ActiveJobs;
        };

        Assert.True(rig.Manager!.SetRunState(Rig.IdOf(SerialA), false));

        Assert.Equal(2, link.StopCalls);
        Assert.Equal(1, sessions);
        Assert.Equal(1, jobs);
        Assert.Equal(0, rig.Manager.ActiveSessionCount);
        Assert.Equal(0, rig.SessionScheduler.ActiveJobs);
        Assert.DoesNotContain("close", link.Log);
    }

    // T865: file link whose first video play stays in flight until Release is set.
    private sealed class HeldVideoLink : FakeLink, IVideoStopLink, IDeviceFileLink, IDeviceVideoStartLink
    {
        private int _plays;
        private int _stops;
        public List<string> VideoOps { get; } = new();
        public TaskCompletionSource PlayEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new();
        public TaskCompletionSource LateStop { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Stops => Volatile.Read(ref _stops);

        private void Record(string op) { lock (VideoOps) VideoOps.Add(op); }

        public bool StopVideo()
        {
            Record("stop");
            if (Interlocked.Increment(ref _stops) == 2) LateStop.TrySetResult(); // 1 = stop on connect
            return true;
        }

        public async Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _plays) > 1) return true;
            PlayEntered.TrySetResult();
            await Release.Task.ConfigureAwait(false); // command already on the wire: not cancellable
            Record("play");
            return true;
        }

        public long StoredSize { get; init; } = 1;
        public TaskCompletionSource? StorageHold { get; init; }
        public TaskCompletionSource StorageEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Uploads;

        public async Task<StorageInfo?> ReadStorageAsync(CancellationToken ct)
        {
            StorageEntered.TrySetResult();
            if (StorageHold is { } hold) await hold.Task.ConfigureAwait(false);
            return null;
        }
        public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>?>(null);
        public Task<bool> DeleteAsync(string path, CancellationToken ct) => Task.FromResult(false);
        public Task<long> SizeAsync(string path, CancellationToken ct) => Task.FromResult(StoredSize);
        public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct)
        {
            Interlocked.Increment(ref Uploads);
            return Task.FromResult(DeviceFileOutcome.Ok);
        }
        public Task<bool> PlayImageAsync(string path, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> StopAsync(CancellationToken ct) => Task.FromResult(true);
        public bool PrepareVideoStart(int imageFlip, int sleepDelay) => true;
        public bool FramesReady() => true;
    }

    private static async Task<(Rig rig, HeldVideoLink link)> HeldVideoFixture()
    {
        var theme = DemandTheme("V", new OpenVideoElement { Kind = "video", Id = "v1", Title = "", Visible = true, Alpha = 255, Fit = "fill" });
        var rig = new Rig
        {
            MakeLink = () => new HeldVideoLink { PanelName = "5inch" },
            VideoResolver = _ => ("a.mp4", new byte[] { 1 }),
            Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()),
        };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        var link = (HeldVideoLink)rig.LastLink(SerialA);
        await link.PlayEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        return (rig, link);
    }

    [Fact]
    public async Task Stop_is_sent_after_an_in_flight_video_command()
    {
        var (rig, link) = await HeldVideoFixture();
        using DeviceSessionManager mgr = rig.Manager!;

        Assert.True(mgr.SetRunState(Rig.IdOf(SerialA), false));
        Assert.Equal(0, mgr.ActiveSessionCount);
        // Set off the test context so the video chain and its follow-up run inline.
        await Task.Run(() => link.Release.SetResult());
        await link.LateStop.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(new[] { "stop", "play", "stop" }, link.VideoOps);
    }

    [Fact]
    public async Task Run_again_before_the_video_chain_ends_sends_no_late_stop()
    {
        var (rig, link) = await HeldVideoFixture();
        using DeviceSessionManager mgr = rig.Manager!;
        string id = Rig.IdOf(SerialA);

        Assert.True(mgr.SetRunState(id, false));
        Assert.True(mgr.SetRunState(id, true));
        await Task.Run(() => link.Release.SetResult());

        Assert.Equal(1, link.Stops);
    }

    [Fact]
    public void Stop_twice_sends_one_video_stop_per_running_session()
    {
        var (rig, link) = StopFixture();
        string id = Rig.IdOf(SerialA);

        Assert.True(rig.Manager!.SetRunState(id, false));
        Assert.True(rig.Manager.SetRunState(id, false));
        Assert.Equal(2, link.StopCalls);

        Assert.True(rig.Manager.SetRunState(id, true));
        Assert.True(rig.Manager.SetRunState(id, false));
        Assert.Equal(3, link.StopCalls);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Failing_video_stop_still_drops_the_session(bool throws, bool ok)
    {
        var (rig, link) = StopFixture();
        link.StopThrows = throws;
        link.StopOk = ok;

        Assert.True(rig.Manager!.SetRunState(Rig.IdOf(SerialA), false));

        Assert.Equal(2, link.StopCalls);
        Assert.Equal(0, rig.Manager.ActiveSessionCount);
    }

    [Fact]
    public void Stop_of_unknown_disconnected_or_disposed_sends_no_video_stop()
    {
        var (rig, link) = StopFixture();

        Assert.True(rig.Manager!.SetRunState(Rig.IdOf(SerialB), false));
        Assert.Equal(1, link.StopCalls);

        rig.Remove(SerialA);
        rig.Discover();
        Assert.True(rig.Manager.SetRunState(Rig.IdOf(SerialA), false));
        Assert.Equal(1, link.StopCalls);

        rig.Manager.Dispose();
        Assert.False(rig.Manager.SetRunState(Rig.IdOf(SerialA), false));
        Assert.Equal(1, link.StopCalls);
    }

    [Fact]
    public void IsRunning_follows_stop_and_restart_of_a_connected_device()
    {
        var (rig, _) = StopFixture();
        string id = Rig.IdOf(SerialA);

        Assert.True(rig.Manager!.IsRunning(id));
        Assert.True(rig.Manager.SetRunState(id, false));
        Assert.False(rig.Manager.IsRunning(id));
        Assert.True(rig.Manager.SetRunState(id, true));
        Assert.True(rig.Manager.IsRunning(id));
    }

    [Fact]
    public void IsRunning_is_false_for_unknown_id_and_after_dispose()
    {
        var (rig, _) = StopFixture();

        Assert.False(rig.Manager!.IsRunning(Rig.IdOf(SerialB)));
        Assert.True(rig.Manager.IsRunning(Rig.IdOf(SerialA)), "precondition: running before dispose");
        rig.Manager.Dispose();
        Assert.False(rig.Manager.IsRunning(Rig.IdOf(SerialA)));
    }

    [Fact]
    public void Start_after_stop_creates_a_session_again()
    {
        var theme = DemandTheme("A", BarOn("cpu.load"));
        var rig = new Rig { Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        Assert.True(rig.Manager!.SetRunState(Rig.IdOf(SerialA), true));
        Assert.True(rig.Manager.SetRunState(Rig.IdOf(SerialA), false));
        FakeLink link = rig.LastLink(SerialA);
        int sent = link.SendCount;

        Assert.True(rig.Manager.SetRunState(Rig.IdOf(SerialA), true));
        rig.Run(TimeSpan.FromSeconds(3));

        Assert.Equal(1, rig.Manager.ActiveSessionCount);
        Assert.True(link.SendCount > sent, "restarted session must send frames on the open link");
        Assert.Contains(rig.Demand.Last(), b => b.Key == "cpu.load");
    }

    [Fact]
    public void Start_returns_false_for_a_not_connected_device_and_after_dispose()
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(null, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();

        Assert.False(rig.Manager!.SetRunState(Rig.IdOf(SerialB), true));

        rig.Manager.Dispose();

        Assert.False(rig.Manager.SetRunState(Rig.IdOf(SerialA), true));
        Assert.False(rig.Manager.SetRunState(Rig.IdOf(SerialA), false));
    }

    private static OpenThemeDocument DemandTheme(string name, params OpenElement[] elements) =>
        new() { Name = name, Elements = elements };

    private static OpenBarElement BarOn(string key) =>
        new() { Kind = "bar", Binding = new OpenBinding { Key = key, Sub = "" } };

    private static OpenLabelElement LabelOn(string key) =>
        new() { Kind = "label", Binding = new OpenBinding { Key = key, Sub = "" } };

    private static OpenChartElement ChartOn(string key, int history) =>
        new() { Kind = "chart", Binding = new OpenBinding { Key = key, Sub = "", History = history } };

    [Fact]
    public void ThemeDemand_Collect_returns_one_binding_per_bound_element_with_history_default_10()
    {
        var doc = DemandTheme("Demand",
            BarOn("cpu.load"),
            LabelOn("ram.used"),
            ChartOn("net.down", 30));

        IReadOnlyList<TelemetryBinding> bindings = ThemeDemand.Collect(doc);

        Assert.Equal(3, bindings.Count);
        Assert.Contains(bindings, b => b.Key == "cpu.load" && b.Sub == "" && b.History == 10);
        Assert.Contains(bindings, b => b.Key == "ram.used" && b.Sub == "" && b.History == 10);
        Assert.Contains(bindings, b => b.Key == "net.down" && b.Sub == "" && b.History == 31);
    }

    [Fact]
    public void Session_start_reports_the_active_theme_bindings_to_the_demand_sink()
    {
        var theme = DemandTheme("A", BarOn("cpu.load"), ChartOn("net.down", 30));
        var rig = new Rig { Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();

        Assert.NotEmpty(rig.Demand);
        List<TelemetryBinding> last = rig.Demand.Last();
        Assert.Equal(2, last.Count);
        Assert.Contains(last, b => b.Key == "cpu.load" && b.History == 10);
        Assert.Contains(last, b => b.Key == "net.down" && b.History == 31);
    }

    [Fact]
    public void Second_device_demand_is_union_of_both_themes_deduped_by_key_and_sub_with_max_history()
    {
        var themeA = DemandTheme("A", BarOn("cpu.load"), ChartOn("net.down", 30));
        var themeB = DemandTheme("B", ChartOn("cpu.load", 60), LabelOn("ram.used"));
        var rig = new Rig
        {
            Config = id => id == Rig.IdOf(SerialA)
                ? new DeviceSessionConfig(themeA, 0, new FrameDeviceSettings())
                : new DeviceSessionConfig(themeB, 0, new FrameDeviceSettings()),
        };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Add(SerialB);
        rig.Discover();

        Assert.NotEmpty(rig.Demand);
        List<TelemetryBinding> union = rig.Demand.Last();
        Assert.Equal(3, union.Count);
        Assert.Equal(61, union.Single(b => b.Key == "cpu.load").History);
        Assert.Equal(31, union.Single(b => b.Key == "net.down").History);
        Assert.Equal(10, union.Single(b => b.Key == "ram.used").History);
    }

    [Fact]
    public void Device_disconnect_removes_its_keys_from_the_demand_set()
    {
        var themeA = DemandTheme("A", BarOn("cpu.load"));
        var themeB = DemandTheme("B", LabelOn("ram.used"));
        var rig = new Rig
        {
            Config = id => id == Rig.IdOf(SerialA)
                ? new DeviceSessionConfig(themeA, 0, new FrameDeviceSettings())
                : new DeviceSessionConfig(themeB, 0, new FrameDeviceSettings()),
        };
        rig.Start();
        rig.Add(SerialA);
        rig.Add(SerialB);
        rig.Discover();
        Assert.Contains(rig.Demand.Last(), b => b.Key == "ram.used");

        rig.Remove(SerialB);
        rig.Discover();

        List<TelemetryBinding> after = rig.Demand.Last();
        Assert.Single(after);
        Assert.Equal("cpu.load", after[0].Key);
    }

    [Fact]
    public void SetActiveTheme_replaces_the_demand_set_with_the_new_theme_bindings()
    {
        var docA = DemandTheme("A", BarOn("cpu.load"));
        var docB = DemandTheme("B", ChartOn("gpu.temp", 20));
        var rig = new Rig { Config = _ => new DeviceSessionConfig(docA, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        Assert.Contains(rig.Demand.Last(), b => b.Key == "cpu.load");

        rig.Manager!.SetActiveTheme(Rig.IdOf(SerialA), docB);

        List<TelemetryBinding> updated = rig.Demand.Last();
        Assert.Single(updated);
        Assert.Equal("gpu.temp", updated[0].Key);
        Assert.Equal(21, updated[0].History);
    }

    [Fact]
    public void Dispose_publishes_an_empty_demand_set()
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(DemandTheme("X", BarOn("cpu.load")), 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        Assert.NotEmpty(rig.Demand);

        rig.Manager!.Dispose();

        Assert.Empty(rig.Demand.Last());
    }

    // S02 ruling PC1: static session tick period = max(theme refreshMs, link MinPeriodMs).
    [Fact]
    public void S02_PC1_theme_refresh_250_min_100_gives_250()
    {
        var theme = new OpenThemeDocument { RefreshMs = 250 };
        var link = new FakeLink { MinPeriodMs = 100 };

        int interval = SessionPacing.IntervalMs(theme, link);

        Assert.Equal(250, interval);
    }

    [Fact]
    public void S02_PC1_theme_refresh_50_min_100_gives_100()
    {
        var theme = new OpenThemeDocument { RefreshMs = 50 };
        var link = new FakeLink { MinPeriodMs = 100 };

        int interval = SessionPacing.IntervalMs(theme, link);

        Assert.Equal(100, interval);
    }

    [Fact]
    public void S02_PC1_theme_refresh_1500_min_1000_gives_1500()
    {
        var theme = new OpenThemeDocument { RefreshMs = 1500 };
        var link = new FakeLink { MinPeriodMs = 1000 };

        int interval = SessionPacing.IntervalMs(theme, link);

        Assert.Equal(1500, interval);
    }

    // S03 3.11: refreshMs absent -> default 1000 ms. Document built without refreshMs keeps the S03 default.
    [Fact]
    public void S02_PC1_theme_without_refreshMs_uses_S03_default_1000()
    {
        var theme = new OpenThemeDocument();
        var link = new FakeLink { MinPeriodMs = 100 };

        int interval = SessionPacing.IntervalMs(theme, link);

        Assert.Equal(1000, interval);
    }

    // S02 ruling PC1: no theme (black, C7) uses the S03 default refreshMs.
    [Fact]
    public void S02_PC1_no_theme_uses_S03_default_1000()
    {
        var link = new FakeLink { MinPeriodMs = 100 };

        int interval = SessionPacing.IntervalMs(null, link);

        Assert.Equal(1000, interval);
    }

    // Fake scheduler wrapper: records every period requested through IDeviceScheduler.Every, then delegates.
    private sealed class RecordingScheduler : IDeviceScheduler
    {
        private readonly IDeviceScheduler _inner;
        public List<TimeSpan> Periods { get; } = new();
        public RecordingScheduler(IDeviceScheduler inner) => _inner = inner;
        public IDisposable Every(TimeSpan period, Action tick)
        {
            Periods.Add(period);
            return _inner.Every(period, tick);
        }
    }

    // S02 ruling PC1: the session tick is scheduled at SessionPacing.IntervalMs (theme 250, min 100 -> 250).
    [Fact]
    public void S02_PC1_session_schedules_tick_at_theme_refresh_250_with_min_100()
    {
        var rig = new Rig
        {
            LinkMinPeriodMs = 100,
            Config = _ => new DeviceSessionConfig(new OpenThemeDocument { RefreshMs = 250 }, 0, new FrameDeviceSettings()),
        };
        var recorder = new RecordingScheduler(rig.SessionScheduler);
        rig.Start(recorder);
        rig.Add(SerialA);
        rig.Discover();

        Assert.Equal(1, rig.Manager!.ActiveSessionCount);
        TimeSpan period = Assert.Single(recorder.Periods);
        Assert.Equal(TimeSpan.FromMilliseconds(250), period);
    }

    // Root cause of "session start but no frame": the runtime already opened the link, the session's controller
    // opened it a second time (serial: re-handshake loop incl. panel reset, blocking ~40 s) and never sent frames.
    [Fact]
    public void Session_does_not_reopen_a_link_the_runtime_already_opened()
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(new OpenThemeDocument { Name = "A" }, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));

        FakeLink link = rig.LastLink(SerialA);
        Assert.Equal(1, link.Log.Count(x => x == "open"));
        Assert.True(link.SendCount >= 1);
    }

    [Fact]
    public void Render_exception_and_send_failure_log_warn_once_per_minute()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "otx-warn-" + Guid.NewGuid().ToString("N"));
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir });
        try
        {
            var rig = new Rig();
            var theme = new OpenThemeDocument { Name = "A" };
            using var mgr = new DeviceSessionManager(rig.Runtime,
                _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()),
                (_, _) => new ThrowingSource(), rig.SessionScheduler, new SchedulerClock(rig.SessionScheduler), log: log);
            rig.Runtime.StartDiscovery();
            rig.Add(SerialA);
            rig.Discover();
            rig.Run(TimeSpan.FromSeconds(30));
            string text = string.Concat(System.IO.Directory.GetFiles(dir).Select(System.IO.File.ReadAllText));
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "WARN.*render failed"));
            rig.Run(TimeSpan.FromSeconds(60));
            text = string.Concat(System.IO.Directory.GetFiles(dir).Select(System.IO.File.ReadAllText));
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, "WARN.*render failed").Count);
        }
        finally { log.Dispose(); try { System.IO.Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Send_failure_logs_warn()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "otx-warn-" + Guid.NewGuid().ToString("N"));
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir });
        try
        {
            var rig = new Rig();
            using var mgr = new DeviceSessionManager(rig.Runtime,
                _ => new DeviceSessionConfig(new OpenThemeDocument { Name = "A" }, 0, new FrameDeviceSettings()),
                (d, _) => new FakeSource(d), rig.SessionScheduler, new SchedulerClock(rig.SessionScheduler), log: log);
            rig.Runtime.StartDiscovery();
            rig.Add(SerialA);
            rig.Discover();
            rig.LastLink(SerialA).FailSend = true;
            rig.Run(TimeSpan.FromSeconds(5));
            string text = string.Concat(System.IO.Directory.GetFiles(dir).Select(System.IO.File.ReadAllText));
            Assert.Contains("frame send failed", text);
        }
        finally { log.Dispose(); try { System.IO.Directory.Delete(dir, true); } catch { } }
    }

    private sealed class ThrowingSource : IFrameSource
    {
        public Bgra32Image RenderNext() => throw new InvalidOperationException("boom");
    }
    // Asymmetric 4x2 image: every pixel differs, so any mirror changes the payload.
    private sealed class AsymSource : IFrameSource
    {
        public Bgra32Image RenderNext()
        {
            var px = new uint[8];
            for (int y = 0; y < 2; y++)
                for (int x = 0; x < 4; x++)
                    px[y * 4 + x] = 0xFF000000u | (uint)(y * 4 * 20 + x * 20 + 10);
            return new Bgra32Image(4, 2, px);
        }
    }

    private static byte[] FirstPayload(int flip)
    {
        var rig = new Rig();
        var theme = new OpenThemeDocument { Name = "A" };
        using var mgr = new DeviceSessionManager(rig.Runtime,
            _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings(), Flip: flip),
            (_, _) => new AsymSource(), rig.SessionScheduler, new SchedulerClock(rig.SessionScheduler));
        rig.Runtime.StartDiscovery();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(5));
        return rig.LastLink(SerialA).Payloads.First();
    }

    // T963 (user decision 2026-12-25): panel content is never mirrored; a saved flip leaves the host frame unchanged.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Session_config_flip_never_mirrors_host_frame(int flip)
    {
        Assert.Equal(FirstPayload(0), FirstPayload(flip));
    }

    // Gap 2: schedule windows of the config reach the controller (off window active -> brightness 0 / poweroff path).
    [Fact]
    public void Session_config_schedule_off_window_turns_session_off()
    {
        var rig = new Rig();
        var theme = new OpenThemeDocument { Name = "A" };
        var window = new ScheduleWindow(TimeSpan.Zero, new TimeSpan(23, 59, 59), true);
        using var mgr = new DeviceSessionManager(rig.Runtime,
            _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings(), Schedule: new[] { window }),
            (d, _) => new FakeSource(d), rig.SessionScheduler, new SchedulerClock(rig.SessionScheduler),
            localTime: () => new TimeSpan(12, 0, 0));
        rig.Runtime.StartDiscovery();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(10));
        Assert.Contains("brightness:0", rig.LastLink(SerialA).Log);
    }

    // ---- T101 S3: overlay wiring for video themes (T098 manifest S3; S01 sec 2.6b, 5.8) ----

    private sealed class NoDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => new Bgra32Image(1, 1, new uint[] { 0xFFFFFFFFu });
    }

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    // Serial-like link: exposes the IVideoOverlayLink seam (op 202 + 208) and records each full frame.
    private sealed class OverlayLink : IDeviceLink, IDeviceIdentity, IVideoOverlayLink
    {
        public string? PanelName { get; init; }
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public List<Bgra32Image> Full { get; } = new();
        public int SendCount { get; private set; }
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) { SendCount++; return true; }
        public bool SendFullFrame(Bgra32Image frame) { Full.Add(frame); return true; }
    }

    private sealed class OvRig
    {
        public readonly FakeScheduler Rt = new();
        public readonly FakeScheduler Ss = new();
        public readonly List<DeviceCandidate> Found = new();
        public readonly List<OverlayLink> Links = new();
        public readonly List<ThemeFrameSource> Inner = new();
        public OpenThemeDocument Theme;
        public readonly DeviceRuntime Runtime;
        public readonly DeviceSessionManager Mgr;

        public OvRig(OpenThemeDocument theme, string panel)
        {
            Theme = theme;
            Runtime = new DeviceRuntime(() => Found.ToList(),
                c => { var l = new OverlayLink { PanelName = panel }; Links.Add(l); return l; }, Rt);
            Mgr = new DeviceSessionManager(Runtime,
                _ => new DeviceSessionConfig(Theme, 0, new FrameDeviceSettings()),
                (d, _) => { var t = new ThemeFrameSource(d, new OpenThemeRenderer(new NoDecoder()), new NoData(), () => new DateTime(2026, 1, 1)); Inner.Add(t); return t; },
                Ss, new SchedulerClock(Ss));
            Runtime.StartDiscovery();
            Found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, SerialA, ""));
            Rt.Advance(Rescan);
            Ss.Advance(TimeSpan.FromSeconds(3));
        }

        public static OpenThemeDocument Doc(bool video, bool visible = true)
        {
            var d = new OpenThemeDocument { Name = "v", Background = "#336699", Canvas = new OpenCanvas { Width = 64, Height = 32 } };
            d.Elements = video
                ? new List<OpenElement> { new OpenVideoElement { Kind = "video", Id = "v1", Title = "", Visible = visible, Alpha = 255, Fit = "fill" } }
                : new List<OpenElement>();
            return d;
        }

        public bool InnerOverlay(int i) => Inner[i].OverlayMode?.Invoke() ?? false;
    }

    [Fact]
    public void T1300_ThemeRenderFailure_IsLogged_WithExceptionTypeOnly()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "t1300-" + Guid.NewGuid().ToString("N"));
        try
        {
            var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir });
            var rt = new FakeScheduler();
            var ss = new FakeScheduler();
            var found = new List<DeviceCandidate>();
            var runtime = new DeviceRuntime(() => found.ToList(), _ => new FakeLink(), rt);
            var theme = new OpenThemeDocument { Name = "A", Canvas = new OpenCanvas { Width = 64, Height = 32 } };
            var mgr = new DeviceSessionManager(runtime,
                _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()),
                (d, _) => new ThemeFrameSource(d, new OpenThemeRenderer(new NoDecoder()), new NoData(),
                    () => throw new InvalidOperationException("secret detail")),
                ss, new SchedulerClock(ss), log: log);
            runtime.StartDiscovery();
            found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, SerialA, ""));
            rt.Advance(Rescan);
            ss.Advance(TimeSpan.FromSeconds(3));
            mgr.Dispose();
            log.Dispose();

            string text = string.Concat(System.IO.Directory.GetFiles(dir).Select(System.IO.File.ReadAllText));
            Assert.Contains("render failed: InvalidOperationException", text);
            Assert.DoesNotContain("secret detail", text);
        }
        finally
        {
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
        }
    }

    private sealed class ThrowOnceScheduler : IDeviceScheduler
    {
        private readonly IDeviceScheduler _inner;
        private bool _failed;
        public ThrowOnceScheduler(IDeviceScheduler inner) => _inner = inner;
        public IDisposable Every(TimeSpan period, Action tick)
        {
            if (_failed) return _inner.Every(period, tick);
            _failed = true;
            throw new InvalidOperationException("no timer");
        }
    }

    [Fact]
    public void T1301_SessionWithoutTimer_IsNotKept()
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(null, 0, new FrameDeviceSettings()) };
        rig.Start(new ThrowOnceScheduler(rig.SessionScheduler));
        rig.Add(SerialA);

        try { rig.Discover(); }
        catch (InvalidOperationException) { }

        Assert.Equal(0, rig.Manager!.ActiveSessionCount);
    }

    private const string OvId = "Wch:SN-A";

    [Fact]
    public void T101_VideoTheme_SerialNonWide_InnerSourceInOverlayMode_FullFrameTransparentViaSendFullFrame()
    {
        var rig = new OvRig(OvRig.Doc(true), "5inch");
        Assert.True(rig.InnerOverlay(0));
        Assert.NotEmpty(rig.Links.Single().Full);
        Assert.Equal(0u, rig.Links.Single().Full[0].Pixels[0] >> 24);
    }

    [Fact]
    public void T101_NonVideoTheme_OpaqueRender_NormalFullSend()
    {
        var rig = new OvRig(OvRig.Doc(false), "5inch");
        Assert.False(rig.InnerOverlay(0));
        Assert.Empty(rig.Links.Single().Full);
        Assert.True(rig.Links.Single().SendCount > 0);
    }

    [Fact]
    public void T101_HiddenVideoElement_TreatedAsNonVideo()
    {
        var rig = new OvRig(OvRig.Doc(true, visible: false), "5inch");
        Assert.False(rig.InnerOverlay(0));
        Assert.Empty(rig.Links.Single().Full);
    }

    [Fact]
    public void T159_WideGatePanel_VideoTheme_TransparentFrame()
    {
        var rig = new OvRig(OvRig.Doc(true), "88inch");
        Assert.True(rig.InnerOverlay(0));
        Assert.Equal(0u, rig.Inner[0].RenderNext().Pixels[0] >> 24);
        Assert.Empty(rig.Links.Single().Full);
        Assert.True(rig.Links.Single().SendCount > 0);
    }

    [Fact]
    public void T101_SwitchVideoToNonVideo_ResetsOverlay()
    {
        var rig = new OvRig(OvRig.Doc(true), "5inch");
        Assert.True(rig.InnerOverlay(0));
        rig.Mgr.SetActiveTheme(OvId, OvRig.Doc(false));
        rig.Ss.Advance(TimeSpan.FromSeconds(3));
        Assert.False(rig.InnerOverlay(rig.Inner.Count - 1));
        Assert.True(rig.Inner.Count > 1);
    }

    [Fact]
    public void T101_SwitchNonVideoToVideo_EnablesOverlayOnNewInnerSource()
    {
        var rig = new OvRig(OvRig.Doc(false), "5inch");
        rig.Mgr.SetActiveTheme(OvId, OvRig.Doc(true));
        rig.Ss.Advance(TimeSpan.FromSeconds(3));
        Assert.True(rig.Inner.Count > 1);
        Assert.True(rig.InnerOverlay(rig.Inner.Count - 1));
    }

    [Fact]
    public void T963_SetFlip_StoresOnly_NoRerender()
    {
        var rig = new OvRig(OvRig.Doc(true), "5inch");
        int before = rig.Inner.Count;
        rig.Mgr.SetFlip(OvId, 1);
        Assert.Equal(before, rig.Inner.Count);
    }

    [Fact]
    public void T1213_ManualUpload_PausesOnlyThatPanelAndResumes()
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(new OpenThemeDocument { Name = "A" }, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Add(SerialB);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        FakeLink a = rig.LastLink(SerialA), b = rig.LastLink(SerialB);
        string id = Rig.IdOf(SerialA);

        Assert.True(rig.Manager!.TryBeginManualUpload(id, out int token));
        Assert.False(rig.Manager.TryBeginManualUpload(id, out _));
        int sentA = a.SendCount, sentB = b.SendCount;
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.Equal(sentA, a.SendCount);
        Assert.True(b.SendCount > sentB, "the other panel must keep getting frames");

        rig.Manager.EndManualUpload(id, token);
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.True(a.SendCount > sentA, "frames must resume after the upload");

        // A late release of an earlier upload does not clear a newer one.
        Assert.True(rig.Manager.TryBeginManualUpload(id, out _));
        rig.Manager.EndManualUpload(id, token);
        Assert.False(rig.Manager.TryBeginManualUpload(id, out _));
    }

    [Fact]
    public void T1213_ManualUpload_WithoutSession_IsNotStarted()
    {
        var rig = new Rig();
        rig.Start();

        Assert.False(rig.Manager!.TryBeginManualUpload("none", out int token));
        Assert.Equal(-1, token);
        rig.Manager.EndManualUpload("none", token);
    }

    [Fact]
    public void T1213_GuardManualUpload_ReleasesResumesAndRefuses()
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(new OpenThemeDocument { Name = "A" }, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        FakeLink a = rig.LastLink(SerialA);
        string id = Rig.IdOf(SerialA);

        Action? release = rig.Manager!.GuardManualUpload(id);
        Assert.NotNull(release);
        Assert.Null(rig.Manager.GuardManualUpload(id));
        int sent = a.SendCount;
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.Equal(sent, a.SendCount);

        release();
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.True(a.SendCount > sent, "frames must resume after the upload");

        // Without a session there is nothing to pause, so the upload is not refused.
        Action? none = rig.Manager.GuardManualUpload("none");
        Assert.NotNull(none);
        none();
    }

    [Fact]
    public async Task T1213_ThemeVideoUpload_DuringManualUpload_KeepsThePause()
    {
        var theme = DemandTheme("V", new OpenVideoElement { Kind = "video", Id = "v1", Title = "", Visible = true, Alpha = 255, Fit = "fill" });
        var hold = new TaskCompletionSource();
        var rig = new Rig
        {
            MakeLink = () => new HeldVideoLink { PanelName = "5inch", StoredSize = 0, StorageHold = hold },
            VideoResolver = _ => ("a.mp4", new byte[] { 1 }),
            Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()),
        };
        rig.Start();
        using DeviceSessionManager mgr = rig.Manager!;
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        var link = (HeldVideoLink)rig.LastLink(SerialA);
        await link.StorageEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        string id = Rig.IdOf(SerialA);

        Assert.True(mgr.TryBeginManualUpload(id, out int token));
        await Task.Run(() => hold.SetResult());
        await Task.Delay(300); // T1216: the theme upload waits for the manual one

        Assert.Equal(0, link.Uploads);
        Assert.False(mgr.TryBeginManualUpload(id, out _), "the manual upload still holds the panel");
        int sent = link.SendCount;
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.Equal(sent, link.SendCount);

        mgr.EndManualUpload(id, token);
        await link.PlayEntered.Task.WaitAsync(TimeSpan.FromSeconds(10)); // the theme upload is over
        Assert.Equal(1, link.Uploads);
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.True(link.SendCount > sent, "frames must resume after the manual upload");
        link.Release.SetResult();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T1216_ThemeVideoUpload_WaitsForManualUpload(bool stopWhileWaiting)
    {
        var theme = DemandTheme("V", new OpenVideoElement { Kind = "video", Id = "v1", Title = "", Visible = true, Alpha = 255, Fit = "fill" });
        var hold = new TaskCompletionSource();
        var rig = new Rig
        {
            MakeLink = () => new HeldVideoLink { PanelName = "5inch", StoredSize = 0, StorageHold = hold },
            VideoResolver = _ => ("a.mp4", new byte[] { 1 }),
            Config = _ => new DeviceSessionConfig(theme, 0, new FrameDeviceSettings()),
        };
        rig.Start();
        using DeviceSessionManager mgr = rig.Manager!;
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        var link = (HeldVideoLink)rig.LastLink(SerialA);
        await link.StorageEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        string id = Rig.IdOf(SerialA);

        Assert.True(mgr.TryBeginManualUpload(id, out int token));
        await Task.Run(() => hold.SetResult());
        await Task.Delay(300);
        Assert.Equal(0, link.Uploads);

        if (stopWhileWaiting)
        {
            Assert.True(mgr.SetRunState(id, false));
            await Task.Delay(300);
            mgr.EndManualUpload(id, token);
            await Task.Delay(300);
            Assert.Equal(0, link.Uploads);
        }
        else
        {
            mgr.EndManualUpload(id, token);
            await link.PlayEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, link.Uploads);
        }
        link.Release.SetResult();
    }

    private static Rig T1217Rig(out string id)
    {
        var rig = new Rig { Config = _ => new DeviceSessionConfig(new OpenThemeDocument { Name = "A" }, 0, new FrameDeviceSettings()) };
        rig.Start();
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        id = Rig.IdOf(SerialA);
        return rig;
    }

    private static void Unplug(Rig rig)
    {
        rig.Remove(SerialA);
        rig.Discover();
    }

    private static FakeLink Replug(Rig rig)
    {
        rig.Add(SerialA);
        rig.Discover();
        rig.Run(TimeSpan.FromSeconds(3));
        return rig.LastLink(SerialA);
    }

    // T1217: a session recreated during a manual upload (replug) gets no frames until the release.
    [Fact]
    public void T1217_Recreated_session_during_manual_upload_starts_paused()
    {
        Rig rig = T1217Rig(out string id);
        FakeLink a = rig.LastLink(SerialA);

        Assert.True(rig.Manager!.TryBeginManualUpload(id, out int token));
        Unplug(rig);
        Assert.Null(rig.Manager.GuardManualUpload(id)); // no session, but the upload still runs
        FakeLink b = Replug(rig);
        Assert.NotSame(a, b);
        Assert.Equal(0, b.SendCount);
        Assert.False(rig.Manager.TryBeginManualUpload(id, out _), "the manual upload still holds the panel");

        rig.Manager.EndManualUpload(id, token);
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.True(b.SendCount >= 1, "frames must flow after the release");
    }

    // An upload started while the panel has no session also pauses the session that comes during it.
    [Fact]
    public void T1342_Upload_started_without_a_session_pauses_the_later_session()
    {
        Rig rig = T1217Rig(out string id);
        Unplug(rig);

        Action? release = rig.Manager!.GuardManualUpload(id);
        Assert.NotNull(release);
        FakeLink b = Replug(rig);
        Assert.Equal(0, b.SendCount);

        release!();
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.True(b.SendCount >= 1, "frames must flow after the release");
    }

    // T1217: the token of a finished upload never clears a newer pause, also on a recreated session.
    [Fact]
    public void T1217_Old_token_does_not_clear_a_newer_manual_pause()
    {
        Rig rig = T1217Rig(out string id);

        Assert.True(rig.Manager!.TryBeginManualUpload(id, out int oldToken));
        rig.Manager.EndManualUpload(id, oldToken);
        Unplug(rig);
        FakeLink b = Replug(rig);
        Assert.True(rig.Manager.TryBeginManualUpload(id, out int newToken));
        Assert.NotEqual(oldToken, newToken);
        int sent = b.SendCount;

        rig.Manager.EndManualUpload(id, oldToken);
        rig.Run(TimeSpan.FromSeconds(3));
        Assert.Equal(sent, b.SendCount);
    }

    // T1217: a release while the session is gone does not throw and leaves no pause for the next session.
    [Fact]
    public void T1217_Release_without_session_leaves_no_pause()
    {
        Rig rig = T1217Rig(out string id);

        Assert.True(rig.Manager!.TryBeginManualUpload(id, out int token));
        Unplug(rig);
        Assert.Equal(0, rig.Manager.ActiveSessionCount);
        rig.Manager.EndManualUpload(id, token);

        Assert.True(Replug(rig).SendCount >= 1, "the next session must not inherit the pause");
    }
}
