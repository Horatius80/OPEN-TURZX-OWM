// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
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
    private sealed class Session
    {
        public Session(IDeviceLink link, FramePipelineController controller, DeviceSessionConfig config)
        { Link = link; Controller = controller; Config = config; }
        public IDeviceLink Link { get; }
        public FramePipelineController Controller { get; }
        public DeviceSessionConfig Config { get; set; }
        public OpenThemeDocument? Theme { get; set; }
        public IDisposable? Timer { get; set; }
        public int PeriodMs { get; set; }
        public int Flip;
        public long FramesSent;
        public long StartedAtMs;
        public volatile bool LiveFrameSent;
        public volatile bool StartupStopDone = true;
        public long LastCounterLogMs;
        // T100 device video start: one in-flight chain per session, newest generation wins.
        public int VideoGen;
        public Task VideoTask = Task.CompletedTask;
        public OpenThemeDocument? VideoTheme;
        public bool StopSent;
        public volatile bool Uploading; // T925: the transport holds the port; ticks must not wait for it under _gate.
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
        public string? PanelName => (_inner as IDeviceIdentity)?.PanelName;
        public string? RomVersion => (_inner as IDeviceIdentity)?.RomVersion;
        public DeviceTransportKind Kind => _inner.Kind;
        public int MinPeriodMs => _inner.MinPeriodMs;
        // First Open after session start is a no-op (link already open); a reopen after Close is real.
        public bool Open()
        {
            if (_alreadyOpen) { _alreadyOpen = false; return true; }
            bool ok = _inner.Open();
            if (ok) _onReopened?.Invoke();
            return ok;
        }
        // T149: the device asked for a resend (S01:572): its video state is stale, replay the start like a reopen.
        public DevicePollResult? PollDeviceStatus()
        {
            DevicePollResult? pr = LinkSeams.Find<IDeviceStatusPollLink>(_inner)?.PollDeviceStatus();
            if (pr?.NeedResend == true) _onResync?.Invoke();
            return pr;
        }
        public void Close() { _alreadyOpen = false; _inner.Close(); }
        public bool SetBrightness(int percent) => _inner.SetBrightness(percent);
        public bool SetRotation(int degrees) => _inner.SetRotation(degrees);
        public bool PowerOff() => _inner.PowerOff();
        public bool Wake() => _inner.Wake();
        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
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
    private readonly object _gate = new();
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

    // S02 4.2 P5: PC suspend/resume (brightness 0 / restore + FULL frame). Lock/unlock: nothing.
    public void SystemSuspend() { lock (_gate) foreach (Session s in _sessions.Values) s.Controller.OnSystemSuspend(); }
    public void SystemResume() { lock (_gate) foreach (Session s in _sessions.Values) s.Controller.OnSystemResume(); }

    private void OnDevicesChanged() => Reconcile();

    // Per-device run/stop. false: end the session (link stays open); the id stays stopped across Reconcile.
    // true: clear the stop and report whether a session exists afterwards. Disposed: false.
    public bool SetRunState(string deviceId, bool running)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (!running)
            {
                _stopped.Add(deviceId);
                if (_sessions.TryGetValue(deviceId, out Session? s))
                {
                    if (s.VideoTask.IsCompleted) _runtime.StopDeviceVideo(deviceId);
                    else
                    {
                        // T865: a running video chain may still send play: cancel it first, stop once it has ended.
                        Drop(deviceId);
                        s.VideoTask.ContinueWith(_ =>
                        {
                            lock (_gate) if (!_disposed && _stopped.Contains(deviceId)) _runtime.StopDeviceVideo(deviceId);
                        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    }
                    StopSerialVideo(deviceId, s);
                }
                Drop(deviceId);
                PushDemand();
                return true;
            }
            _stopped.Remove(deviceId);
        }
        Reconcile(); // outside _gate: it reads the runtime device list before locking
        lock (_gate) return _sessions.ContainsKey(deviceId);
    }

    // T966: StopDeviceVideo covers WCH only; other links stop a running theme video here, after the video chain ended.
    // Called under _gate.
    private void StopSerialVideo(string id, Session s)
    {
        IDeviceFileLink? file = LinkSeams.Find<IDeviceFileLink>(s.Link);
        if (file is null || s.Link.Kind == DeviceTransportKind.Wch || s.VideoTheme is null) return;
        _videoStops[id] = s.VideoTask.ContinueWith(async _ =>
        {
            lock (_gate) if (_disposed) return;
            try
            {
                if (!await file.StopAsync(CancellationToken.None).ConfigureAwait(false)) WarnLimited(id, "video stop failed " + RedId(id));
            }
            catch (Exception e) { WarnLimited(id, "video stop failed: " + e.GetType().Name + " " + RedId(id)); }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    private void Reconcile()
    {
        IReadOnlyList<DeviceRuntimeEntry> devices = _runtime.Devices;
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
                DeviceSessionConfig? cfg = _config(d.Id);
                if (cfg is null) continue;
                StartSession(d.Id, link, cfg);
            }
            foreach (string id in new List<string>(_sessions.Keys))
                if (!connected.Contains(id)) Drop(id);
            PushDemand();
        }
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
        private readonly Action<string> _warn;
        private readonly int _w, _h;
        private Bgra32Image? _last;
        public GuardedSource(IFrameSource inner, Action<string> warn, int w, int h) { _inner = inner; _warn = warn; _w = w; _h = h; }
        public Bgra32Image RenderNext()
        {
            try { return _last = _inner.RenderNext(); }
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
        private readonly IFrameSource _inner;
        private readonly Func<bool> _isReady;
        private readonly Func<Bgra32Image> _makeLoading;
        private readonly ITimeSource _clock;
        private readonly long _startedAt;
        private readonly Action _onLive;
        private Bgra32Image? _loading;
        private bool _released;

        public LoadingGateSource(IFrameSource inner, Func<bool> isReady, Func<Bgra32Image> makeLoading, ITimeSource clock, long startedAt, Action onLive)
        {
            _inner = inner;
            _isReady = isReady;
            _makeLoading = makeLoading;
            _clock = clock;
            _startedAt = startedAt;
            _onLive = onLive;
        }

        public Bgra32Image RenderNext()
        {
            if (!_released)
            {
                if (!_isReady() && _clock.MonotonicMs - _startedAt < MaxWaitMs)
                    return _loading ??= _makeLoading();
                _released = true;
            }
            Bgra32Image img = _inner.RenderNext();
            _onLive();
            return img;
        }
    }

    // T101: one place for every theme (re)build: video flag -> controller, inner source overlay mode, guard wrap.
    private IFrameSource BuildSource(string id, FramePipelineController controller, OpenThemeDocument theme, FrameRenderOptions options, Session? loadingSession = null)
    {
        controller.SetThemeHasVideo(theme.Elements.Any(e => e is OpenVideoElement && e.Visible));
        IFrameSource inner = _sourceFactory(theme, options);
        if (inner is ThemeFrameSource tfs) tfs.OverlayMode = () => controller.ThemeHasVideo;
        IFrameSource wrapped = WrapSource(id, inner, theme);
        if (loadingSession is not null && _isTelemetryReady is not null && _loadingFrameFactory is not null)
        {
            return new LoadingGateSource(wrapped, () => loadingSession.StartupStopDone && _isTelemetryReady(), () => _loadingFrameFactory(theme), _clock, loadingSession.StartedAtMs, () => loadingSession.LiveFrameSent = true);
        }
        return wrapped;
    }

    private IFrameSource WrapSource(string id, IFrameSource inner, OpenThemeDocument theme) =>
        new GuardedSource(inner, m => WarnLimited(id, m + " " + RedId(id)), Math.Max(1, theme.Canvas?.Width ?? 1), Math.Max(1, theme.Canvas?.Height ?? 1));

    // T925: live brightness/rotation are stored in the session so reconnect and later theme (re)applies keep them.
    public bool SetBrightness(string deviceId, int percent)
    {
        lock (_gate)
        {
            if (_disposed || !_sessions.TryGetValue(deviceId, out Session? s)) return false;
            s.Config = s.Config with { Brightness = percent };
            s.Controller.SetBrightness(percent);
            return true;
        }
    }

    public bool SetRotation(string deviceId, int degrees)
    {
        lock (_gate)
        {
            if (_disposed || !_sessions.TryGetValue(deviceId, out Session? s)) return false;
            bool turned = (s.Config.RotationDegrees == 180) != (degrees == 180);
            s.Config = s.Config with { RotationDegrees = degrees };
            s.Controller.SetRotation(degrees);
            if (turned) SendVideoTurnAsync(deviceId, s);
            return true;
        }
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
            if (_disposed || !_sessions.TryGetValue(deviceId, out Session? s)) return;
            s.Flip = flip & 3;
        }
    }

    // Global display refresh cadence (1000 ms = 1 FPS, 250 ms = 4 FPS); clamped per device to link.MinPeriodMs.
    public void ApplyGlobalRefreshMs(int refreshMs)
    {
        int clamped = Math.Max(250, refreshMs);
        lock (_gate)
        {
            _globalRefreshMs = clamped;
            if (_disposed) return;
            foreach (Session s in _sessions.Values)
            {
                int p = Math.Max(clamped, s.Link.MinPeriodMs);
                s.Controller.SetRefreshMs(p);
                if (p != s.PeriodMs)
                {
                    s.Timer?.Dispose();
                    s.PeriodMs = p;
                    s.Timer = _scheduler.Every(TimeSpan.FromMilliseconds(p), () => TickSession(s));
                }
            }
        }
    }

    private int ResolvePeriodMs(OpenThemeDocument? theme, IDeviceLink link) =>
        _globalRefreshMs is int g ? Math.Max(g, link.MinPeriodMs) : SessionPacing.IntervalMs(theme, link);

    // S08 SCOPE3: global units change reaches running sessions; new source from the next frame, no reconnect, no link op.
    public void ApplyGlobalUnits(bool imperial)
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (KeyValuePair<string, Session> kv in _sessions)
            {
                Session s = kv.Value;
                FrameRenderOptions o = (s.Config.RenderOptions ?? new FrameRenderOptions()) with { Fahrenheit = imperial };
                s.Config = s.Config with { RenderOptions = o };
                if (s.Theme is { } theme)
                {
                    s.Controller.ApplyTheme(BuildSource(kv.Key, s.Controller, theme, o), s.Config.RotationDegrees);
                    StartThemeVideoAsync(kv.Key, s, theme);
                }
            }
        }
    }

    // S08 RO1/RO8: per-device display options reach the running session; new source from the next frame, no reconnect, no link op.
    public void ApplyDisplayOptions(string deviceId, bool? hideData, bool? burnPrevent = null)
    {
        lock (_gate)
        {
            if (_disposed || !_sessions.TryGetValue(deviceId, out Session? s)) return;
            FrameRenderOptions o = (s.Config.RenderOptions ?? new FrameRenderOptions()) with { };
            if (hideData is bool h) o = o with { HideData = h };
            if (burnPrevent is bool b) o = o with { BurnPrevent = b };
            s.Config = s.Config with { RenderOptions = o };
            if (burnPrevent is bool bp) s.Controller.SetBurnPrevent(bp);
            if (s.Theme is { } theme)
            {
                s.Controller.ApplyTheme(BuildSource(deviceId, s.Controller, theme, o), s.Config.RotationDegrees);
                StartThemeVideoAsync(deviceId, s, theme);
            }
        }
    }

    private static string RedId(string id)
    {
        int i = id.IndexOf(':');
        return i < 0 ? OpenTurzx.Core.Logging.Redactor.Serial(id) : id.Substring(0, i + 1) + OpenTurzx.Core.Logging.Redactor.Serial(id.Substring(i + 1));
    }

    private void StartSession(string id, IDeviceLink link, DeviceSessionConfig cfg)
    {
        try
        {
            if (ThemeOverride?.Invoke(id) is { } held) cfg = cfg with { Theme = held };
        }
        catch (Exception ex) { WarnLimited(id, "theme override failed: " + ex.GetType().Name); }
        string rid = RedId(id);
        Session? sess = null;
        // T118: a real reopen may lose the device video (S01:616): replay the video start / Stop for the session theme.
        Action replayVideo = () =>
        {
            lock (_gate)
            {
                if (sess is not { } cur) return;
                cur.VideoTheme = null;
                cur.StopSent = false;
                if (cur.Theme is { } t) StartThemeVideoAsync(id, cur, t);
            }
        };
        var counting = new CountingLink(link, m => Log(Info, m + " " + rid), m => WarnLimited(id, m + " " + rid), replayVideo, replayVideo);
        int initialPeriod = ResolvePeriodMs(cfg.Theme, link);
        var controller = new FramePipelineController(_clock, _localTime, counting, cfg.Settings,
            pacing: new FramePacingOptions(RefreshMs: initialPeriod),
            tickLog: m => Log(OpenTurzx.Core.Logging.LogLevel.Debug, m + " " + rid));
        var s = new Session(link, controller, cfg) { Theme = cfg.Theme, Flip = cfg.Flip & 3, StartedAtMs = _clock.MonotonicMs, LastCounterLogMs = _clock.MonotonicMs };
        if (_videoStops.TryGetValue(id, out Task? pendingStop)) s.VideoTask = pendingStop;
        sess = s;
        counting.Owner = s;
        controller.SetBurnPrevent((cfg.RenderOptions ?? new FrameRenderOptions()).BurnPrevent);
        Log(Info, $"session start {rid} theme={cfg.Theme?.Name ?? "none"}");
        _sessions[id] = s;
        if (cfg.Schedule is { Count: > 0 }) controller.SetSchedule(cfg.Schedule);
        controller.Start(cfg.Theme is null ? null : BuildSource(id, controller, cfg.Theme, cfg.RenderOptions ?? new FrameRenderOptions(), loadingSession: s), cfg.RotationDegrees);
        if (cfg.Theme is { } startTheme) StartThemeVideoAsync(id, s, startTheme);
        if (cfg.Brightness != 100) controller.SetBrightness(cfg.Brightness);
        s.PeriodMs = initialPeriod;
        s.Timer = _scheduler.Every(TimeSpan.FromMilliseconds(s.PeriodMs), () => TickSession(s));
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
        if (s.Uploading) return;
        lock (_gate)
        {
            if (_disposed || s.Timer is null || !_sessions.ContainsValue(s)) return;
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
    }

    private void Drop(string id)
    {
        if (!_sessions.Remove(id, out Session? s)) return;
        s.Timer?.Dispose();
        s.Timer = null;
        s.VideoCts.Cancel();
    }

    // T100 (S01 5.4/5.5/5.9): start the theme video on the device after the frame pipeline runs; non-video theme stops it.
    // Called under _gate; the work runs on the thread pool, one chain per session, the newest call wins. Failures only warn.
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
                    DeviceFileOutcome uploaded;
                    s.Uploading = true;
                    try { uploaded = await file.UploadAsync(path, c.Data, ct).ConfigureAwait(false); }
                    finally { s.Uploading = false; }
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
            lock (_gate) { if (!_disposed && _sessions.ContainsValue(s) && gen == Volatile.Read(ref s.VideoGen)) s.Controller.RequestFullFrame(); }
        }

        void EnableStillFallback()
        {
            if (!theme.Elements.Any(e => e is OpenVideoElement v && e.Visible && !string.IsNullOrEmpty(v.Still) && theme.Assets.ContainsKey(v.Still!)))
                return;
            lock (_gate)
            {
                if (_disposed || !_sessions.ContainsValue(s) || !ReferenceEquals(s.Theme, theme)) return;
                FrameRenderOptions o = (s.Config.RenderOptions ?? new FrameRenderOptions()) with { DrawVideoStill = true };
                s.Config = s.Config with { RenderOptions = o };
                s.Controller.ApplyTheme(BuildSource(id, s.Controller, theme, o), s.Config.RotationDegrees);
                s.Controller.RequestFullFrame();
            }
        }

        void VideoFailed(string msg)
        {
            WarnLimited(id, msg + " " + RedId(id));
            if (gen == Volatile.Read(ref s.VideoGen)) s.VideoTheme = null;
        }
    }

    // T963: the op-125 flip byte turns only the video (true 180 turn), so it follows the rotation, not the saved flip.
    // Saved sleep delay (minutes) goes out in the same config save; wire field is 1 byte, so clamp to 0..255.
    private static void PrepareVideo(IDeviceVideoStartLink start, Session s) =>
        start.PrepareVideoStart(s.Config.RotationDegrees == 180 ? 1 : 0, Math.Clamp(s.Config.SleepDelayMin, 0, 255));

    // T963: live turn of the theme video = op 125 alone (no stop, no replay). Called under _gate; runs off the caller's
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
        lock (_gate)
        {
            if (_disposed || !_sessions.TryGetValue(deviceId, out Session? s)) return;
            s.Theme = theme;
            FrameRenderOptions resetOpts = (s.Config.RenderOptions ?? new FrameRenderOptions()) with { DrawVideoStill = false };
            s.Config = s.Config with { RenderOptions = resetOpts };
            s.Controller.ApplyTheme(BuildSource(deviceId, s.Controller, theme, resetOpts), s.Config.RotationDegrees);
            StartThemeVideoAsync(deviceId, s, theme);
            int p = ResolvePeriodMs(theme, s.Link);
            s.Controller.SetRefreshMs(p);
            if (p != s.PeriodMs)
            {
                s.Timer?.Dispose();
                s.PeriodMs = p;
                s.Timer = _scheduler.Every(TimeSpan.FromMilliseconds(p), () => TickSession(s));
            }
            PushDemand();
        }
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
