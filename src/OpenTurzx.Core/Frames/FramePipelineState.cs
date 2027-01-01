// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Text.Json;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.Core.Frames;

// S02 sec 3.5, 3.6, 4, 4.1: connection, state, schedule, start/offline modes over FramePipeline.

public enum PipelineState { Active, Dimmed, Off, Disconnected }

public enum DeviceTransportKind { Wch, Serial, Dev207, Hid }

public enum RotationMode { Device, Host }

public sealed record FrameDeviceSettings(
    int StartMode = 0,
    int OfflineMode = 0,
    bool SleepMode = false,
    RotationMode RotationMode = RotationMode.Device,
    bool RealPowerOff = false,
    // S08 4.5 SCOPE (COMPILE-ONLY stub): per-device render options; defaults per spec (offlineClock, burnPrevent true).
    bool HideData = false, bool OfflineClock = true, bool BurnPrevent = true, bool? Fahrenheit = null);

// Schedule window (S02 sec 4). Off = true means action off; false would be dim (not stubbed yet).
public sealed record ScheduleWindow(TimeSpan From, TimeSpan To, bool Off, int? DimPercent = null);

// Device seam (real impl: transport writer; test fake: failure injection + command log).
public interface IDeviceLink
{
    DeviceTransportKind Kind { get; }
    int MinPeriodMs { get; }
    bool Open();
    void Close();
    bool SetBrightness(int percent);
    bool SetRotation(int degrees);
    bool PowerOff();
    bool Wake();
    bool Send(FrameDecisionKind kind, byte[] payload);
}

// A link decorator exposing the link it wraps, so optional seams are discovered through the wrapper
// (only present when the innermost link really implements them).
public interface ILinkWrapper
{
    IDeviceLink Inner { get; }
}

public static class LinkSeams
{
    public static T? Find<T>(IDeviceLink link) where T : class
    {
        for (IDeviceLink? l = link; l != null; l = (l as ILinkWrapper)?.Inner)
            if (l is T t) return t;
        return null;
    }
}

// Optional: links with a save-config / shut-screen exit sequence (serial panels, S02 4.2).
public interface IExitSequenceLink
{
    bool SaveConfigForExit();
    bool ShutScreen();
}

// Optional: device maintenance ops of the S20 sub-page (S01 5.2: reboot op 132, persistent config op 125).
public interface IDeviceMaintenanceLink
{
    bool Reboot();
    bool SaveConfig(int brightness, int startMode, int imageFlip, int sleepDelay);
}

// Optional: links answering the op 207 status poll before a delta tick (S01 2.6a). null = no reply / not polled.
public interface IDeviceStatusPollLink
{
    DevicePollResult? PollDeviceStatus();
}

public sealed record DevicePollResult(bool NeedResend, int RenderCount);

// Video clock seam (S02 sec 3.6): latest decoded video frame id.
public interface IVideoFrameSource
{
    int LatestFrameId { get; }
}

// Video-theme full frame seam (S01 2.6b): op 202 BGRA frame then op 208 overlay records built from the same frame.
public interface IVideoOverlayLink
{
    bool SendFullFrame(Bgra32Image frame);
}

public static class FrameDeviceSettingsLoader
{
    // devices.json: {"devices":[{id,...}]}, {"devices":{id:{...}}}, a root array, or a root map keyed by id.
    // Out-of-range startMode/offlineMode load as 0 (S02 sec 4.1).
    public static IReadOnlyDictionary<string, FrameDeviceSettings> FromJson(string json)
    {
        var map = new Dictionary<string, FrameDeviceSettings>();
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("devices", out JsonElement d)) root = d;
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement e in root.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("id", out JsonElement id) && id.ValueKind == JsonValueKind.String)
                    map[id.GetString()!] = Parse(e);
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty p in root.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object) map[p.Name] = Parse(p.Value);
        }
        return map;
    }

    private static FrameDeviceSettings Parse(JsonElement e)
    {
        bool sleep = e.TryGetProperty("sleepMode", out JsonElement s) && s.ValueKind == JsonValueKind.True;
        RotationMode rm = e.TryGetProperty("rotationMode", out JsonElement r) && r.ValueKind == JsonValueKind.String
            && string.Equals(r.GetString(), "host", StringComparison.OrdinalIgnoreCase) ? RotationMode.Host : RotationMode.Device;
        bool real = e.TryGetProperty("realPowerOff", out JsonElement rp) && rp.ValueKind == JsonValueKind.True;
        return new FrameDeviceSettings(Mode(e, "startMode"), Mode(e, "offlineMode"), sleep, rm, real);
    }

    private static int Mode(JsonElement e, string name)
        => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt32(out int n) && n >= 0 && n <= 2 ? n : 0;
}

// Controller over FramePipeline: connection (3.5), state (4), schedule (4), startMode/offlineMode (4.1).
// Brightness is a percent here; wire conversion belongs to the link (S01).
public sealed class FramePipelineController
{
    private static readonly long[] Backoff = { 1000, 2000, 5000 };
    private const long BrightnessCoalesceMs = 200;
    private const long ScheduleEvalMs = 1000;

    private readonly ITimeSource _clock;
    private readonly Func<TimeSpan> _localTime;
    private readonly IDeviceLink _link;
    private readonly FrameDeviceSettings _settings;
    private readonly (int W, int H) _blackSize;
    private readonly FramePipeline _pipeline;
    private readonly ControllerSource _source;
    private readonly List<long> _backoffDelays = new();
    private readonly List<int> _videoIds = new();
    private const int HistoryCap = 64; // the two histories keep the first entries only
    private ScheduleWindow[] _schedule = Array.Empty<ScheduleWindow>();
    private IVideoFrameSource? _video;
    private int _brightness = 100;
    private int _rotation;
    private int? _pendingBrightness;
    private long _brightnessDeadline;
    private long _retryAt;
    private int _backoffIdx;
    private long _lastScheduleEval = -ScheduleEvalMs;
    private bool _scheduleOff;
    private int? _scheduleDim;
    private bool _sendFailed;
    private bool _started;
    private bool _exited;
    private bool _suspended;
    private bool _burnPrevent;
    private long _burnStartMs;
    private int _burnStep;
    private Bgra32Image?[] _burnImgs = new Bgra32Image?[2]; // double buffer: the pipeline keeps the previous frame
    private int _burnFlip;

    // blackCanvasSize comes from the device profile (S02 sec 1); default 960x320 when no profile is known.
    public FramePipelineController(ITimeSource clock, Func<TimeSpan> localTimeOfDay, IDeviceLink link,
        FrameDeviceSettings settings, FramePacingOptions? pacing = null, (int W, int H)? blackCanvasSize = null, Action<string>? tickLog = null)
    {
        _clock = clock;
        _localTime = localTimeOfDay;
        _link = link;
        _settings = settings;
        _blackSize = blackCanvasSize ?? (960, 320);
        _source = new ControllerSource(this);
        FramePacingOptions o = pacing ?? new FramePacingOptions();
        if (link.Kind != DeviceTransportKind.Serial) o = o with { FullOnly = true };
        o = o with { RawPixels = ComputeRawPixels(link) };
        _pipeline = new FramePipeline(clock, new LinkTransport(this), _source, o) { TickLog = tickLog };
        if (LinkSeams.Find<IDeviceStatusPollLink>(link) is { } pl) _pipeline.PollDeviceStatus = pl.PollDeviceStatus;
    }

    public PipelineState State { get; private set; } = PipelineState.Disconnected;
    public IReadOnlyList<long> BackoffDelaysMs => _backoffDelays;
    public IReadOnlyList<int> VideoFrameIdsPerTick => _videoIds;
    public int TickCount => _pipeline.TickCount;
    public bool OverlayVideoActive => _pipeline.OverlayVideo && LinkSeams.Find<IVideoOverlayLink>(_link) is not null;

    // S08 RO8/RO9: orbit shift for 6.8 in panels; step = elapsed since Start / 3 min.
    public void SetBurnPrevent(bool on) => _burnPrevent = on;

    // Live theme switch pacing update (propagates theme refreshMs into FramePipeline).
    public void SetRefreshMs(int refreshMs) => _pipeline.SetRefreshMs(refreshMs);

    public void Start(IFrameSource? activeTheme, int rotationDegrees)
    {
        _burnStartMs = _clock.MonotonicMs;
        _burnStep = 0;
        _rotation = rotationDegrees;
        _source.Theme = _settings.StartMode == 1 ? null : activeTheme;
        _started = true;
        _exited = false;
        if (!Reconnect(sendFrame: false))
        {
            EnterDisconnected();
            return;
        }
        if (_settings.StartMode == 2) EnterOff();
        else Activate();
    }

    // T096 S2: set by the theme loader; the flag reaches the pipeline only for non-wide-gate panels.
    public void SetThemeHasVideo(bool hasVideo)
    {
        _themeHasVideo = hasVideo;
        _pipeline.OverlayVideo = hasVideo && !IsWideGate(_link);
    }

    private bool _themeHasVideo;

    public bool ThemeHasVideo => _themeHasVideo;

    private static bool IsWideGate(IDeviceLink link)
    {
        if (link is not IDeviceIdentity id || string.IsNullOrEmpty(id.PanelName)) return false;
        return SerialPanelTable.ByName(id.PanelName)?.WideGate == true;
    }

    public void ApplyTheme(IFrameSource theme, int rotationDegrees)
    {
        _pipeline.OverlayVideo = _themeHasVideo && !IsWideGate(_link);
        _source.Theme = theme;
        bool rotChanged = rotationDegrees != _rotation;
        _rotation = rotationDegrees;
        if (State == PipelineState.Off && !_scheduleOff) TurnOn();
        if (State != PipelineState.Active) return;
        if (rotChanged)
        {
            _rotationPending = false;
            if (_settings.RotationMode == RotationMode.Device) _link.SetRotation(_rotation);
        }
        _pipeline.Connect();
    }

    // T160: next tick sends a full frame (no-op unless Active).
    public void RequestFullFrame()
    {
        if (State == PipelineState.Active) _pipeline.Connect();
    }

    public void Tick()
    {
        if (!_started || _exited || _suspended) return;
        long now = _clock.MonotonicMs;
        EvaluateSchedule(now);
        if (State == PipelineState.Disconnected)
        {
            if (now >= _retryAt) TryReconnect();
            return;
        }
        if (_pendingBrightness is int b && now >= _brightnessDeadline)
        {
            _pendingBrightness = null;
            _brightness = b;
            if (State == PipelineState.Active) _link.SetBrightness(_brightness);
        }
        if (State != PipelineState.Active) return;
        if (_rotationPending)
        {
            _rotationPending = false;
            if (_settings.RotationMode == RotationMode.Device) _link.SetRotation(_rotation);
            _pipeline.Connect();
        }
        RunPipelineTick();
    }

    public void SetBrightness(int percent)
    {
        // Inside a schedule window nothing is sent; the stored value is applied when the window ends.
        if (!_started || State != PipelineState.Active || _scheduleOff || _scheduleDim is not null)
        {
            _brightness = percent;
            return;
        }
        if (_pendingBrightness is null) _brightnessDeadline = _clock.MonotonicMs + BrightnessCoalesceMs;
        _pendingBrightness = percent;
    }

    // Never calls the link on the caller thread: Tick() sends it while Active (kept pending otherwise).
    public void SetRotation(int degrees)
    {
        if (degrees == _rotation) return;
        _rotation = degrees;
        _rotationPending = true;
    }

    private bool _rotationPending;

    public void SetSchedule(IEnumerable<ScheduleWindow> windows) => _schedule = new List<ScheduleWindow>(windows).ToArray();

    public void SetVideo(IVideoFrameSource video) => _video = video;

    public void TurnOff()
    {
        if (!_started || State != PipelineState.Active) return;
        EnterOff();
    }

    public void TurnOn()
    {
        if (!_started || State != PipelineState.Off) return;
        if (_link.Kind != DeviceTransportKind.Wch) _link.Wake();
        _link.SetBrightness(EffectiveBrightness);
        Activate();
    }

    // S02 4.2 P5: suspend = brightness 0 only, no frames; resume = stored brightness, then FULL frame.
    public void OnSystemSuspend()
    {
        if (!_started || _exited || _suspended || State != PipelineState.Active) return;
        _suspended = true;
        _pendingBrightness = null;
        _link.SetBrightness(0);
    }

    public void OnSystemResume()
    {
        if (!_suspended) return;
        _suspended = false;
        if (_exited || State != PipelineState.Active) return;
        // Ticks are skipped while suspended: refresh the dim level silently (off edge is handled by the next tick).
        if (_schedule.Length > 0) _scheduleDim = ComputeSchedule(out _);
        _link.SetBrightness(EffectiveBrightness);
        _pipeline.Connect();
    }

    public void Exit(bool turnOffScreen = false)
    {
        if (!_started || _exited) return;
        _exited = true;
        if (State == PipelineState.Disconnected) return;
        if (turnOffScreen)
        {
            var seq = LinkSeams.Find<IExitSequenceLink>(_link);
            seq?.SaveConfigForExit();
            if (_link.Kind != DeviceTransportKind.Serial) _link.SetBrightness(0);
            if (_link.Kind != DeviceTransportKind.Wch && !_settings.SleepMode) _link.PowerOff();
            seq?.ShutScreen();
        }
        else if (_settings.OfflineMode == 2)
        {
            _link.Send(FrameDecisionKind.Full, new DeltaEncoder().Encode(null, Black()).Bytes);
        }
    }

    private Bgra32Image Black() => new(_blackSize.W, _blackSize.H, new uint[_blackSize.W * _blackSize.H]);

    private void Activate()
    {
        State = PipelineState.Active;
        _pipeline.Connect();
    }

    private void EnterOff()
    {
        State = PipelineState.Off;
        _pendingBrightness = null;
        _link.SetBrightness(0);
        if (_link.Kind != DeviceTransportKind.Wch && _settings.RealPowerOff) _link.PowerOff();
    }

    private void EnterDisconnected()
    {
        State = PipelineState.Disconnected;
        long delay = Backoff[Math.Min(_backoffIdx, Backoff.Length - 1)];
        _backoffIdx++;
        if (_backoffDelays.Count < HistoryCap) _backoffDelays.Add(delay);
        _retryAt = _clock.MonotonicMs + delay;
    }

    // open -> brightness -> rotation, optionally followed by the FULL frame (S02 3.5). Delta state is cleared.
    // S01 2.6 / A4: wide-gate panel with ROM >= 1.89 uses raw 4-byte BGRA delta pixels.
    private static bool ComputeRawPixels(IDeviceLink link)
    {
        if (link is not IDeviceIdentity id || string.IsNullOrEmpty(id.PanelName)) return false;
        PanelProfile? row = SerialPanelTable.ByName(id.PanelName);
        if (row is null || !double.TryParse(id.RomVersion, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double rom)) return false;
        return SerialHandshakeRules.UseRawDeltaPixels(row.WideGate, rom);
    }

    private bool Reconnect(bool sendFrame)
    {
        if (!_link.Open()) return false;
        _pipeline.SetRawPixels(ComputeRawPixels(_link));
        _pipeline.OverlayVideo = _themeHasVideo && !IsWideGate(_link);
        _link.SetBrightness(EffectiveBrightness);
        _link.SetRotation(_settings.RotationMode == RotationMode.Host ? 0 : _rotation);
        _rotationPending = false;
        if (!sendFrame) return true;
        _sendFailed = false;
        _pipeline.Connect();
        _pipeline.Tick();
        return !_sendFailed;
    }

    private void TryReconnect()
    {
        if (Reconnect(sendFrame: true))
        {
            // R1-A4: Reconnect sent the effective brightness (0 in an off window); EvaluateSchedule restores it at window end.
            State = PipelineState.Active;
            _backoffIdx = 0;
            return;
        }
        _link.Close();
        EnterDisconnected();
    }

    private void RunPipelineTick()
    {
        _sendFailed = false;
        int before = _pipeline.TickCount;
        _pipeline.Tick();
        if (_pipeline.TickCount != before && _videoIds.Count < HistoryCap) _videoIds.Add(_video?.LatestFrameId ?? 0);
        if (!_sendFailed) return;
        // Write failure: close, reopen, resend once; a second failure -> Disconnected.
        _link.Close();
        if (Reconnect(sendFrame: true)) return;
        _link.Close();
        EnterDisconnected();
    }

    private void EvaluateSchedule(long now)
    {
        if (_schedule.Length == 0 || now - _lastScheduleEval < ScheduleEvalMs) return;
        _lastScheduleEval = now;
        int? dim = ComputeSchedule(out bool active);
        if (dim != _scheduleDim)
        {
            _scheduleDim = dim;
            // Edge: one brightness op only while Active (Off/Disconnected apply effective brightness on wake/reconnect).
            if (State == PipelineState.Active)
            {
                _pendingBrightness = null;
                _link.SetBrightness(dim ?? _brightness);
            }
        }
        if (active == _scheduleOff) return;
        bool wasOff = _scheduleOff;
        _scheduleOff = active;
        if (State == PipelineState.Disconnected) return;
        if (active) { if (State == PipelineState.Active) EnterOff(); }
        else if (State == PipelineState.Off) TurnOn();
        // R1-A4: off window ended while reconnecting (Active + brightness 0) - send stored brightness once.
        else if (wasOff && State == PipelineState.Active)
        {
            _pendingBrightness = null;
            _link.SetBrightness(EffectiveBrightness);
        }
    }

    // Brightness to send on TurnOn/resume/reconnect: off window -> 0, dim window -> dim %, else manual.
    private int EffectiveBrightness => _scheduleOff ? 0 : _scheduleDim ?? _brightness;

    private int? ComputeSchedule(out bool active)
    {
        TimeSpan t = _localTime();
        active = false;
        int? dim = null;
        foreach (ScheduleWindow w in _schedule)
        {
            bool inside = w.From <= w.To ? t >= w.From && t < w.To : t >= w.From || t < w.To;
            if (!inside) continue;
            if (w.Off) active = true;
            else if (w.DimPercent is int d) dim = d;
        }
        if (active) dim = null; // off wins over dim
        return dim;
    }

    private Bgra32Image BurnShifted(Bgra32Image img, string panel)
    {
        if (!_burnPrevent || panel != "68inch") return img;
        int step = (int)((_clock.MonotonicMs - _burnStartMs) / (BurnShift.StepMinutes * 60000L));
        if (step != _burnStep)
        {
            _burnStep = step;
            _pipeline.Connect(); // full frame on step change
        }
        (int dx, int dy) = BurnShift.OffsetAt(step);
        if (dx == 0 && dy == 0) return img;
        int n = img.Width * img.Height;
        _burnFlip ^= 1;
        Bgra32Image? o = _burnImgs[_burnFlip];
        if (o is null || o.Pixels.Length != n || o.Width != img.Width)
            _burnImgs[_burnFlip] = o = new Bgra32Image(img.Width, img.Height, new uint[n]);
        BurnShift.Apply(img.Pixels, o.Pixels, img.Width, img.Height, dx, dy);
        return o;
    }

    private sealed class LinkTransport : IFrameTransport, IVideoOverlayFrameTransport
    {
        private readonly FramePipelineController _c;
        public LinkTransport(FramePipelineController c) => _c = c;
        public int MinPeriodMs => _c._link.MinPeriodMs;
        public bool IsBusy => false;

        public bool BeginSendFull(Bgra32Image img)
        {
            if (TrySendImage(img, videoOverlay: true)) return true;
            IVideoOverlayLink? seam = LinkSeams.Find<IVideoOverlayLink>(_c._link);
            if (seam is null) return false;
            if (!seam.SendFullFrame(img)) { _c._sendFailed = true; _c._pipeline.NoteSendFailure(); }
            return true;
        }

        public void BeginSend(FrameDecisionKind kind, byte[] payload)
        {
            // IsBusy is false, so the last rendered image is the one behind this payload.
            if (_c._source.LastImage is { } img && TrySendImage(img, videoOverlay: _c._pipeline.OverlayVideo)) return;
            if (!_c._link.Send(kind, payload)) { _c._sendFailed = true; _c._pipeline.NoteSendFailure(); }
        }

        // False when the link takes no images.
        private bool TrySendImage(Bgra32Image img, bool videoOverlay)
        {
            IDeviceImageLink? seam = LinkSeams.Find<IDeviceImageLink>(_c._link);
            if (seam is null) return false;
            bool sent;
            // SendImage throws after repeated failures; treat it as a failed send so the tick reconnects.
            try { sent = seam.SendImage(img, videoOverlay); }
            catch (InvalidOperationException) { sent = false; }
            if (!sent) { _c._sendFailed = true; _c._pipeline.NoteSendFailure(); }
            return true;
        }
    }

    // Theme (or black when none) with host rotation applied in Host mode.
    private sealed class ControllerSource : IFrameSource
    {
        private readonly FramePipelineController _c;
        public ControllerSource(FramePipelineController c) => _c = c;
        public IFrameSource? Theme { get; set; }
        public Bgra32Image? LastImage { get; private set; }

        public Bgra32Image RenderNext() => LastImage = Render();

        private Bgra32Image Render()
        {
            Bgra32Image img = Theme?.RenderNext() ?? _c.Black();
            // S02 2.2a: known panel model -> canvas-to-buffer rotation (u from session config via Start/ApplyTheme).
            string? panel = (_c._link as IDeviceIdentity)?.PanelName;
            if (!string.IsNullOrEmpty(panel) && DisplayModelTable.ByName(panel) is { } model)
            {
                // S02 2.3: odd-size themes are letterboxed to the panel-native size; same size returns the input unchanged.
                Bgra32Image oriented = FrameOrientation.Apply(img, panel, _c._rotation, false);
                // Overlay over device video: bars stay transparent so the video shows through.
                Bgra32Image fitted = Fit.Apply(oriented, model.Width, model.Height, FitMode.Letterbox,
                    opaqueBars: Theme is null || !_c.ThemeHasVideo);
                return _c.BurnShifted(fitted, panel);
            }
            return _c._settings.RotationMode == RotationMode.Host && _c._rotation != 0
                ? Orientation.Apply(img, _c._rotation)
                : img;
        }
    }
}
