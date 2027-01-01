// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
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

// T1215: one blocked panel must not stop the others. Real threads; every wait has a timeout.
public class DeviceSessionLockTests
{
    private const string SerialA = "SN-A";
    private const string SerialB = "SN-B";
    private const int UiLimitMs = 200;
    private const int StepMs = 2000;
    private const int SafetyMs = 10000;
    private const int SuspendLimitMs = 1500;

    private sealed class Scheduler : IDeviceScheduler
    {
        private readonly object _sync = new();
        private readonly List<(Action Tick, Handle Handle)> _jobs = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var h = new Handle();
            lock (_sync) _jobs.Add((tick, h));
            return h;
        }

        public Action LatestTick { get { lock (_sync) return _jobs.Last(j => !j.Handle.Cancelled).Tick; } }

        public void RunAll()
        {
            List<Action> due;
            lock (_sync) due = _jobs.Where(j => !j.Handle.Cancelled).Select(j => j.Tick).ToList();
            foreach (Action a in due) a();
        }

        private sealed class Handle : IDisposable
        {
            public volatile bool Cancelled;
            public void Dispose() => Cancelled = true;
        }
    }

    private sealed class Clock : ITimeSource
    {
        private long _ms;
        public long MonotonicMs => Interlocked.Read(ref _ms);
        public void Advance(long ms) => Interlocked.Add(ref _ms, ms);
    }

    // Holds the calling thread while armed; the safety timeout keeps a failing run from hanging.
    private sealed class Block
    {
        private readonly ManualResetEventSlim _release = new(true);
        public ManualResetEventSlim Entered { get; } = new(false);
        public void Arm() { Entered.Reset(); _release.Reset(); }
        public void Release() => _release.Set();
        public void Pass()
        {
            if (_release.IsSet) return;
            Entered.Set();
            _release.Wait(SafetyMs);
        }
    }

    private class Link : IDeviceLink
    {
        private int _inside, _frames, _closes, _overlaps, _usedAfterClose;
        private volatile bool _closed;
        private readonly List<string> _log = new();
        public Block SendBlock { get; } = new();
        public Block OpenBlock { get; } = new();
        public Block BrightnessBlock { get; } = new();
        public volatile bool FailNextSend;
        public int Frames => Volatile.Read(ref _frames);
        public int Closes => Volatile.Read(ref _closes);
        public int Overlaps => Volatile.Read(ref _overlaps);
        public int UsedAfterClose => Volatile.Read(ref _usedAfterClose);
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public List<string> Log { get { lock (_log) return _log.ToList(); } }

        protected void Note(string name) { lock (_log) _log.Add(name); }

        // Any port operation that starts while another one is still running counts as an overlap.
        private bool Use(string name, Func<bool> body)
        {
            if (Interlocked.Increment(ref _inside) > 1) Interlocked.Increment(ref _overlaps);
            try
            {
                if (_closed && name != "open" && name != "close") Interlocked.Increment(ref _usedAfterClose);
                lock (_log) _log.Add(name);
                return body();
            }
            finally { Interlocked.Decrement(ref _inside); }
        }

        public bool Open() => Use("open", () => { OpenBlock.Pass(); _closed = false; return true; });
        public void Close() => Use("close", () => { _closed = true; Interlocked.Increment(ref _closes); return true; });
        public bool SetBrightness(int percent) => Use($"brightness:{percent}", () => { BrightnessBlock.Pass(); return true; });
        public bool SetRotation(int degrees) => Use($"rotation:{degrees}", () => true);
        public bool PowerOff() => Use("poweroff", () => true);
        public bool Wake() => Use("wake", () => true);
        public bool Send(FrameDecisionKind kind, byte[] payload) => Frame();

        protected bool Frame() => Use("send", () =>
        {
            SendBlock.Pass();
            Interlocked.Increment(ref _frames);
            if (!FailNextSend) return true;
            FailNextSend = false;
            return false;
        });
    }

    // Image sends go straight to the inner link, past any wrapper of the session.
    private sealed class ImageLink : Link, IDeviceImageLink
    {
        public bool SendImage(Bgra32Image image, bool videoOverlay) => Frame();
    }

    // Panel with a stored theme video. StopAsync can be held, so the video start waits right before Play.
    private sealed class VideoLink : Link, IDeviceFileLink, IDeviceVideoStartLink
    {
        public Block StopBlock { get; } = new();
        public Task<StorageInfo?> ReadStorageAsync(CancellationToken ct) => Task.FromResult<StorageInfo?>(null);
        public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>?>(null);
        public Task<bool> DeleteAsync(string path, CancellationToken ct) => Task.FromResult(false);
        public Task<long> SizeAsync(string path, CancellationToken ct) => Task.FromResult(4096L);
        public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct) => Task.FromResult(DeviceFileOutcome.Failed);
        public Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct) { Note("play"); return Task.FromResult(true); }
        public Task<bool> PlayImageAsync(string path, CancellationToken ct) => Task.FromResult(false);
        public Task<bool> StopAsync(CancellationToken ct) => Task.Run(() => { StopBlock.Pass(); return true; }, CancellationToken.None);
        public bool PrepareVideoStart(int imageFlip, int sleepDelay) { Note("prepare"); return true; }
        public bool FramesReady() { Note("ready"); return true; }
    }

    private static OpenThemeDocument VideoTheme() => new()
    {
        Name = "V",
        Elements = new List<OpenElement> { new OpenVideoElement { Kind = "video", Id = "v1", Title = "", Visible = true, Alpha = 255, Fit = "fill", Source = "a.mp4" } },
    };

    private sealed class RenderProbe
    {
        private int _inside;
        private int _overlaps;
        public volatile bool Linger;
        public ManualResetEventSlim Second { get; } = new(false);
        public int Overlaps => Volatile.Read(ref _overlaps);
        public void Render()
        {
            if (Interlocked.Increment(ref _inside) > 1) { Interlocked.Increment(ref _overlaps); Second.Set(); }
            if (Linger) Second.Wait(UiLimitMs);
            Interlocked.Decrement(ref _inside);
        }
    }

    private sealed class Source : IFrameSource
    {
        private readonly RenderProbe _probe;
        private int _renders;
        public Source(RenderProbe probe) => _probe = probe;
        public Bgra32Image RenderNext()
        {
            _probe.Render();
            var px = new uint[64 * 32];
            Array.Fill(px, 0xFF000000u | (uint)Interlocked.Increment(ref _renders));
            return new Bgra32Image(64, 32, px);
        }
    }

    // Two connected panels, A and B, each with its own session tick.
    private sealed class Rig : IDisposable
    {
        private readonly List<DeviceCandidate> _found = new();
        private readonly Scheduler _runtimeScheduler = new();
        private readonly Scheduler _sessionScheduler = new();
        private readonly List<(string Serial, Link Link)> _links = new();
        public volatile OpenThemeDocument Theme = new() { Name = "A" };
        public volatile bool FailVideoLookup;
        public volatile int Brightness = 100;
        public volatile bool Imperial;
        public Action? DuringBuild; // runs once, after the config read and before the session insert
        public readonly List<(OpenThemeDocument Theme, FrameRenderOptions Options)> Builds = new();
        public readonly Clock Clock = new();
        public readonly RenderProbe Probe = new();
        public readonly DeviceRuntime Runtime;
        public readonly DeviceSessionManager Manager;
        public readonly Link A;
        public readonly Link B;
        public readonly Action TickA;
        public readonly Action TickB;

        public Rig(Func<Link>? make = null, OpenTurzx.Core.Logging.RollingLog? log = null)
        {
            Runtime = new DeviceRuntime(
                () => { lock (_found) return _found.ToList(); },
                c =>
                {
                    Link link = make?.Invoke() ?? new Link();
                    lock (_links) _links.Add((c.Serial, link));
                    return link;
                },
                _runtimeScheduler);
            Manager = new DeviceSessionManager(
                Runtime,
                _ => new DeviceSessionConfig(Theme, 0, new FrameDeviceSettings(), Brightness: Brightness, RenderOptions: new FrameRenderOptions(Fahrenheit: Imperial)),
                (theme, options) =>
                {
                    lock (Builds) Builds.Add((theme, options));
                    Interlocked.Exchange(ref DuringBuild, null)?.Invoke();
                    return new Source(Probe);
                },
                _sessionScheduler,
                Clock,
                log: log,
                videoResolver: _ => FailVideoLookup ? throw new InvalidOperationException("video lookup") : ("a.mp4", new byte[] { 1 }));
            Runtime.StartDiscovery();
            TickA = Connect(SerialA);
            TickB = Connect(SerialB);
            A = Links(SerialA).Single();
            B = Links(SerialB).Single();
            Step(TickA);
            Step(TickB);
        }

        private Action Connect(string serial)
        {
            Add(serial);
            Discover();
            return _sessionScheduler.LatestTick;
        }

        public Action LatestTick => _sessionScheduler.LatestTick;
        public List<Link> Links(string serial) { lock (_links) return _links.Where(l => l.Serial == serial).Select(l => l.Link).ToList(); }
        public void Add(string serial) { lock (_found) _found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, serial, "")); }
        public void Remove(string serial) { lock (_found) _found.RemoveAll(c => c.Serial == serial); }
        public void Discover() => _runtimeScheduler.RunAll();
        public void Step(Action tick) { Clock.Advance(1000); tick(); }
        public static string Id(string serial) => $"Wch:{serial}";

        // No Manager.Dispose here: on a stuck lock it would hang the run.
        public void Dispose()
        {
            foreach (Link l in Links(SerialA).Concat(Links(SerialB)))
            {
                l.SendBlock.Release();
                l.OpenBlock.Release();
                l.BrightnessBlock.Release();
                (l as VideoLink)?.StopBlock.Release();
            }
        }
    }

    // Dedicated thread, so a blocked call never starves the pool.
    private static Task Start(Action action) =>
        Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static bool Done(Task task, int ms) => task.Wait(ms);

    private static void Within(int ms, string what, Action action)
    {
        Task t = Start(action);
        Assert.True(t.Wait(ms), $"{what} did not return within {ms} ms");
        t.GetAwaiter().GetResult();
    }

    private static Task BlockedSend(Rig rig)
    {
        rig.A.SendBlock.Arm();
        Task tick = Start(() => rig.Step(rig.TickA));
        Assert.True(rig.A.SendBlock.Entered.Wait(StepMs), "A did not reach Send");
        return tick;
    }

    private static bool Until(Func<bool> condition) => SpinWait.SpinUntil(condition, StepMs);

    private static void Finish(params Task[] tasks) =>
        Assert.True(Task.WaitAll(tasks, StepMs), "work did not finish after the release");

    [Fact]
    public void Blocked_send_on_A_does_not_stop_frames_or_UI_calls_of_B()
    {
        using var rig = new Rig();
        var other = new OpenThemeDocument { Name = "B" };
        string b = Rig.Id(SerialB);
        rig.Manager.SetActiveTheme(b, other);
        Task stuck = BlockedSend(rig);
        int before = rig.B.Frames;

        for (int i = 0; i < 3; i++) Within(StepMs, "tick of B", () => rig.Step(rig.TickB));
        Assert.True(rig.B.Frames >= before + 3, $"B frames {before} -> {rig.B.Frames}");
        Within(UiLimitMs, "SetBrightness(B)", () => Assert.True(rig.Manager.SetBrightness(b, 40)));
        Within(UiLimitMs, "SetRotation(B)", () => Assert.True(rig.Manager.SetRotation(b, 180)));
        Within(UiLimitMs, "SetActiveTheme(B)", () => rig.Manager.SetActiveTheme(b, other));
        Assert.False(stuck.IsCompleted);

        rig.A.SendBlock.Release();
        Finish(stuck);
    }

    [Fact]
    public void T1221_Manual_upload_starts_only_after_the_running_send()
    {
        using var rig = new Rig();
        string a = Rig.Id(SerialA);
        Task stuck = BlockedSend(rig);
        int before = rig.A.Frames;
        Action? release = null;

        Task begin = Start(() => release = rig.Manager.GuardManualUpload(a));
        Assert.False(Done(begin, UiLimitMs * 2), "the upload may start during the send");
        Within(UiLimitMs, "SetBrightness(B)", () => Assert.True(rig.Manager.SetBrightness(Rig.Id(SerialB), 40)));

        rig.A.SendBlock.Release();
        Finish(stuck, begin);
        Assert.NotNull(release);
        Assert.Equal(before + 1, rig.A.Frames);
        Assert.Equal(0, rig.A.Overlaps);
        release!();
    }

    [Fact]
    public void T1221_Manual_upload_also_waits_for_a_session_recreated_during_the_wait()
    {
        using var rig = new Rig();
        string a = Rig.Id(SerialA);
        Task stuck = BlockedSend(rig);
        int token = -1;
        bool claimed = false;
        Task begin = Start(() => claimed = rig.Manager.TryBeginManualUpload(a, out token));
        Assert.False(Done(begin, UiLimitMs), "the upload may start during the send");

        Within(StepMs, "stop of A", () => Assert.True(rig.Manager.SetRunState(a, false)));
        Within(StepMs, "start of A", () => Assert.True(rig.Manager.SetRunState(a, true)));
        Assert.True(rig.Manager.IsRunning(a));
        rig.A.BrightnessBlock.Arm();
        Within(UiLimitMs, "SetBrightness(A)", () => Assert.True(rig.Manager.SetBrightness(a, 40)));

        rig.A.SendBlock.Release();
        Assert.True(rig.A.BrightnessBlock.Entered.Wait(StepMs), "the new session got no command");
        Assert.False(Done(begin, UiLimitMs), "the upload may start during the command of the new session");

        rig.A.BrightnessBlock.Release();
        Finish(stuck, begin);
        Assert.True(claimed);
        int frames = rig.A.Frames;
        rig.Step(rig.LatestTick);
        Assert.Equal(frames, rig.A.Frames);
        Assert.Equal(0, rig.A.Overlaps);
        rig.Manager.EndManualUpload(a, token);
    }

    // Restarts panel A alone and runs the change while its new session is being built.
    private static void RestartA(Rig rig, Action change)
    {
        string a = Rig.Id(SerialA);
        Assert.True(rig.Manager.SetRunState(Rig.Id(SerialB), false));
        Assert.True(rig.Manager.SetRunState(a, false));
        rig.DuringBuild = change;
        Assert.True(rig.Manager.SetRunState(a, true));
    }

    [Fact]
    public void T1222_Brightness_set_while_the_session_starts_is_applied()
    {
        using var rig = new Rig();
        string a = Rig.Id(SerialA);
        RestartA(rig, () =>
        {
            rig.Brightness = 60;
            Assert.False(rig.Manager.SetBrightness(a, 60));
            rig.Brightness = 40;
            Assert.False(rig.Manager.SetBrightness(a, 40));
        });
        rig.Step(rig.LatestTick);

        Assert.Contains("brightness:40", rig.A.Log);
        Assert.DoesNotContain("brightness:60", rig.A.Log);
    }

    [Fact]
    public void T1222_Theme_set_while_the_session_starts_is_applied()
    {
        using var rig = new Rig();
        var next = new OpenThemeDocument { Name = "Next" };
        RestartA(rig, () =>
        {
            rig.Theme = next;
            rig.Manager.SetActiveTheme(Rig.Id(SerialA), next);
        });

        Assert.Same(next, rig.Builds[^1].Theme);
    }

    [Fact]
    public void T1222_Units_changed_while_the_session_starts_are_applied()
    {
        using var rig = new Rig();
        RestartA(rig, () =>
        {
            rig.Imperial = true;
            rig.Manager.ApplyGlobalUnits(true);
        });

        Assert.True(rig.Builds[^1].Options.Fahrenheit);
    }

    [Fact]
    public void T1222_Theme_set_after_a_failed_source_build_starts_the_panel()
    {
        using var rig = new Rig();
        string a = Rig.Id(SerialA);
        var next = new OpenThemeDocument { Name = "Next" };
        Assert.Throws<InvalidOperationException>(() => RestartA(rig, () => throw new InvalidOperationException("factory")));
        int before = rig.A.Frames;

        rig.Manager.SetActiveTheme(a, next);
        for (int i = 0; i < 2; i++) rig.Step(rig.LatestTick);

        Assert.Same(next, rig.Builds[^1].Theme);
        Assert.True(rig.A.Frames > before, "A sends no frames");
    }

    [Fact]
    public void Release_during_a_send_returns_only_after_the_port_is_closed()
    {
        using var rig = new Rig(() => new ImageLink());
        Task stuck = BlockedSend(rig);

        Within(StepMs, "Dispose of the sessions", rig.Manager.Dispose);
        Task release = Start(() => rig.Runtime.ReleaseAsync(false, CancellationToken.None).Wait(SafetyMs));
        Assert.False(Done(release, UiLimitMs * 2), "release returned during the send");
        Assert.Equal(0, rig.A.Closes);

        rig.A.SendBlock.Release();
        Finish(stuck, release);
        Assert.Equal(1, rig.A.Closes);
        Assert.Equal(1, rig.B.Closes);
        Assert.Equal(0, rig.A.Overlaps);
        Assert.Equal(0, rig.A.UsedAfterClose);
    }

    [Fact]
    public void Remove_during_a_send_throws_nothing_and_closes_the_link_once()
    {
        using var rig = new Rig(() => new ImageLink());
        Task stuck = BlockedSend(rig);

        rig.Remove(SerialA);
        Task scan = Start(rig.Discover);
        Done(scan, UiLimitMs * 2); // a non-blocking scan may finish early
        Assert.Equal(0, rig.A.Closes); // the port must not close under a running send

        rig.A.SendBlock.Release();
        Finish(stuck, scan);
        Within(StepMs, "late tick of A", () => rig.Step(rig.TickA));
        Assert.Equal(1, rig.A.Closes);
        Assert.Equal(0, rig.A.Overlaps);
        Assert.Equal(0, rig.A.UsedAfterClose);
        Assert.False(rig.Manager.TryGetRotation(Rig.Id(SerialA), out _));
    }

    [Fact]
    public void UI_calls_for_the_blocked_panel_return_and_apply_after_the_send()
    {
        using var rig = new Rig();
        string a = Rig.Id(SerialA);
        Task stuck = BlockedSend(rig);

        Within(UiLimitMs, "SetBrightness(A)", () => Assert.True(rig.Manager.SetBrightness(a, 40)));
        Within(UiLimitMs, "SetRotation(A)", () => Assert.True(rig.Manager.SetRotation(a, 180)));
        Within(UiLimitMs, "SetActiveTheme(A)", () => rig.Manager.SetActiveTheme(a, new OpenThemeDocument { Name = "B" }));
        Assert.DoesNotContain("brightness:40", rig.A.Log);

        rig.A.SendBlock.Release();
        Finish(stuck);
        for (int i = 0; i < 2; i++) Within(StepMs, "tick of A", () => rig.Step(rig.TickA));
        Assert.Contains("brightness:40", rig.A.Log);
        Assert.True(rig.Manager.TryGetRotation(a, out int degrees));
        Assert.Equal(180, degrees);
        Assert.Equal(0, rig.A.Overlaps);
    }

    [Fact]
    public void Stop_then_start_during_a_send_never_uses_the_link_twice_at_once()
    {
        using var rig = new Rig();
        string a = Rig.Id(SerialA);
        Task stuck = BlockedSend(rig);

        Within(UiLimitMs, "stop A", () => Assert.True(rig.Manager.SetRunState(a, false)));
        Within(UiLimitMs, "start A", () => Assert.True(rig.Manager.SetRunState(a, true)));
        Action restarted = rig.LatestTick;
        Within(StepMs, "tick of the new A session", () => rig.Step(restarted));
        Assert.Equal(0, rig.A.Overlaps);

        rig.A.SendBlock.Release();
        Finish(stuck);
        int before = rig.A.Frames;
        for (int i = 0; i < 2; i++) Within(StepMs, "tick after release", () => rig.Step(restarted));
        Assert.True(rig.A.Frames > before, "the new session sends no frames");
        Assert.Equal(0, rig.A.Overlaps);
    }

    // Guard for the fix: the renderer is shared, so parallel sessions must not render at once.
    [Fact]
    public void Renders_of_two_sessions_never_overlap()
    {
        using var rig = new Rig();
        int a = rig.A.Frames, b = rig.B.Frames;
        rig.Probe.Linger = true;

        for (int i = 0; i < 3; i++)
        {
            rig.Clock.Advance(1000);
            Finish(Start(rig.TickA), Start(rig.TickB));
        }

        Assert.True(rig.A.Frames > a && rig.B.Frames > b, "both sessions must have rendered and sent");
        Assert.Equal(0, rig.Probe.Overlaps);
    }

    [Fact]
    public void Blocked_reconnect_of_A_does_not_stop_B()
    {
        using var rig = new Rig();
        rig.A.FailNextSend = true;
        rig.A.OpenBlock.Arm();
        Task stuck = Start(() => rig.Step(rig.TickA));
        Assert.True(rig.A.OpenBlock.Entered.Wait(StepMs), "A did not reach the reopen");
        int before = rig.B.Frames;

        for (int i = 0; i < 3; i++) Within(StepMs, "tick of B", () => rig.Step(rig.TickB));
        Assert.True(rig.B.Frames >= before + 3, $"B frames {before} -> {rig.B.Frames}");
        Within(UiLimitMs, "SetBrightness(B)", () => Assert.True(rig.Manager.SetBrightness(Rig.Id(SerialB), 40)));

        rig.A.OpenBlock.Release();
        Finish(stuck);
    }

    // Amendment A1: the caller hands the port to another program as soon as its release returns.
    [Fact]
    public void Second_release_returns_only_after_the_running_one_closed_the_ports()
    {
        using var rig = new Rig();
        Task stuck = BlockedSend(rig);
        Task first = Start(() => rig.Runtime.ReleaseAsync(false, CancellationToken.None).Wait(SafetyMs));
        Assert.True(Until(() => rig.Runtime.Devices.Count == 0), "the first release did not start");

        Task second = Start(() => rig.Runtime.ReleaseAsync(false, CancellationToken.None).Wait(SafetyMs));
        Assert.False(Done(second, UiLimitMs * 2), "the second release returned while a port was open");
        Assert.Equal(0, rig.A.Closes);

        rig.A.SendBlock.Release();
        Finish(stuck, first, second);
        Assert.Equal(1, rig.A.Closes);
        Assert.Equal(1, rig.B.Closes);
    }

    [Fact]
    public void Second_release_still_honours_its_cancellation_token()
    {
        using var rig = new Rig();
        Task stuck = BlockedSend(rig);
        Task first = rig.Runtime.ReleaseAsync(false, CancellationToken.None);

        using var cts = new CancellationTokenSource(UiLimitMs);
        Task second = rig.Runtime.ReleaseAsync(false, cts.Token);
        Assert.False(second.IsCompleted);
        Assert.ThrowsAny<OperationCanceledException>(() => second.WaitAsync(TimeSpan.FromMilliseconds(StepMs)).GetAwaiter().GetResult());

        rig.A.SendBlock.Release();
        Finish(stuck, first);
        Assert.Equal(1, rig.A.Closes);
    }

    [Fact]
    public void Discovery_opens_a_released_port_only_after_it_is_closed()
    {
        using var rig = new Rig();
        Task stuck = BlockedSend(rig);
        Task release = Start(() => rig.Runtime.ReleaseAsync(false, CancellationToken.None).Wait(SafetyMs));
        Assert.True(Until(() => rig.B.Closes == 1), "B was not released");

        // Unlock while the lock release still waits for A: B comes back, A stays closed to discovery.
        Within(StepMs, "StartDiscovery", rig.Runtime.StartDiscovery);
        Assert.True(Until(() => { rig.Discover(); return rig.Links(SerialB).Count == 2; }), "B was not opened again");
        Assert.Single(rig.Links(SerialA));
        Assert.Equal(0, rig.A.Closes);

        rig.A.SendBlock.Release();
        Finish(stuck, release);
        Assert.Equal(1, rig.A.Closes);
        Within(StepMs, "next scan", rig.Discover);
        Assert.Equal(2, rig.Links(SerialA).Count);
        Assert.True(rig.Manager.IsRunning(Rig.Id(SerialA)));
    }

    // Amendment A2: the UI adapters report a failure only when the call throws.
    [Fact]
    public void Failure_of_an_inline_UI_call_reaches_the_caller()
    {
        using var rig = new Rig(() => new VideoLink());
        string a = Rig.Id(SerialA), b = Rig.Id(SerialB);
        rig.FailVideoLookup = true;

        Assert.Throws<InvalidOperationException>(() => rig.Manager.SetActiveTheme(b, VideoTheme()));

        Assert.True(rig.Manager.SetRunState(a, false));
        rig.Theme = VideoTheme();
        Assert.Throws<InvalidOperationException>(() => rig.Manager.SetRunState(a, true));

        int before = rig.B.Frames;
        Within(StepMs, "tick of B", () => rig.Step(rig.TickB));
        Assert.True(rig.B.Frames > before, "B sends no frames after the failed call");
    }

    [Fact]
    public void Failing_start_of_one_panel_does_not_stop_the_start_of_the_other()
    {
        using var rig = new Rig(() => new VideoLink());
        rig.Remove(SerialA);
        rig.Remove(SerialB);
        rig.Discover();
        Assert.Equal(0, rig.Manager.ActiveSessionCount);

        rig.Theme = VideoTheme();
        rig.FailVideoLookup = true;
        rig.Add(SerialA);
        rig.Add(SerialB);
        rig.Discover();
        Assert.Equal(2, rig.Manager.ActiveSessionCount);
    }

    [Fact]
    public void Failure_of_a_queued_UI_call_is_logged_apart_from_a_failed_send()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "t1215-log-" + Guid.NewGuid().ToString("N"));
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir });
        try
        {
            using var rig = new Rig(() => new VideoLink(), log);
            rig.A.FailNextSend = true;
            int sent = rig.A.Frames;
            Assert.True(Until(() => { rig.Step(rig.TickA); return rig.A.Frames >= sent + 2; }), "A did not reconnect");
            rig.FailVideoLookup = true;
            Task stuck = BlockedSend(rig);
            Within(UiLimitMs, "SetActiveTheme(A)", () => rig.Manager.SetActiveTheme(Rig.Id(SerialA), VideoTheme()));

            rig.A.SendBlock.Release();
            Finish(stuck);
            string text = string.Concat(System.IO.Directory.GetFiles(dir).Select(System.IO.File.ReadAllText));
            Assert.Contains("frame send failed", text);
            Assert.Contains("queued panel command failed: InvalidOperationException", text);

            int before = rig.A.Frames;
            for (int i = 0; i < 3; i++) Within(StepMs, "tick of A", () => rig.Step(rig.TickA));
            Assert.True(rig.A.Frames > before, "A sends no frames after the failed command");
        }
        finally
        {
            log.Dispose();
            System.IO.Directory.Delete(dir, recursive: true);
        }
    }

    // Amendment A3: Windows may suspend the PC as soon as the call returns.
    [Fact]
    public void Suspend_waits_for_a_running_send_and_then_darkens_the_panel()
    {
        using var rig = new Rig();
        Task stuck = BlockedSend(rig);

        Task suspend = Start(rig.Manager.SystemSuspend);
        Assert.True(Until(() => rig.B.Log.Contains("brightness:0")), "the free panel must not wait for the blocked one");
        Assert.False(Done(suspend, UiLimitMs), "suspend returned before A was dark");
        Within(UiLimitMs, "session count during the wait", () => Assert.Equal(2, rig.Manager.ActiveSessionCount));

        rig.A.SendBlock.Release();
        Finish(suspend);
        Assert.Contains("brightness:0", rig.A.Log);
        Finish(stuck);
        Assert.Equal(0, rig.A.Overlaps);
    }

    [Fact]
    public void Suspend_waits_for_all_stuck_panels_together_not_longer_than_the_limit()
    {
        using var rig = new Rig();
        Task stuckA = BlockedSend(rig);
        rig.B.SendBlock.Arm();
        Task stuckB = Start(() => rig.Step(rig.TickB));
        Assert.True(rig.B.SendBlock.Entered.Wait(StepMs), "B did not reach Send");

        var watch = Stopwatch.StartNew();
        Task suspend = Start(rig.Manager.SystemSuspend);
        Assert.True(Done(suspend, SafetyMs / 2), "suspend did not give up");
        Assert.InRange(watch.ElapsedMilliseconds, SuspendLimitMs - 100, SuspendLimitMs * 2 - 200);

        rig.A.SendBlock.Release();
        rig.B.SendBlock.Release();
        Finish(stuckA, stuckB);
        Assert.Contains("brightness:0", rig.A.Log); // applied late, but not lost
        Assert.Contains("brightness:0", rig.B.Log);
    }

    // Amendment A4: the runtime removed the panel while its video start waits right before Play.
    [Fact]
    public void Link_of_a_removed_panel_refuses_Open_and_plays_nothing()
    {
        using var rig = new Rig(() => new VideoLink());
        var a = (VideoLink)rig.A;
        a.StopBlock.Arm();
        rig.Manager.SetActiveTheme(Rig.Id(SerialA), VideoTheme());
        Assert.True(a.StopBlock.Entered.Wait(StepMs), "the video start did not reach Stop");

        // Private members of the session, reached by reflection (test only).
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var sessions = (System.Collections.IDictionary)typeof(DeviceSessionManager).GetField("_sessions", hidden)!.GetValue(rig.Manager)!;
        object session = sessions[Rig.Id(SerialA)]!;
        object controller = session.GetType().GetProperty("Controller")!.GetValue(session)!;
        var link = (IDeviceLink)controller.GetType().GetField("_link", hidden)!.GetValue(controller)!;
        var video = (Task)session.GetType().GetField("VideoTask")!.GetValue(session)!;

        rig.Remove(SerialA);
        Within(StepMs, "scan", rig.Discover);
        Assert.Equal(1, a.Closes);
        int opens = a.Log.Count(l => l == "open");
        link.Close();
        Assert.False(link.Open());
        Assert.Equal(opens, a.Log.Count(l => l == "open"));

        a.StopBlock.Release();
        Finish(video);
        Assert.DoesNotContain("play", a.Log);
        Assert.Equal(1, a.Closes);
    }

    // T1232: a send that fails while the release waits must not lead to a reopen.
    [Fact]
    public void T1232_Release_during_a_failing_send_never_reopens_the_port()
    {
        var rig = new Rig();
        Task stuck = BlockedSend(rig);
        Task release = Start(() => rig.Runtime.ReleaseAsync(false, CancellationToken.None).Wait(SafetyMs));
        Assert.False(Done(release, UiLimitMs * 2), "release returned during the send");

        rig.A.FailNextSend = true;
        rig.A.SendBlock.Release();
        Finish(stuck, release);

        var log = rig.A.Log;
        for (int i = 0; i < 3; i++) rig.Step(rig.TickA);
        Assert.Equal(log, rig.A.Log);
        int closed = log.LastIndexOf("close");
        Assert.True(closed >= 0, "no close");
        Assert.DoesNotContain("open", log.Skip(closed));
        Assert.DoesNotContain("send", log.Skip(closed));
        Assert.Equal(1, rig.A.Closes);
        Assert.Equal(0, rig.A.Overlaps);
        Assert.Equal(0, rig.A.UsedAfterClose);
    }

    [Fact]
    public void T1232_After_release_the_session_link_refuses_Open_and_Send()
    {
        var rig = new Rig();

        // Private members of the session, reached by reflection (test only).
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var sessions = (System.Collections.IDictionary)typeof(DeviceSessionManager).GetField("_sessions", hidden)!.GetValue(rig.Manager)!;
        object session = sessions[Rig.Id(SerialA)]!;
        object controller = session.GetType().GetProperty("Controller")!.GetValue(session)!;
        var link = (IDeviceLink)controller.GetType().GetField("_link", hidden)!.GetValue(controller)!;

        Finish(rig.Runtime.ReleaseAsync(false, CancellationToken.None));
        var log = rig.A.Log;
        link.Close();
        Assert.False(link.Open());
        Assert.False(link.Send(FrameDecisionKind.Full, new byte[] { 1 }));
        rig.Step(rig.TickA);
        Assert.Equal(log, rig.A.Log);
    }
}
