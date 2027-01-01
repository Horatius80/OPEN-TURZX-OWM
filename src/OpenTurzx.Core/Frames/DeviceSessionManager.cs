// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.Core.Frames;

// S02 sec 3.5, 4 (one FramePipelineController per connected device); S08 4.3 (per-device activeTheme,
// rotation, brightness, sleepMode); S08 5.5 (multi-device, independent sessions keyed by stable id).
// Null config = no session. Config with Theme null = black frames (S02 C7).

// Per-device session input: theme doc (null = none configured), rotation degrees, FrameDeviceSettings (S08 4.3).
public sealed record DeviceSessionConfig(
    OpenThemeDocument? Theme, int RotationDegrees, FrameDeviceSettings Settings,
    int Flip = 0, IReadOnlyList<ScheduleWindow>? Schedule = null,
    int Brightness = 100, FrameRenderOptions? RenderOptions = null, int SleepDelayMin = 0);

// S08 4.5 SCOPE (COMPILE-ONLY stub): per-session render options handed to the frame source factory with the theme doc.
public sealed record FrameRenderOptions(bool HideData = false, bool Fahrenheit = false, bool OfflineClock = true, bool BurnPrevent = true, bool DrawVideoStill = false);

public sealed class DeviceSessionManager : IDisposable
{
    // T1215: one lane per link. The thread that holds Io does the port work; all others only queue.
    private sealed class Lane
    {
        public readonly object Io = new();
        public readonly ConcurrentQueue<Work> Pending = new();
        public volatile bool Retired; // the runtime closes this link; nothing may use it any more

        // Runs all queued work. A failure of own is returned to the thread that posted it; any other failure is logged.
        public ExceptionDispatchInfo? Drain(Work? own = null)
        {
            ExceptionDispatchInfo? failed = null;
            while (Pending.TryDequeue(out Work? work))
            {
                try { work.Run(); }
                catch (Exception e)
                {
                    if (ReferenceEquals(work, own)) failed = ExceptionDispatchInfo.Capture(e);
                    else work.LogFailure(e);
                }
            }
            return failed;
        }
    }

    private sealed class Work
    {
        public Work(Action run, Action<Exception> logFailure) { Run = run; LogFailure = logFailure; }
        public Action Run { get; }
        public Action<Exception> LogFailure { get; }
    }

    private sealed class Session
    {
        public Session(IDeviceLink link, FramePipelineController controller, DeviceSessionConfig config)
        { Link = link; Controller = controller; Config = config; }
        public IDeviceLink Link { get; }
        public FramePipelineController Controller { get; }
        public DeviceSessionConfig Config { get; set; }
        public OpenThemeDocument? Theme { get; set; }
        public IDisposable? Timer { get; set; }
        public Lane Lane { get; set; } = new(); // replaced by the lane of the link when the session is added
        public bool Retired => Lane.Retired;
        public int PeriodMs { get; set; }
        public int Flip;
        public long FramesSent;
        public long StartedAtMs;
        public volatile bool LiveFrameSent;
        public volatile bool AfterUnlock;
        public volatile bool StartupStopDone = true;
        public long LastCounterLogMs;
        // T100 device video start: one in-flight chain per session, newest generation wins.
        public int VideoGen;
        public Task VideoTask = Task.CompletedTask;
        public OpenThemeDocument? VideoTheme;
        public bool StopSent;
        // T925: the transport holds the port; ticks must not wait for it. One flag per kind of upload.
        public volatile bool VideoUploading;
        public volatile bool ManualUploading;
        public bool Uploading => VideoUploading || ManualUploading;
        public readonly CancellationTokenSource VideoCts = new();
    }

    // Counts successful frame sends for the session log; delegates everything else (never logs frame content).
    private sealed class CountingLink : IDeviceLink, IDeviceIdentity, ILinkWrapper, IDeviceStatusPollLink
    {
        private readonly IDeviceLink _inner;
        private readonly Action<string> _first;
        private bool _alreadyOpen = true; // the runtime opened the link before the session starts
        private readonly Action<string>? _warn;
        private readonly Action? _onReopened;
        private readonly Action? _onResync;
        public CountingLink(IDeviceLink inner, Action<string> first, Action<string>? warn = null, Action? onReopened = null, Action? onResync = null) { _inner = inner; _first = first; _warn = warn; _onReopened = onReopened; _onResync = onResync; }
        public IDeviceLink Inner => _inner;
        public Session? Owner { get; set; }
        private bool Retired => Owner?.Retired == true; // T1215: only the runtime closes a retired link
        public string? PanelName => (_inner as IDeviceIdentity)?.PanelName;
        public string? RomVersion => (_inner as IDeviceIdentity)?.RomVersion;
        public DeviceTransportKind Kind => _inner.Kind;
        public int MinPeriodMs => _inner.MinPeriodMs;
        // First Open after session start is a no-op (link already open); a reopen after Close is real.
        public bool Open()
        {
            if (Retired) return false;
            if (_alreadyOpen) { _alreadyOpen = false; return true; }
            bool ok = _inner.Open();
            if (ok) _onReopened?.Invoke();
            return ok;
        }
        // T149: the device asked for a resend (S01:572): its video state is stale, replay the start like a reopen.
        public DevicePollResult? PollDeviceStatus()
        {
            if (Retired) return null;
            DevicePollResult? pr = LinkSeams.Find<IDeviceStatusPollLink>(_inner)?.PollDeviceStatus();
            if (pr?.NeedResend == true) _onResync?.Invoke();
            return pr;
        }
        public void Close() { _alreadyOpen = false; if (!Retired) _inner.Close(); }
        public bool SetBrightness(int percent) => !Retired && _inner.SetBrightness(percent);
        public bool SetRotation(int degrees) => !Retired && _inner.SetRotation(degrees);
        public bool PowerOff() => !Retired && _inner.PowerOff();
        public bool Wake() => !Retired && _inner.Wake();
        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            if (Retired) return false;
            bool ok = _inner.Send(kind, payload);
            if (ok && Owner is { } s && ++s.FramesSent == 1) _first("first frame sent");
            if (!ok) _warn?.Invoke("frame send failed");
            return ok;
        }
    }

    private readonly DeviceRuntime _runtime;
    private readonly Func<string, DeviceSessionConfig?> _config;
    private readonly Func<OpenThemeDocument, FrameRenderOptions, IFrameSource> _sourceFactory;
    private readonly IDeviceScheduler _scheduler;
    private readonly ITimeSource _clock;
    private readonly Func<TimeSpan> _localTime;
    private readonly Func<OpenThemeDocument, (string Name, byte[] Data)?>? _videoResolver;
    // T1215 lock order: lane (Lane.Io) -> _gate -> runtime _gate. Never wait for a lane or do lane work under _gate.
    // _renderGate, _configGate and _lastWarnMs come last and never cover port I/O.
    private readonly object _gate = new();
    private readonly object _renderGate = new(); // the renderer is shared by all sessions
    private readonly object _configGate = new();
    // T1222: counts setting changes (under _gate); a session built across one is stale.
    private int _configChanges;
    // T1223: time of the last unlock (0 = none) and the panels already started since then (both under _gate).
    private long _unlockMarkMs;
    private readonly HashSet<string> _unlockStarted = new();
    private readonly Dictionary<IDeviceLink, Lane> _lanes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Session> _sessions = new();
    private readonly HashSet<string> _stopped = new();
    private readonly Dictionary<string, Task> _videoStops = new(); // T966: a new session's video chain starts behind these
    private readonly Action<IReadOnlyCollection<TelemetryBinding>>? _demandSink;
    private readonly Func<bool>? _isTelemetryReady;
    private readonly Func<OpenThemeDocument, Bgra32Image>? _loadingFrameFactory;
    private int? _globalRefreshMs;
    private bool _disposed;
    private readonly OpenTurzx.Core.Logging.RollingLog? _log;

    public DeviceSessionManager(
        DeviceRuntime runtime,
        Func<string, DeviceSessionConfig?> config,
        Func<OpenThemeDocument, FrameRenderOptions, IFrameSource> sourceFactory,
        IDeviceScheduler scheduler,
        ITimeSource clock,
        Func<TimeSpan>? localTime = null,
        Action<IReadOnlyCollection<TelemetryBinding>>? demandSink = null,
        OpenTurzx.Core.Logging.RollingLog? log = null,
        Func<OpenThemeDocument, (string Name, byte[] Data)?>? videoResolver = null,
        Func<bool>? isTelemetryReady = null,
        Func<OpenThemeDocument, Bgra32Image>? loadingFrameFactory = null)
    {
        _videoResolver = videoResolver;
        _isTelemetryReady = isTelemetryReady;
        _loadingFrameFactory = loadingFrameFactory;
        _log = log;
        _runtime = runtime;
        _config = config;
        _sourceFactory = sourceFactory;
        _scheduler = scheduler;
        _clock = clock;
        _demandSink = demandSink;
        _localTime = localTime ?? (() => DateTime.Now.TimeOfDay);
        _runtime.BeforeLinkClose += OnBeforeLinkClose; // stays attached after Dispose: a release still waits for a running send
        _runtime.DevicesChanged += OnDevicesChanged;
        Reconcile();
    }

    // T809: in-memory theme held by the live sink; asked on every session (re)build. null result = config theme.
    public Func<string, OpenThemeDocument?>? ThemeOverride { get; set; }

    // Number of live sessions (one per Connected device with a config).
    public int ActiveSessionCount
    {
        get { lock (_gate) return _sessions.Count; }
    }

    // True when every active session has sent at least one live theme frame to its panel (or no sessions are active).
    public bool AllSessionsSentFirstFrame
    {
        get { lock (_gate) return _sessions.Values.All(s => _loadingFrameFactory is not null ? s.LiveFrameSent : Volatile.Read(ref s.FramesSent) >= 1); }
    }

    public bool IsRunning(string deviceId) { lock (_gate) return _sessions.ContainsKey(deviceId); }

    // Pauses the frames of one panel while a manual upload holds its port. False: no session, or an upload already runs.
    // T1221: returns after the running port work of the panel ends, or after SuspendWaitMs.
    public bool TryBeginManualUpload(string deviceId, out int token)
    {
        lock (_gate)
            if (!ClaimManualUpload(deviceId, out token)) return false;
        WaitForPanelIo(deviceId, token);
        return true;
    }

    // Called under _gate.
    private bool ClaimManualUpload(string deviceId, out int token)
    {
        token = -1;
        if (_manualUploads.ContainsKey(deviceId)) return false; // T1217: the pause belongs to the device, not to a session
        if (!_sessions.TryGetValue(deviceId, out Session? s) || s.Uploading) return false;
        _manualUploads[deviceId] = token = ++_uploadToken;
        s.ManualUploading = true;
        return true;
    }

    // Never called under _gate. A session recreated during the wait is waited for too.
    private void WaitForPanelIo(string deviceId, int token)
    {
        long deadline = Environment.TickCount64 + SuspendWaitMs;
        Session? waited = null;
        while (true)
        {
            Session? s;
            lock (_gate)
            {
                if (!_manualUploads.TryGetValue(deviceId, out int active) || active != token) return;
                if (!_sessions.TryGetValue(deviceId, out s) || ReferenceEquals(s, waited)) return;
            }
            if (!Monitor.TryEnter(s.Lane.Io, (int)Math.Max(0, deadline - Environment.TickCount64))) return;
            try { s.Lane.Drain(); }
            finally { Monitor.Exit(s.Lane.Io); }
            Pump(s.Lane);
            waited = s;
        }
    }

    public void EndManualUpload(string deviceId, int token)
    {
        lock (_gate)
        {
            if (!_manualUploads.TryGetValue(deviceId, out int active) || active != token) return;
            _manualUploads.Remove(deviceId);
            if (_sessions.TryGetValue(deviceId, out Session? s)) s.ManualUploading = false;
        }
    }

    // T1217: one manager-wide counter; the active token is kept per device, so a recreated session stays paused.
    private int _uploadToken;
    private readonly Dictionary<string, int> _manualUploads = new(); // guarded by _gate

    // Release action for a manual upload. Without a session the pause waits for the next one. Null: an upload already runs.
    public Action? GuardManualUpload(string deviceId)
    {
        int token;
        lock (_gate)
            if (!ClaimManualUpload(deviceId, out token))
            {
                if (_manualUploads.ContainsKey(deviceId) || _sessions.ContainsKey(deviceId)) return null;
                int pending = ++_uploadToken;
                _manualUploads[deviceId] = pending;
                return () => EndManualUpload(deviceId, pending);
            }
        WaitForPanelIo(deviceId, token);
        return () => EndManualUpload(deviceId, token);
    }

    private const int SuspendWaitMs = 1500; // for all panels together

    // S02 4.2 P5: PC suspend/resume (brightness 0 / restore + FULL frame). Lock/unlock: nothing.
    public void SystemSuspend()
    {
        var posted = new List<(Lane Lane, Work Work)>();
        lock (_gate)
            foreach ((string id, Session s) in _sessions) posted.Add((s.Lane, Post(id, s, s.Controller.OnSystemSuspend)));
        try { PumpAll(posted); }
        finally
        {
            // T1215: the PC sleeps soon after the return, so give a running send the time to end.
            long deadline = Environment.TickCount64 + SuspendWaitMs;
            foreach ((Lane lane, _) in posted)
            {
                if (!Monitor.TryEnter(lane.Io, (int)Math.Max(0, deadline - Environment.TickCount64))) continue;
                try { lane.Drain(); }
                finally { Monitor.Exit(lane.Io); }
                Pump(lane);
            }
        }
    }

    public void SystemResume()
    {
        var posted = new List<(Lane Lane, Work Work)>();
        lock (_gate)
            foreach ((string id, Session s) in _sessions) posted.Add((s.Lane, Post(id, s, s.Controller.OnSystemResume)));
        PumpAll(posted);
    }

    private void OnDevicesChanged() => Reconcile();

    // Called under _gate.
    private Lane LaneFor(IDeviceLink link)
    {
        if (!_lanes.TryGetValue(link, out Lane? lane)) _lanes[link] = lane = new Lane();
        return lane;
    }

    // Queues lane work; the caller runs Pump after leaving _gate. Queueing under _gate keeps the order of the state changes.
    // The work is skipped for a retired link, and for a dropped session unless evenIfDropped.
    private Work Post(string id, Session s, Action action, bool evenIfDropped = false)
    {
        var work = new Work(() =>
        {
            if (s.Retired) return;
            if (!evenIfDropped)
                lock (_gate) if (_disposed || !_sessions.ContainsValue(s)) return;
            action();
        }, e => WarnLimited(id, "queued panel command failed: " + e.GetType().Name + " " + RedId(id)));
        s.Lane.Pending.Enqueue(work);
        return work;
    }

    // Runs queued work if the lane is free. A busy lane is drained by its holder, so the caller never waits.
    // own = the work the caller has just posted: if it runs and fails here, the caller gets the exception.
    private static void Pump(Lane lane, Work? own = null)
    {
        if (Monitor.IsEntered(lane.Io)) return; // called from lane work: the outer drain goes on
        ExceptionDispatchInfo? failed = null;
        while (!lane.Pending.IsEmpty && Monitor.TryEnter(lane.Io))
        {
            try { failed = lane.Drain(own) ?? failed; }
            finally { Monitor.Exit(lane.Io); }
        }
        failed?.Throw();
    }

    // One failing panel does not keep the others from their work; the caller gets the first failure.
    private static void PumpAll(List<(Lane Lane, Work Work)> posted)
    {
        ExceptionDispatchInfo? failed = null;
        foreach ((Lane lane, Work work) in posted)
        {
            try { Pump(lane, work); }
            catch (Exception e)
            {
                if (failed is null) failed = ExceptionDispatchInfo.Capture(e);
                else work.LogFailure(e);
            }
        }
        failed?.Throw();
    }

    // The runtime is about to close the link: end its session, then wait until a running send is over.
    private void OnBeforeLinkClose(IDeviceLink link)
    {
        Lane? lane;
        lock (_gate)
        {
            if (!_lanes.Remove(link, out lane)) return;
            lane.Retired = true;
            foreach (string id in _sessions.Where(kv => kv.Value.Lane == lane).Select(kv => kv.Key).ToList()) Drop(id);
        }
        lock (lane.Io) lane.Pending.Clear();
    }

    // Per-device run/stop. false: end the session (link stays open); the id stays stopped across Reconcile.
    // true: clear the stop and report whether a session exists afterwards. Disposed: false.
    public bool SetRunState(string deviceId, bool running)
    {
        Session? s = null;
        Work? stop = null;
        lock (_gate)
        {
            if (_disposed) return false;
            if (running) _stopped.Remove(deviceId);
            else
            {
                _stopped.Add(deviceId);
                if (_sessions.TryGetValue(deviceId, out s)) stop = Post(deviceId, s, () => StopVideo(s), evenIfDropped: true);
            }
        }
        if (running)
        {
            Reconcile(); // outside _gate: it reads the runtime device list before locking
            lock (_gate) return _sessions.ContainsKey(deviceId);
        }
        if (s is not null) Pump(s.Lane, stop);
        bool restarted;
        lock (_gate)
        {
            if (_sessions.TryGetValue(deviceId, out Session? current) && current == s) Drop(deviceId);
            PushDemand();
            restarted = !_stopped.Contains(deviceId);
        }
        if (restarted) Reconcile(); // a start came in meanwhile and still saw the old session
        return true;

        void StopVideo(Session old)
        {
            if (old.VideoTask.IsCompleted) _runtime.StopDeviceVideo(deviceId);
            else
            {
                // T865: a running video chain may still send play: stop once it has ended (the drop cancels it).
                old.VideoTask.ContinueWith(_ =>
                {
                    Post(deviceId, old, () =>
                    {
                        lock (_gate) if (_disposed || !_stopped.Contains(deviceId)) return;
                        _runtime.StopDeviceVideo(deviceId);
                    }, evenIfDropped: true);
                    Pump(old.Lane);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            StopSerialVideo(deviceId, old);
        }
    }

    // T966: StopDeviceVideo covers WCH only; other links stop a running theme video here, after the video chain ended.
    // Runs on the lane.
    private void StopSerialVideo(string id, Session s)
    {
        IDeviceFileLink? file = LinkSeams.Find<IDeviceFileLink>(s.Link);
        if (file is null || s.Link.Kind == DeviceTransportKind.Wch || s.VideoTheme is null) return;
        Task stop = s.VideoTask.ContinueWith(async _ =>
        {
            lock (_gate) if (_disposed) return;
            try
            {
                if (!await file.StopAsync(CancellationToken.None).ConfigureAwait(false)) WarnLimited(id, "video stop failed " + RedId(id));
            }
            catch (Exception e) { WarnLimited(id, "video stop failed: " + e.GetType().Name + " " + RedId(id)); }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        lock (_gate) _videoStops[id] = stop;
    }

    private void Reconcile()
    {
        IReadOnlyList<DeviceRuntimeEntry> devices = _runtime.Devices;
        var added = new List<(string Id, IDeviceLink Link)>();
        lock (_gate)
        {
            if (_disposed) return;
            var connected = new HashSet<string>();
            foreach (DeviceRuntimeEntry d in devices)
            {
                if (d.State != DeviceRuntimeState.Connected || _stopped.Contains(d.Id)) continue;
                connected.Add(d.Id);
                if (!_runtime.TryGetLink(d.Id, out IDeviceLink link)) { connected.Remove(d.Id); continue; }
                if (_sessions.TryGetValue(d.Id, out Session? existing))
                {
                    if (ReferenceEquals(existing.Link, link)) continue;
                    Drop(d.Id);
                }
                added.Add((d.Id, link));
            }
            foreach (string id in new List<string>(_sessions.Keys))
                if (!connected.Contains(id)) Drop(id);
        }
        ExceptionDispatchInfo? failed = null;
        foreach ((string id, IDeviceLink link) in added)
        {
            try
            {
                DeviceSessionConfig? cfg;
                int seen;
                do // T1222: a setting changed during the start: read the config and build again
                {
                    lock (_gate) seen = _configChanges;
                    lock (_configGate) cfg = _config(id);
                }
                while (cfg is not null && !StartSession(id, link, cfg, seen));
            }
            catch (Exception e)
            {
                // The other panels still start; the caller gets the first failure.
                if (failed is null) failed = ExceptionDispatchInfo.Capture(e);
                else WarnLimited(id, "session start failed: " + e.GetType().Name + " " + RedId(id));
            }
        }
        lock (_gate) if (!_disposed) PushDemand();
        failed?.Throw();
    }

    private const OpenTurzx.Core.Logging.LogLevel Info = OpenTurzx.Core.Logging.LogLevel.Info;

    private void Log(OpenTurzx.Core.Logging.LogLevel level, string msg)
    {
        try { _log?.Write(level, "device", msg); } catch { }
    }

    private readonly Dictionary<string, long> _lastWarnMs = new();

    // Warn at most once per minute per device id (key = id + message kind).
    private void WarnLimited(string id, string msg)
    {
        long now = _clock.MonotonicMs;
        string key = id + "|" + (msg.Length > 12 ? msg.Substring(0, 12) : msg);
        lock (_lastWarnMs)
        {
            if (_lastWarnMs.TryGetValue(key, out long last) && now - last < 60000) return;
            _lastWarnMs[key] = now;
        }
        Log(OpenTurzx.Core.Logging.LogLevel.Warn, msg);
    }

    private sealed class GuardedSource : IFrameSource
    {
        private readonly IFrameSource _inner;
        private readonly object _renderGate;
        private readonly Action<string> _warn;
        private readonly int _w, _h;
        private Bgra32Image? _last;
        public GuardedSource(IFrameSource inner, object renderGate, Action<string> warn, int w, int h) { _inner = inner; _renderGate = renderGate; _warn = warn; _w = w; _h = h; }
        public Bgra32Image RenderNext()
        {
            try { lock (_renderGate) return _last = _inner.RenderNext(); }
            catch (Exception e)
            {
                _warn("render failed: " + e.GetType().Name);
                return _last ?? new Bgra32Image(_w, _h, new uint[_w * _h]);
            }
        }
    }

    private sealed class LoadingGateSource : IFrameSource
    {
        private const long MaxWaitMs = 10000;
        private const long MinLoadingMs = 1500;
        private readonly IFrameSource _inner;
        private readonly Func<bool> _isReady;
        private readonly Func<Bgra32Image> _makeLoading;
        private readonly ITimeSource _clock;
        private readonly long _startedAt;
        private readonly Action _onLive;
        private readonly Func<bool> _afterUnlock;
        private Bgra32Image? _loading;
        private bool _released;

        public LoadingGateSource(IFrameSource inner, Func<bool> isReady, Func<Bgra32Image> makeLoading, ITimeSource clock, long startedAt, Action onLive, Func<bool> afterUnlock)
        {
            _inner = inner;
            _isReady = isReady;
            _makeLoading = makeLoading;
            _clock = clock;
            _startedAt = startedAt;
            _onLive = onLive;
            _afterUnlock = afterUnlock;
        }

        public Bgra32Image RenderNext()
        {
            if (!_released)
            {
                long elapsed = _clock.MonotonicMs - _startedAt;
                if ((!_isReady() && elapsed < MaxWaitMs) || (_afterUnlock() && elapsed < MinLoadingMs))
                    return _loading ??= _makeLoading();
                _released = true;
            }
            Bgra32Image img = _inner.RenderNext();
            _onLive();
            return img;
        }
    }

    private sealed class FirstFrameSource : IFrameSource
    {
        private readonly IFrameSource _inner;
        private readonly Action _onLive;

        public FirstFrameSource(IFrameSource inner, Action onLive)
        {
            _inner = inner;
            _onLive = onLive;
        }

        public Bgra32Image RenderNext()
        {
            Bgra32Image img = _inner.RenderNext();
            _onLive();
            return img;
        }
    }

    // T101: one place for every theme (re)build: inner source overlay mode, guard wrap.
    // Runs on the caller thread outside _gate; the queued apply action sets the video flag of the controller.
    private IFrameSource BuildSource(string id, FramePipelineController controller, OpenThemeDocument theme, FrameRenderOptions options, Session? loadingSession = null)
    {
        IFrameSource inner = _sourceFactory(theme, options);
        if (inner is ThemeFrameSource tfs)
        {
            tfs.OverlayMode = () => controller.ThemeHasVideo;
            tfs.RenderFailed = e => WarnLimited(id, "render failed: " + e.GetType().Name + " " + RedId(id));
        }
        IFrameSource wrapped = WrapSource(id, inner, theme);
        if (loadingSession is not null && _isTelemetryReady is not null && _loadingFrameFactory is not null)
        {
            return new LoadingGateSource(wrapped, () => loadingSession.StartupStopDone && _isTelemetryReady(), () => { lock (_renderGate) return _loadingFrameFactory(theme); }, _clock, loadingSession.StartedAtMs, () => loadingSession.LiveFrameSent = true, () => loadingSession.AfterUnlock);
        }
        if (_loadingFrameFactory is not null)
        {
            // R1-A11: a source built without the gate still has to mark the first live frame.
            Session? pending = loadingSession;
            if (pending is null) lock (_gate) _sessions.TryGetValue(id, out pending);
            if (pending is { LiveFrameSent: false })
                return new FirstFrameSource(wrapped, () => pending.LiveFrameSent = true);
        }
        return wrapped;
    }

    private IFrameSource WrapSource(string id, IFrameSource inner, OpenThemeDocument theme) =>
        new GuardedSource(inner, _renderGate, m => WarnLimited(id, m + " " + RedId(id)), Math.Max(1, theme.Canvas?.Width ?? 1), Math.Max(1, theme.Canvas?.Height ?? 1));

    // T1223: the next start of each panel keeps the LOADING picture for a minimum time.
    public void MarkUnlockStart(long atMs)
    {
        lock (_gate)
        {
            _unlockMarkMs = atMs;
            _unlockStarted.Clear();
        }
    }

    // T925: live brightness/rotation are stored in the session so reconnect and later theme (re)applies keep them.
    public bool SetBrightness(string deviceId, int percent)
    {
        Session? s;
        Work work;
        lock (_gate)
        {
            _configChanges++;
            if (_disposed || !_sessions.TryGetValue(deviceId, out s)) return false;
            s.Config = s.Config with { Brightness = percent };
            work = Post(deviceId, s, () => s.Controller.SetBrightness(percent));
        }
        Pump(s.Lane, work);
        return true;
    }

    public bool SetRotation(string deviceId, int degrees)
    {
        Session? s;
        Work work;
        lock (_gate)
        {
            _configChanges++;
            if (_disposed || !_sessions.TryGetValue(deviceId, out s)) return false;
            bool turned = (s.Config.RotationDegrees == 180) != (degrees == 180);
            s.Config = s.Config with { RotationDegrees = degrees };
            work = Post(deviceId, s, () =>
            {
                s.Controller.SetRotation(degrees);
                if (turned) SendVideoTurnAsync(deviceId, s);
            });
        }
        Pump(s.Lane, work);
        return true;
    }

    // T998: panel rotation of a connected device's session; false when there is no session for the id.
    public bool TryGetRotation(string deviceId, out int degrees)
    {
        lock (_gate)
        {
            if (_disposed || !_sessions.TryGetValue(deviceId, out Session? s))
            {
                degrees = 0;
                return false;
            }
            degrees = s.Config.RotationDegrees;
            return true;
        }
    }

    // T970: panel rotation of a connected device's session; 0 when there is no session for the id.
    public int GetRotation(string deviceId) => TryGetRotation(deviceId, out int degrees) ? degrees : 0;

    // Stores the saved image flip of a connected device's session. T963: panel content is never mirrored.
    public void SetFlip(string deviceId, int flip)
    {
        lock (_gate)
        {
            _configChanges++;
            if (_disposed || !_sessions.TryGetValue(deviceId, out Session? s)) return;
            s.Flip = flip & 3;
        }
    }

    // Global display refresh cadence (1000 ms = 1 FPS, 250 ms = 4 FPS); clamped per device to link.MinPeriodMs.
    public void ApplyGlobalRefreshMs(int refreshMs)
    {
        int clamped = Math.Max(250, refreshMs);
        var posted = new List<(Lane Lane, Work Work)>();
        lock (_gate)
        {
            _globalRefreshMs = clamped;
            if (_disposed) return;
            foreach ((string id, Session s) in _sessions)
            {
                int p = Math.Max(clamped, s.Link.MinPeriodMs);
                posted.Add((s.Lane, Post(id, s, () => s.Controller.SetRefreshMs(p))));
                if (p != s.PeriodMs)
                {
                    s.Timer?.Dispose();
                    s.PeriodMs = p;
                    s.Timer = _scheduler.Every(TimeSpan.FromMilliseconds(p), () => TickSession(s));
                }
            }
        }
        PumpAll(posted);
    }

    private int ResolvePeriodMs(OpenThemeDocument? theme, IDeviceLink link) =>
        _globalRefreshMs is int g ? Math.Max(g, link.MinPeriodMs) : SessionPacing.IntervalMs(theme, link);

    // S08 SCOPE3: global units change reaches running sessions; new source from the next frame, no reconnect, no link op.
    public void ApplyGlobalUnits(bool imperial)
    {
        var changed = new List<(string Id, Session S, OpenThemeDocument Theme, FrameRenderOptions Options)>();
        lock (_gate)
        {
            _configChanges++;
            if (_disposed) return;
            foreach ((string id, Session s) in _sessions)
            {
                FrameRenderOptions o = (s.Config.RenderOptions ?? new FrameRenderOptions()) with { Fahrenheit = imperial };
                s.Config = s.Config with { RenderOptions = o };
                if (s.Theme is { } theme) changed.Add((id, s, theme, o));
            }
        }
        foreach ((string id, Session s, OpenThemeDocument theme, FrameRenderOptions o) in changed)
        {
            IFrameSource source = BuildSource(id, s.Controller, theme, o);
            Work work;
            lock (_gate)
            {
                // A newer theme or option change brings its own source.
                if (!ReferenceEquals(s.Theme, theme) || s.Config.RenderOptions != o) continue;
                int rotation = s.Config.RotationDegrees;
                work = Post(id, s, () =>
                {
                    s.Controller.SetThemeHasVideo(theme.Elements.Any(e => e is OpenVideoElement && e.Visible));
                    s.Controller.ApplyTheme(source, rotation);
                    StartThemeVideoAsync(id, s, theme);
                });
            }
            Pump(s.Lane, work);
        }
    }

    // S08 RO1/RO8: per-device display options reach the running session; new source from the next frame, no reconnect, no link op.
    public void ApplyDisplayOptions(string deviceId, bool? hideData, bool? burnPrevent = null)
    {
        Session? s;
        FrameRenderOptions o;
        OpenThemeDocument? theme;
        Work? work = null;
        lock (_gate)
        {
            _configChanges++;
            if (_disposed || !_sessions.TryGetValue(deviceId, out s)) return;
            o = (s.Config.RenderOptions ?? new FrameRenderOptions()) with { };
            if (hideData is bool h) o = o with { HideData = h };
            if (burnPrevent is bool b) o = o with { BurnPrevent = b };
            s.Config = s.Config with { RenderOptions = o };
            if (burnPrevent is bool bp) work = Post(deviceId, s, () => s.Controller.SetBurnPrevent(bp));
            theme = s.Theme;
        }
        Pump(s.Lane, work);
        if (theme is null) return;
        IFrameSource source = BuildSource(deviceId, s.Controller, theme, o);
        lock (_gate)
        {
            if (!ReferenceEquals(s.Theme, theme) || s.Config.RenderOptions != o) return; // a newer change brings its own source
            int rotation = s.Config.RotationDegrees;
            work = Post(deviceId, s, () =>
            {
                s.Controller.SetThemeHasVideo(theme.Elements.Any(e => e is OpenVideoElement && e.Visible));
                s.Controller.ApplyTheme(source, rotation);
                StartThemeVideoAsync(deviceId, s, theme);
            });
        }
        Pump(s.Lane, work);
    }

    private static string RedId(string id)
    {
        int i = id.IndexOf(':');
        return i < 0 ? OpenTurzx.Core.Logging.Redactor.Serial(id) : id.Substring(0, i + 1) + OpenTurzx.Core.Logging.Redactor.Serial(id.Substring(i + 1));
    }

    // False = a setting changed since the config was read; nothing was started.
    private bool StartSession(string id, IDeviceLink link, DeviceSessionConfig cfg, int seen)
    {
        try
        {
            lock (_configGate) if (ThemeOverride?.Invoke(id) is { } held) cfg = cfg with { Theme = held };
        }
        catch (Exception ex) { WarnLimited(id, "theme override failed: " + ex.GetType().Name); }
        string rid = RedId(id);
        Session? sess = null;
        // T118: a real reopen may lose the device video (S01:616): replay the video start / Stop for the session theme.
        // Called by the link inside a tick, so it runs on the lane.
        Action replayVideo = () =>
        {
            if (sess is not { } cur) return;
            cur.VideoTheme = null;
            cur.StopSent = false;
            if (cur.Theme is { } t) StartThemeVideoAsync(id, cur, t);
        };
        var counting = new CountingLink(link, m => Log(Info, m + " " + rid), m => WarnLimited(id, m + " " + rid), replayVideo, replayVideo);
        int initialPeriod;
        lock (_gate) initialPeriod = ResolvePeriodMs(cfg.Theme, link);
        var controller = new FramePipelineController(_clock, _localTime, counting, cfg.Settings,
            pacing: new FramePacingOptions(RefreshMs: initialPeriod),
            tickLog: m => Log(OpenTurzx.Core.Logging.LogLevel.Debug, m + " " + rid));
        var s = new Session(link, controller, cfg) { Theme = cfg.Theme, Flip = cfg.Flip & 3, StartedAtMs = _clock.MonotonicMs, LastCounterLogMs = _clock.MonotonicMs };
        sess = s;
        counting.Owner = s;
        controller.SetBurnPrevent((cfg.RenderOptions ?? new FrameRenderOptions()).BurnPrevent);
        if (cfg.Schedule is { Count: > 0 }) controller.SetSchedule(cfg.Schedule);
        IFrameSource? source = null;
        ExceptionDispatchInfo? failed = null;
        try { if (cfg.Theme is not null) source = BuildSource(id, controller, cfg.Theme, cfg.RenderOptions ?? new FrameRenderOptions(), loadingSession: s); }
        catch (Exception e)
        {
            // T1222: the session still starts without a theme, so a later SetActiveTheme reaches it.
            failed = ExceptionDispatchInfo.Capture(e);
            cfg = cfg with { Theme = null };
            s.Theme = null;
        }
        Work start;
        lock (_gate)
        {
            // The device, the run state or the sessions may have changed since Reconcile looked.
            if (_disposed || _stopped.Contains(id) || _sessions.ContainsKey(id)
                || !_runtime.TryGetLink(id, out IDeviceLink current) || !ReferenceEquals(current, link)) return true;
            if (_configChanges != seen) return false;
            Log(Info, $"session start {rid} theme={cfg.Theme?.Name ?? "none"}");
            s.Lane = LaneFor(link);
            s.PeriodMs = ResolvePeriodMs(cfg.Theme, link);
            int period = s.PeriodMs;
            // A panel that connects later than 30 s after the unlock is not marked.
            s.AfterUnlock = _unlockMarkMs != 0 && s.StartedAtMs - _unlockMarkMs <= 30000 && _unlockStarted.Add(id);
            if (_manualUploads.ContainsKey(id)) s.ManualUploading = true; // T1217: the device is paused while a manual upload runs
            start = Post(id, s, () =>
            {
                // A stop queued before this start may have added its task just now.
                lock (_gate) if (_videoStops.TryGetValue(id, out Task? pendingStop)) s.VideoTask = pendingStop;
                controller.SetRefreshMs(period);
                if (cfg.Theme is { } theme) controller.SetThemeHasVideo(theme.Elements.Any(e => e is OpenVideoElement && e.Visible));
                controller.Start(source, cfg.RotationDegrees);
                if (cfg.Theme is { } startTheme) StartThemeVideoAsync(id, s, startTheme);
                if (cfg.Brightness != 100) controller.SetBrightness(cfg.Brightness);
            });
            s.Timer = _scheduler.Every(TimeSpan.FromMilliseconds(period), () => TickSession(s));
            _sessions[id] = s; // last: a start that throws leaves no half session
        }
        Pump(s.Lane, start);
        failed?.Throw();
        return true;
    }

    private void PushDemand()
    {
        if (_demandSink is null) return;
        var map = new Dictionary<(string, string), TelemetryBinding>();
        foreach (Session s in _sessions.Values)
        {
            if (s.Theme is null) continue;
            foreach (TelemetryBinding b in ThemeDemand.Collect(s.Theme))
            {
                var k = (b.Key, b.Sub);
                if (!map.TryGetValue(k, out TelemetryBinding? o) || o.History < b.History) map[k] = b;
            }
        }
        _demandSink(new List<TelemetryBinding>(map.Values));
    }

    private void TickSession(Session s)
    {
        if (s.Uploading || !Monitor.TryEnter(s.Lane.Io)) return;
        try
        {
            s.Lane.Drain();
            lock (_gate) if (_disposed || s.Retired || s.Uploading || s.Timer is null || !_sessions.ContainsValue(s)) return;
            // When no loading screen factory is provided, hold Frame #1 briefly until telemetry is ready.
            if (_loadingFrameFactory is null && Volatile.Read(ref s.FramesSent) == 0 && _isTelemetryReady is not null
                && _clock.MonotonicMs - s.StartedAtMs < 5000 && !_isTelemetryReady())
                return;
            s.Controller.Tick();
            long now = _clock.MonotonicMs;
            if (now - s.LastCounterLogMs >= 60000)
            {
                s.LastCounterLogMs = now;
                Log(OpenTurzx.Core.Logging.LogLevel.Debug, $"frames sent={s.FramesSent}");
            }
        }
        finally
        {
            Monitor.Exit(s.Lane.Io);
            Pump(s.Lane); // work queued during the tick
        }
    }

    private void Drop(string id)
    {
        if (!_sessions.Remove(id, out Session? s)) return;
        s.Timer?.Dispose();
        s.Timer = null;
        _ = s.VideoCts.CancelAsync(); // the token is cancelled now; its callbacks must not run under _gate
    }

    // T100 (S01 5.4/5.5/5.9): start the theme video on the device after the frame pipeline runs; non-video theme stops it.
    // Runs on the lane; the work runs on the thread pool, one chain per session, the newest call wins. Failures only warn.
    private void StartThemeVideoAsync(string id, Session s, OpenThemeDocument theme)
    {
        IDeviceFileLink? file = LinkSeams.Find<IDeviceFileLink>(s.Link);
        IDeviceVideoStartLink? start = LinkSeams.Find<IDeviceVideoStartLink>(s.Link);
        if (file is null || start is null) return;
        bool hasVideo = theme.Elements.Any(e => e is OpenVideoElement && e.Visible);
        if (hasVideo ? ReferenceEquals(s.VideoTheme, theme) : s.VideoTheme is null && s.StopSent) return;
        (string Name, byte[] Data)? clip = hasVideo ? _videoResolver?.Invoke(theme) : null;
        // T997 (S01 5.4): the panel may already store the video, so the name is enough without the local file.
        string? name = hasVideo ? clip?.Name ?? ThemeVideoResolver.VideoName(theme) : null;
        if (hasVideo && name is null)
        {
            WarnLimited(id, "video not available " + RedId(id));
            EnableStillFallback();
            if (s.VideoTheme is null && s.StopSent) return;
        }
        s.VideoTheme = name is null ? null : theme;
        s.StopSent = name is null;
        if (name is null && !s.LiveFrameSent) s.StartupStopDone = false;
        bool wide = SerialPanelTable.ByName(LinkSeams.Find<IDeviceIdentity>(s.Link)?.PanelName ?? "")?.WideGate == true;
        int gen = Interlocked.Increment(ref s.VideoGen);
        Task prev = s.VideoTask;
        CancellationToken ct = s.VideoCts.Token;
        s.VideoTask = Task.Run(async () =>
        {
            try
            {
                try { await prev.ConfigureAwait(false); } catch (OperationCanceledException) { }
                if (gen != Volatile.Read(ref s.VideoGen) || ct.IsCancellationRequested) return;
                if (name is null)
                {
                    // Run StopAsync while the LOADING screen is on the panel (after Frame #1), so the live theme never freezes after switching.
                    for (int i = 0; i < 200 && Volatile.Read(ref s.FramesSent) < 1; i++)
                        await Task.Delay(10, ct).ConfigureAwait(false);
                    if (gen != Volatile.Read(ref s.VideoGen) || ct.IsCancellationRequested) return;
                    try { await file.StopAsync(ct).ConfigureAwait(false); }
                    finally { s.StartupStopDone = true; }
                    if (s.LiveFrameSent || _loadingFrameFactory is null) RequestFull();
                    return;
                }
                // The device blends the overlay on a running video: wait (bounded) for the first live frame of this session.
                for (int i = 0; i < 400 && !(_loadingFrameFactory is not null ? s.LiveFrameSent : Volatile.Read(ref s.FramesSent) >= 1); i++)
                    await Task.Delay(25, ct).ConfigureAwait(false);
                if (gen != Volatile.Read(ref s.VideoGen)) return;
                StorageInfo? st = await file.ReadStorageAsync(ct).ConfigureAwait(false);
                bool sd = st is { SdTotal: > 1024 };
                string? path = null;
                foreach (string p in DeviceVideoPaths.Lookup(wide, name, sd))
                    if (await file.SizeAsync(p, ct).ConfigureAwait(false) > 0) { path = p; break; }
                if (gen != Volatile.Read(ref s.VideoGen)) return;
                if (path is null)
                {
                    if (clip is not { } c)
                    {
                        await file.StopAsync(ct).ConfigureAwait(false);
                        VideoFailed("video not available");
                        EnableStillFallback();
                        return;
                    }
                    path = DeviceVideoPaths.UploadTarget(wide, name, sd);
                    // Wait for a running manual upload; check and claim together so a new one cannot slip in.
                    while (true)
                    {
                        lock (_gate)
                        {
                            if (gen != Volatile.Read(ref s.VideoGen)) return;
                            if (!s.ManualUploading) { s.VideoUploading = true; break; }
                        }
                        await Task.Delay(25, ct).ConfigureAwait(false);
                    }
                    DeviceFileOutcome uploaded;
                    try { uploaded = await file.UploadAsync(path, c.Data, ct).ConfigureAwait(false); }
                    finally { s.VideoUploading = false; }
                    if (uploaded != DeviceFileOutcome.Ok) { VideoFailed("video upload failed"); return; }
                    if (gen != Volatile.Read(ref s.VideoGen)) return;
                }
                // T966: op 120 does not replace a video that already plays; stop it first.
                if (!await file.StopAsync(ct).ConfigureAwait(false)) WarnLimited(id, "video stop failed " + RedId(id));
                if (gen != Volatile.Read(ref s.VideoGen) || ct.IsCancellationRequested) return;
                PrepareVideo(start, s);
                if (!await file.PlayVideoAsync(path, true, ct).ConfigureAwait(false)) { VideoFailed("video play failed"); return; }
                start.FramesReady();
                // T160 (S01 5.8): two full frames 100 ms apart after op 134 (deltas of an unchanged background never refresh the screen).
                RequestFull();
                await Task.Delay(100, ct).ConfigureAwait(false);
                RequestFull();
            }
            catch (OperationCanceledException) { s.StartupStopDone = true; }
            catch (Exception e) { s.StartupStopDone = true; VideoFailed("video start failed: " + e.GetType().Name); }
        });

        void RequestFull()
        {
            Post(id, s, () => { if (gen == Volatile.Read(ref s.VideoGen)) s.Controller.RequestFullFrame(); });
            Pump(s.Lane);
        }

        void EnableStillFallback()
        {
            if (!theme.Elements.Any(e => e is OpenVideoElement v && e.Visible && !string.IsNullOrEmpty(v.Still) && theme.Assets.ContainsKey(v.Still!)))
                return;
            FrameRenderOptions o;
            lock (_gate)
            {
                if (_disposed || !_sessions.ContainsValue(s) || !ReferenceEquals(s.Theme, theme)) return;
                o = (s.Config.RenderOptions ?? new FrameRenderOptions()) with { DrawVideoStill = true };
                s.Config = s.Config with { RenderOptions = o };
            }
            IFrameSource source = BuildSource(id, s.Controller, theme, o);
            lock (_gate)
            {
                if (!ReferenceEquals(s.Theme, theme) || s.Config.RenderOptions != o) return; // a newer change brings its own source
                int rotation = s.Config.RotationDegrees;
                Post(id, s, () =>
                {
                    s.Controller.SetThemeHasVideo(theme.Elements.Any(e => e is OpenVideoElement && e.Visible));
                    s.Controller.ApplyTheme(source, rotation);
                    s.Controller.RequestFullFrame();
                });
            }
            Pump(s.Lane);
        }

        void VideoFailed(string msg)
        {
            WarnLimited(id, msg + " " + RedId(id));
            Post(id, s, () => { if (gen == Volatile.Read(ref s.VideoGen)) s.VideoTheme = null; });
            Pump(s.Lane);
        }
    }

    // T963: the op-125 flip byte turns only the video (true 180 turn), so it follows the rotation, not the saved flip.
    // Saved sleep delay (minutes) goes out in the same config save; wire field is 1 byte, so clamp to 0..255.
    private static void PrepareVideo(IDeviceVideoStartLink start, Session s) =>
        start.PrepareVideoStart(s.Config.RotationDegrees == 180 ? 1 : 0, Math.Clamp(s.Config.SleepDelayMin, 0, 255));

    // T963: live turn of the theme video = op 125 alone (no stop, no replay). Called on the lane; runs off the caller's
    // thread, behind any running video chain, and does not supersede it (VideoGen unchanged).
    private void SendVideoTurnAsync(string id, Session s)
    {
        IDeviceVideoStartLink? start = LinkSeams.Find<IDeviceVideoStartLink>(s.Link);
        if (start is null || s.Theme?.Elements.Any(e => e is OpenVideoElement && e.Visible) != true) return;
        CancellationToken ct = s.VideoCts.Token;
        s.VideoTask = s.VideoTask.ContinueWith(_ =>
        {
            if (ct.IsCancellationRequested) return;
            try { PrepareVideo(start, s); }
            catch (Exception e) { WarnLimited(id, "video turn failed: " + e.GetType().Name + " " + RedId(id)); }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    // Replaces the theme of a connected device's session; next frames come from the new theme.
    public void SetActiveTheme(string deviceId, OpenThemeDocument theme)
    {
        Session? s;
        FrameRenderOptions resetOpts;
        Work work;
        lock (_gate)
        {
            _configChanges++;
            if (_disposed || !_sessions.TryGetValue(deviceId, out s)) return;
            s.Theme = theme;
            resetOpts = (s.Config.RenderOptions ?? new FrameRenderOptions()) with { DrawVideoStill = false };
            s.Config = s.Config with { RenderOptions = resetOpts };
        }
        IFrameSource source = BuildSource(deviceId, s.Controller, theme, resetOpts);
        lock (_gate)
        {
            if (_disposed || !_sessions.ContainsValue(s) || !ReferenceEquals(s.Theme, theme)) return;
            bool current = s.Config.RenderOptions == resetOpts; // a newer option change brings its own source
            int rotation = s.Config.RotationDegrees;
            int p = ResolvePeriodMs(theme, s.Link);
            work = Post(deviceId, s, () =>
            {
                if (current)
                {
                    s.Controller.SetThemeHasVideo(theme.Elements.Any(e => e is OpenVideoElement && e.Visible));
                    s.Controller.ApplyTheme(source, rotation);
                    StartThemeVideoAsync(deviceId, s, theme);
                }
                s.Controller.SetRefreshMs(p);
            });
            if (p != s.PeriodMs)
            {
                s.Timer?.Dispose();
                s.PeriodMs = p;
                s.Timer = _scheduler.Every(TimeSpan.FromMilliseconds(p), () => TickSession(s));
            }
            PushDemand();
        }
        Pump(s.Lane, work);
    }

    // Stops every session and its timer.
    public void Dispose()
    {
        _runtime.DevicesChanged -= OnDevicesChanged;
        lock (_gate)
        {
            _disposed = true;
            foreach (string id in new List<string>(_sessions.Keys)) Drop(id);
            PushDemand();
        }
    }
}
