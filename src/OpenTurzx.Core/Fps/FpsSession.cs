// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Fps;

// S13 sec 4.5 status and sec 5 session lifecycle.

public enum FpsSessionStatus
{
    Ok,
    NoTarget,
    NeedsAdmin,
    SessionError,
    EventsLost,
    UnsupportedOs,
}

public enum TraceStartResult
{
    Ok,
    AccessDenied,
    Error,
}

// Facts reported by the trace provider (S13 sec 7 F18).
public sealed record TraceProviderInfo(bool RequiresRing0, bool SafeModeLoaded);

// Seam: starts and stops one real-time trace session by name (S13 sec 5).
public interface ITraceSessionFactory
{
    TraceProviderInfo Provider { get; }
    TraceStartResult Start(string name, bool safeMode);
    void Stop(string name);

    // Raised when a running session ends unexpectedly; argument = session name (S13 sec 5, review Minor #6).
    event Action<string>? SessionEnded;

    // Raised with the events lost since the previous 2 s sample (S13 sec 5 buffer loss, review Minor #10).
    event Action<long>? EventsLost;
}

// Seam: lists active trace session names (QueryAllTraces) and stops one (S13 sec 5 orphan cleanup).
public interface ITraceSessionRegistry
{
    IReadOnlyList<string> ActiveSessionNames();
    void Stop(string name);
}

// Seam: pid liveness for orphan cleanup (S13 sec 5).
public interface IProcessAlive
{
    bool IsAlive(int pid);
}

// Seam: monotonic clock in milliseconds.
public interface IFpsClock
{
    long NowMs { get; }
}

public sealed class FpsSessionController
{
    public const string Prefix = "OpenTURZX-FPS-";

    private const long StopDelayMs = 10_000;
    private const long RetryMs = 30_000;
    private const long LossWindowMs = 60_000;
    private const int MaxLosses = 3;

    private readonly ITraceSessionFactory _factory;
    private readonly ITraceSessionRegistry _registry;
    private readonly IProcessAlive _processes;
    private readonly IFpsClock _clock;
    private readonly int _ownPid;
    private readonly List<long> _losses = new();
    private bool _demand;
    private long _demandEndMs;
    private long _notBeforeMs;
    private volatile string? _endedName;
    private long _endedAtMs;

    public FpsSessionController(ITraceSessionFactory factory, ITraceSessionRegistry registry, IProcessAlive processes, IFpsClock clock, int ownPid)
    {
        _factory = factory;
        _registry = registry;
        _processes = processes;
        _clock = clock;
        _ownPid = ownPid;
        _factory.SessionEnded += OnSessionEnded;
    }

    // May fire on the ETW thread: only flags state; Tick/Status handle it (no factory calls here).
    private void OnSessionEnded(string name)
    {
        if (name == SessionName)
        {
            _endedAtMs = _clock.NowMs;
            _endedName = name;
            Status = FpsSessionStatus.SessionError;
        }
    }

    public FpsSessionStatus Status { get; private set; } = FpsSessionStatus.NoTarget;

    public bool IsRunning => SessionName != null && _endedName == null;

    public string? SessionName { get; private set; }

    public TraceProviderInfo? Provider => _factory.Provider;

    // True while a bound theme or the UI demands fps* keys (S13 sec 5 demand-driven start/stop).
    public void SetDemand(bool fpsKeyBound)
    {
        if (_demand && !fpsKeyBound)
        {
            _demandEndMs = _clock.NowMs;
        }

        _demand = fpsKeyBound;
    }

    // Advances timers: demand start, retry backoff, stop after 10 s without demand, breaker pause.
    public void Tick()
    {
        long now = _clock.NowMs;
        // Taken in one step: an end raised from now on stays for the next tick.
        string? ended = System.Threading.Interlocked.Exchange(ref _endedName, null);
        if (ended != null && ended == SessionName)
        {
            SessionName = null;
            _notBeforeMs = _endedAtMs + RetryMs;
        }

        if (SessionName != null)
        {
            if (!_demand && now - _demandEndMs >= StopDelayMs)
            {
                StopSession();
                Status = FpsSessionStatus.NoTarget;
            }

            return;
        }

        if (_demand && now >= _notBeforeMs)
        {
            StartSession(now);
        }
    }

    // One 2 s stats sample: lostInSample > 0 counts as one loss event (S13 sec 5 buffer loss).
    public void ReportEventsLost(int lostInSample)
    {
        if (lostInSample <= 0 || SessionName == null)
        {
            return;
        }

        long now = _clock.NowMs;
        _losses.RemoveAll(t => now - t >= LossWindowMs);
        _losses.Add(now);
        Status = FpsSessionStatus.EventsLost;
        if (_losses.Count > MaxLosses)
        {
            StopSession();
            _losses.Clear();
            _notBeforeMs = now + RetryMs;
        }
    }

    // Immediate stop (shutdown / dispose), S13 sec 5 "stop our session on normal shutdown".
    public void Stop()
    {
        StopSession();
        Status = FpsSessionStatus.NoTarget;
    }

    private void StartSession(long now)
    {
        foreach (string name in _registry.ActiveSessionNames())
        {
            if (TryParseOwnerPid(name, out int pid) && pid != _ownPid && !_processes.IsAlive(pid))
            {
                _registry.Stop(name);
            }
        }

        string session = Prefix + _ownPid + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        // Named before Start: an end raised while Start still runs must be recognised.
        SessionName = session;
        TraceStartResult? result = null;
        try { result = _factory.Start(session, true); }
        finally { if (result != TraceStartResult.Ok) SessionName = null; }

        switch (result)
        {
            case TraceStartResult.Ok:
                if (_endedName != session) Status = FpsSessionStatus.Ok;
                break;
            case TraceStartResult.AccessDenied:
                Status = FpsSessionStatus.NeedsAdmin;
                _notBeforeMs = now + RetryMs;
                break;
            default:
                Status = FpsSessionStatus.SessionError;
                _notBeforeMs = now + RetryMs;
                break;
        }
    }

    private void StopSession()
    {
        if (SessionName != null)
        {
            _factory.Stop(SessionName);
            SessionName = null;
        }
    }

    private static bool TryParseOwnerPid(string name, out int pid)
    {
        pid = 0;
        if (!name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        string rest = name.Substring(Prefix.Length);
        int dash = rest.IndexOf('-');
        return dash > 0 && int.TryParse(rest.AsSpan(0, dash), out pid);
    }
}
