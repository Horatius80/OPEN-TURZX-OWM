// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Frames;

// S02 sec 3.2-3.4 pacing controller (tick-driven grid).

// Transport seam. Real impl: async device writer. Fake (tests): busy-until on the fake clock.
public interface IFrameTransport
{
    int MinPeriodMs { get; }
    bool IsBusy { get; }
    void BeginSend(FrameDecisionKind kind, byte[] payload);
}

// Optional transport extension (T096 S2): video-theme full frame as image. False = seam missing, caller sends normally.
public interface IVideoOverlayFrameTransport
{
    bool BeginSendFull(Bgra32Image img);
}

// Render seam: produces the next canvas (S02 sec 2.1). Called once per tick that needs a frame.
public interface IFrameSource
{
    Bgra32Image RenderNext();
}

public sealed record FramePacingOptions(int RefreshMs = 1000, bool SkipIdle = true, bool FullOnly = false, bool RawPixels = false);

public sealed class FramePipeline
{
    private const int BudgetOverTicks = 5;
    private const int BudgetRestoreTicks = 30;

    private readonly ITimeSource _clock;
    private readonly IFrameTransport _transport;
    private readonly IFrameSource _source;
    private FramePacingOptions _opts;
    private DeltaEncoder _encoder;
    private bool _connected;
    private long _nextTick;
    private int _multiplier = 1;
    private int _overCount;
    private int _inCount;
    private Bgra32Image? _prev;
    private Bgra32Image? _pending;
    private long _pendingAt;
    private bool _pendingFull;

    public FramePipeline(ITimeSource clock, IFrameTransport transport, IFrameSource source, FramePacingOptions? options = null)
    {
        _clock = clock;
        _transport = transport;
        _source = source;
        _opts = options ?? new FramePacingOptions();
        _encoder = NewEncoder();
    }

    private DeltaEncoder NewEncoder() =>
        new(new DeltaOptions(FullRefreshEvery: _opts.FullOnly ? 1 : 0, MaxRuns: 0, SkipIdle: _opts.SkipIdle, RawPixels: _opts.RawPixels));

    // Identity (panel/ROM) is only known after the link opens; rebuild the encoder when the pixel format changes.
    public void SetRawPixels(bool raw)
    {
        if (raw == _opts.RawPixels) return;
        _opts = _opts with { RawPixels = raw };
        _encoder = NewEncoder();
    }

    // Live theme switch pacing update: applies the new theme refreshMs immediately and resets budget backoff.
    public void SetRefreshMs(int refreshMs)
    {
        int clamped = Math.Max(1, refreshMs);
        if (clamped == _opts.RefreshMs) return;
        _opts = _opts with { RefreshMs = clamped };
        _multiplier = 1;
        _overCount = 0;
        _inCount = 0;
        long maxNext = _clock.MonotonicMs + EffectivePeriodMs;
        if (_nextTick > maxNext) _nextTick = maxNext;
    }

    // T096 S2: video theme on a non-wide-gate panel routes Full frames through IVideoOverlayFrameTransport.
    public bool OverlayVideo { get; set; }

    // Per-tick diagnostics sink (debug level). Null = off.
    public Action<string>? TickLog { get; set; }

    // S01 2.6a: polled before each delta; true = the next frame must restart with FULL (DeviceResync).
    public Func<DevicePollResult?>? PollDeviceStatus { get; set; }
    private bool _resyncNext;
    private string _tExtra = "";
    private string _tDecision = "";
    private int _tBytes;
    private long _tSendMs;
    private string? _lastLoggedDecision;
    private bool _tSendFailed;
    internal void NoteSendFailure() => _tSendFailed = true;

    public int EffectivePeriodMs => Math.Max(_opts.RefreshMs, _transport.MinPeriodMs) * _multiplier;
    public int PendingCount => _pending is null ? 0 : 1;
    public int DroppedCount { get; private set; }
    public int FullDroppedCount { get; private set; }
    public int TickCount { get; private set; }
    public int LateTicks { get; private set; }

    public void Connect()
    {
        _connected = true;
        _prev = null;
        _pending = null;
        _encoder.Reset(DeltaResetReason.Connect);
        _nextTick = _clock.MonotonicMs;
    }

    // Called by the scheduler at any rate; work happens only on grid ticks (S02 3.2).
    public void Tick()
    {
        if (!_connected) return;
        if (TickLog is null) { TickCore(); return; }
        long start = _clock.MonotonicMs;
        if (start < _nextTick) return;
        _tDecision = ""; _tExtra = ""; _tBytes = 0; _tSendMs = 0; _tSendFailed = false;
        string result = "ok";
        try { TickCore(); }
        catch (Exception e) { result = "error:" + e.GetType().Name; throw; }
        finally { EmitTickLog(_tSendFailed && result == "ok" ? "error:send failed" : result); }
    }

    private void EmitTickLog(string result)
    {
        try
        {
            string decision = _tDecision.Length > 0 ? _tDecision : (_pending is not null ? "Skipped(send in flight)" : "Skipped(no frame)");
            bool log = TickCount <= 30 || TickCount % 10 == 0 || result != "ok" || decision != _lastLoggedDecision;
            _lastLoggedDecision = decision;
            if (log) TickLog?.Invoke($"frame tick n={TickCount} decision={decision} bytes={_tBytes} sendMs={_tSendMs} result={result}{_tExtra}");
        }
        catch (Exception) { }
    }

    private void TickCore()
    {
        long now = _clock.MonotonicMs;
        if (now < _nextTick) return;
        long grid = _nextTick;
        int period = EffectivePeriodMs;
        TickCount++;

        bool flushed = false;
        if (_pending is not null && !_transport.IsBusy)
        {
            if (now - _pendingAt <= period || _pendingFull)
            {
                Bgra32Image p = _pending;
                _pending = null;
                Send(p);
                flushed = true;
            }
            else
            {
                _pending = null;
                DroppedCount++;
            }
        }

        long t0 = _clock.MonotonicMs;
        Bgra32Image img = _source.RenderNext();
        long cost = _clock.MonotonicMs - t0;

        if (!flushed && _pending is null && !_transport.IsBusy)
        {
            Send(img);
        }
        else if (_pending is null)
        {
            _pending = img;
            _pendingAt = t0;
            _pendingFull = _prev is null;
        }
        else if (_pendingFull)
        {
            DroppedCount++; // a pending FULL is never replaced; the newer frame is dropped
        }
        else
        {
            _pending = img;
            _pendingAt = t0;
            DroppedCount++;
        }

        UpdateBudget(cost, period);

        long next = grid + EffectivePeriodMs;
        long end = _clock.MonotonicMs;
        if (end >= next)
        {
            long p = EffectivePeriodMs;
            long skip = (end - next) / p + 1;
            LateTicks += (int)skip;
            next += skip * p;
        }
        _nextTick = next;
    }

    private void Send(Bgra32Image img)
    {
        string? reason = _prev is null ? "initial" : null;
        if (_resyncNext) { _resyncNext = false; _encoder.Reset(DeltaResetReason.DeviceResync); reason = nameof(DeltaResetReason.DeviceResync); }
        FrameDecision d = _encoder.Encode(_prev, img);
        if (d.Kind == FrameDecisionKind.Full) _tExtra = " reason=" + (reason ?? "refresh");
        if (d.Kind != FrameDecisionKind.Full && PollDeviceStatus is not null)
        {
            DevicePollResult? pr = PollDeviceStatus();
            _tExtra = pr is null ? " poll=none" : $" poll=renderCnt:{pr.RenderCount},needReSend:{(pr.NeedResend ? 1 : 0)}";
            if (pr?.NeedResend == true) _resyncNext = true;
        }
        _tDecision = d.Kind.ToString();
        if (d.Kind == FrameDecisionKind.Nothing) { _tBytes = 0; return; }
        _tBytes = d.Bytes.Length;
        long t = _clock.MonotonicMs;
        try
        {
            if (!(d.Kind == FrameDecisionKind.Full && OverlayVideo && _transport is IVideoOverlayFrameTransport vt && vt.BeginSendFull(img)))
                _transport.BeginSend(d.Kind, d.Bytes);
        }
        finally { _tSendMs = _clock.MonotonicMs - t; }
        _prev = img;
    }

    // S02 3.4: 5 consecutive ticks over 50% of the period double it (max 4x); 30 in-budget ticks halve it back.
    private void UpdateBudget(long costMs, int period)
    {
        if (costMs * 2 > period)
        {
            _inCount = 0;
            if (++_overCount >= BudgetOverTicks)
            {
                _overCount = 0;
                if (_multiplier < 4) _multiplier *= 2;
            }
        }
        else
        {
            _overCount = 0;
            if (_multiplier > 1 && ++_inCount >= BudgetRestoreTicks)
            {
                _inCount = 0;
                _multiplier /= 2;
            }
        }
    }
}
