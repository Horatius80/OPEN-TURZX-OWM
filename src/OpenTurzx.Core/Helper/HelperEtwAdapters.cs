// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Fps;

namespace OpenTurzx.Core.Helper;

// S08 sec 2.2.1 HLP2/HLP4/HLP9: adapts the Core trace-session seam to the helper's session seam.
public sealed class EtwHelperSessionFactory : IHelperEtwSessionFactory
{
    private readonly ITraceSessionFactory _traces;

    public EtwHelperSessionFactory(ITraceSessionFactory traces) => _traces = traces;

    public IHelperEtwSession Create(string name) => new Session(_traces, name);

    private sealed class Session : IHelperEtwSession
    {
        private readonly ITraceSessionFactory _traces;
        private readonly string _name;
        private bool _started;

        public Session(ITraceSessionFactory traces, string name)
        {
            _traces = traces;
            _name = name;
        }

        public TraceStartResult Start(string mode)
        {
            if (_started)
            {
                return TraceStartResult.Ok;
            }

            var result = _traces.Start(_name, string.Equals(mode, "safe", StringComparison.Ordinal));
            _started = result == TraceStartResult.Ok;
            return result;
        }

        public void Stop()
        {
            _started = false;
            _traces.Stop(_name);
        }

        public void Dispose() => Stop();
    }
}

// One FpsWindow per pid fed from the Core present pipeline (S13 math); seq counts frames seen for that pid.
public sealed class EtwHelperFpsPipeline : IHelperFpsPipeline
{
    private readonly object _lock = new();
    private sealed class PidEntry
    {
        public readonly FpsWindow Window = new();
        public int Seq;
        public double LastQpcMs = double.NegativeInfinity;
        public double LastRecvMs = double.NegativeInfinity;
    }

    private const double SilenceTimeoutMs = 2000.0;
    private const double BackgroundSilenceTimeoutMs = 1200.0;
    private const double BackgroundMinFps = 15.0;
    private const int BackgroundMinPresents = 10;
    private readonly Dictionary<int, PidEntry> _pids = new();
    // Pids that stopped presenting are dropped; the pid asked for last always stays.
    private const double IdleEvictMs = 300_000.0;
    private const double SweepEveryMs = 60_000.0;
    private double _nextSweepMs;
    private int _lastReadPid = -1;
    private readonly IFpsClock _clock;
    private readonly Func<int, bool> _isSystemProcess;
    private readonly Func<int, bool>? _isLiveNonSystemAppOverride;

    public EtwHelperFpsPipeline(
        IPresentSource presents,
        IFpsClock clock,
        Func<int, bool>? isSystemProcess = null,
        Func<int, bool>? isLiveNonSystemApp = null)
    {
        _clock = clock;
        _isSystemProcess = isSystemProcess ?? IsSystemProcessDefault;
        _isLiveNonSystemAppOverride = isLiveNonSystemApp;
        presents.Frame += OnFrame;
    }

    private void OnFrame(PresentEvent e)
    {
        double recvMs = _clock.NowMs;
        lock (_lock)
        {
            if (!_pids.TryGetValue(e.Pid, out var entry))
            {
                entry = new PidEntry();
                _pids[e.Pid] = entry;
            }

            entry.Window.Add(e);
            entry.Seq++;
            if (e.QpcMs > entry.LastQpcMs) entry.LastQpcMs = e.QpcMs;
            entry.LastRecvMs = recvMs;
            if (recvMs >= _nextSweepMs) EvictIdle(recvMs);
        }
    }

    // Caller holds _lock. Dictionary.Remove does not invalidate the enumeration.
    private void EvictIdle(double nowMs)
    {
        _nextSweepMs = nowMs + SweepEveryMs;
        foreach (var (pid, entry) in _pids)
        {
            if (pid != _lastReadPid && nowMs - entry.LastRecvMs > IdleEvictMs) _pids.Remove(pid);
        }
    }

    private static double ComputeFps(PidEntry entry, double nowMs, double silenceTimeoutMs, out int presentsInWindow)
    {
        // Use wall-clock reception time for silence detection, and kernel QPC timestamps for exact FPS math.
        if (nowMs - entry.LastRecvMs > silenceTimeoutMs || entry.LastQpcMs <= double.NegativeInfinity)
        {
            presentsInWindow = 0;
            return 0.0;
        }

        presentsInWindow = entry.Window.PresentsInWindow(entry.LastQpcMs);
        double fps = entry.Window.Compute(entry.LastQpcMs).Fps ?? 0.0;
        // Reject isolated 2-event <1 ms bursts (e.g. DXGI 171+184 pair) that clamp to 1000 FPS.
        if (fps >= 999.0 && presentsInWindow < 3)
            return 0.0;
        return fps;
    }

    private static readonly HashSet<string> SystemProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "explorer", "ShellExperienceHost", "SearchHost", "StartMenuExperienceHost",
        "TextInputHost", "ApplicationFrameHost", "LockApp", "csrss", "winlogon",
        "OpenTURZX", "OpenTURZX.Helper", "chrome", "msedge", "firefox", "brave", "opera", "vivaldi",
    };

    private static bool IsSystemProcessDefault(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return p.HasExited || SystemProcs.Contains(p.ProcessName);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsUwpHostProcess(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited && string.Equals(p.ProcessName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsLiveNonSystemAppDefault(int pid, bool allowWindowless)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (p.HasExited || SystemProcs.Contains(p.ProcessName)) return false;
            return allowWindowless || p.MainWindowHandle != IntPtr.Zero;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool IsLiveNonSystemApp(int pid, bool allowWindowless) =>
        _isLiveNonSystemAppOverride is not null
            ? _isLiveNonSystemAppOverride(pid)
            : IsLiveNonSystemAppDefault(pid, allowWindowless);

    public HelperFpsReading? Read(int pid)
    {
        double now = _clock.NowMs;
        lock (_lock)
        {
            HelperFpsReading? res = null;
            _lastReadPid = pid;
            bool primaryIgnored = _isSystemProcess(pid);
            double primaryFps = 0.0;
            if (!primaryIgnored && _pids.TryGetValue(pid, out var entry))
            {
                primaryFps = ComputeFps(entry, now, SilenceTimeoutMs, out _);
                if (primaryFps > 0) res = new HelperFpsReading(primaryFps, "ok", entry.Seq);
            }

            if (res is null)
            {
                // Fallback for UWP/Xbox (ApplicationFrameHost), launchers, or background/borderless games
                // (e.g. background-capped at 20-30 FPS): require continuous rendering (>=15 FPS and >=10 frames/s)
                // and a live window (except UWP host) so closing a game drops FPS to 0 immediately.
                bool allowWindowless = _isLiveNonSystemAppOverride is null && IsUwpHostProcess(pid);
                foreach (var (otherPid, other) in _pids)
                {
                    if (otherPid == pid) continue;
                    double fps = ComputeFps(other, now, BackgroundSilenceTimeoutMs, out int count);
                    if (fps < BackgroundMinFps || fps >= 999.0 || count < BackgroundMinPresents) continue;
                    if (!IsLiveNonSystemApp(otherPid, allowWindowless)) continue;
                    if (res is null || fps > res.Fps)
                        res = new HelperFpsReading(fps, "ok", other.Seq);
                }
            }

            if (res is null && !primaryIgnored && _pids.TryGetValue(pid, out var orig))
                res = new HelperFpsReading(primaryFps, "ok", orig.Seq);

            if (FpsDiag.Enabled)
            {
                var parts = new List<string>();
                foreach (var (k, v) in _pids)
                {
                    double f = ComputeFps(v, now, SilenceTimeoutMs, out _);
                    if (f > 0 || k == pid)
                        parts.Add($"p{k}:seq={v.Seq},fps={f:0.0},age={(now - v.LastRecvMs):0}");
                }
                FpsDiag.NoteRead(pid, res?.Fps, res?.State ?? "null", "pids={" + string.Join("; ", parts) + "}");
            }
            return res;
        }
    }
}
