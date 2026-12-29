// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Fps;

// S13 sec 9 PL2: composes IPresentSource + FpsTargetSelector + FpsWindow + FpsSessionController into FpsSample (sec 4.4).
// Frame events arrive on the ETW thread; Tick/Current/SetDemand on the engine thread: all state guarded by _lock.
public sealed class EtwFpsSource : IFpsSource, IFpsRuntimeStatus, IDisposable
{
    // Lock order: _ctl (controller calls, may Start/Stop the trace) then _lock (frame/window state). OnFrame takes only _lock.
    private readonly object _ctl = new();
    private readonly object _lock = new();
    private readonly IPresentSource _presents;
    private readonly FpsTargetSelector _selector;
    private readonly FpsWindow _window;
    private int? _selectedPid;
    private readonly FpsSessionController _session;
    private readonly IFpsClock _clock;
    private volatile bool _disposed;
    private bool _lossPending;
    private long _lossMs;
    private double _lastFrameMs = double.NegativeInfinity;

    public EtwFpsSource(IPresentSource presents, FpsTargetSelector selector, FpsWindow window, FpsSessionController session, IFpsClock clock)
    {
        _presents = presents;
        _selector = selector;
        _window = window;
        _session = session;
        _clock = clock;
        _presents.Frame += OnFrame;
    }

    public FpsSample Current
    {
        get
        {
            lock (_ctl)
            {
                lock (_lock)
                {
                    return Build();
                }
            }
        }
    }

    public FpsSessionStatus Status
    {
        get
        {
            lock (_ctl)
            {
                lock (_lock)
                {
                    var st = _session.Status;
                    if (st == FpsSessionStatus.Ok && Build().Target is not { Length: > 0 })
                    {
                        return FpsSessionStatus.NoTarget;
                    }

                    return st;
                }
            }
        }
    }

    // S13 sec 9 PL6 (IFpsRuntimeStatus): thread-safe reads under the same lock order as Status.
    public bool IsRunning
    {
        get
        {
            lock (_ctl)
            {
                lock (_lock)
                {
                    return _session.IsRunning;
                }
            }
        }
    }

    public bool HasTarget
    {
        get
        {
            lock (_ctl)
            {
                lock (_lock)
                {
                    return Build().Target is { Length: > 0 };
                }
            }
        }
    }

    // Forwards to FpsSessionController.SetDemand (S13 sec 5 demand-driven start).
    public void SetDemand(bool fpsKeyBound)
    {
        if (_disposed)
        {
            return;
        }

        lock (_ctl)
        {
            if (_disposed)
            {
                return;
            }

            _session.SetDemand(fpsKeyBound);
        }
    }

    // S13 sec 9 PL6: re-apply target options (mode/pin/ignore) at runtime; serialised with frame handling by _lock.
    public void SetOptions(FpsTargetOptions options)
    {
        lock (_lock)
        {
            _selector.Options = options;
            _selectedPid = null;
            _window.Clear();
        }
    }

    // S13 target rule: pid the in-process selector currently picks (pinExe / ignoreBrowsers); used as the helper "fps" target.
    public int? SelectedTargetPid
    {
        get
        {
            lock (_lock)
            {
                return _selector.Select(_clock.NowMs).Pid;
            }
        }
    }

    // Forwards to FpsSessionController.Tick (S13 sec 5 timers).
    public void Tick()
    {
        if (_disposed)
        {
            return;
        }

        lock (_ctl)
        {
            if (_disposed)
            {
                return;
            }

            _session.Tick();
        }
    }

    // Forwards to FpsSessionController.ReportEventsLost and invalidates the current window (S13 sec 5, F17).
    public void ReportEventsLost(long lostInSample)
    {
        if (_disposed || lostInSample <= 0)
        {
            return;
        }

        lock (_ctl)
        {
            if (_disposed)
            {
                return;
            }

            _session.ReportEventsLost((int)Math.Min(lostInSample, int.MaxValue));
            lock (_lock)
            {
                _lossPending = true;
                _lossMs = _clock.NowMs;
            }
        }
    }

    public void Dispose()
    {
        lock (_ctl)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _presents.Frame -= OnFrame;
            _session.Stop();
        }
    }

    private void OnFrame(PresentEvent e)
    {
        if (_disposed)
        {
            return;
        }

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _selector.Observe(e);
            var t = _selector.Select(e.QpcMs);
            if (t.Pid != _selectedPid)
            {
                _window.Clear();
                _selectedPid = t.Pid;
            }

            if (t.Pid == e.Pid)
            {
                _window.Add(e);
                _lastFrameMs = e.QpcMs;
            }
        }
    }

    private FpsSample Build()
    {
        if (!_session.IsRunning)
        {
            return new FpsSample(false, false, null, null, null, null, null);
        }

        long now = _clock.NowMs;
        if (_lossPending)
        {
            if (_lastFrameMs > _lossMs + 0.5)
            {
                _lossPending = false;
            }
            else if (now - _lossMs >= _window.WindowMs)
            {
                return new FpsSample(true, true, null, _selector.Select(now).Target, null, null, null);
            }
        }

        var t = _selector.Select(now);
        if (t.Pid is null)
        {
            return new FpsSample(true, true, null, string.Empty, 0.0, null, null);
        }

        return _window.Compute(now) with { Target = t.Target };
    }
}
