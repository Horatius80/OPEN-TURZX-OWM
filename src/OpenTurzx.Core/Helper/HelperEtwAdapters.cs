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
    private readonly Dictionary<int, PidEntry> _pids = new();
    private readonly IFpsClock _clock;

    public EtwHelperFpsPipeline(IPresentSource presents, IFpsClock clock)
    {
        _clock = clock;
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
        }
    }

    private static double ComputeFps(PidEntry entry, double nowMs)
    {
        // Use wall-clock reception time for silence detection, and kernel QPC timestamps for exact FPS math.
        if (nowMs - entry.LastRecvMs > SilenceTimeoutMs || entry.LastQpcMs <= double.NegativeInfinity)
            return 0.0;
        return entry.Window.Compute(entry.LastQpcMs).Fps ?? 0.0;
    }

    private static readonly HashSet<string> SystemProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "explorer", "ShellExperienceHost", "SearchHost", "StartMenuExperienceHost",
        "TextInputHost", "ApplicationFrameHost", "LockApp", "csrss", "winlogon",
        "OpenTURZX", "OpenTURZX.Helper", "chrome", "msedge", "firefox", "brave", "opera", "vivaldi",
    };

    private static bool IsLiveNonSystemApp(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited && !SystemProcs.Contains(p.ProcessName);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public HelperFpsReading? Read(int pid)
    {
        double now = _clock.NowMs;
        lock (_lock)
        {
            HelperFpsReading? res = null;
            if (_pids.TryGetValue(pid, out var entry))
            {
                double fps = ComputeFps(entry, now);
                if (fps > 0) res = new HelperFpsReading(fps, "ok", entry.Seq);
            }

            if (res is null)
            {
                foreach (var (otherPid, other) in _pids)
                {
                    if (otherPid == pid) continue;
                    double fps = ComputeFps(other, now);
                    if (fps <= 0 || fps >= 999.0) continue; // ignore 2-event 1ms spikes (e.g. 171+184 pair)
                    if (!IsLiveNonSystemApp(otherPid)) continue;
                    if (res is null || fps > res.Fps)
                        res = new HelperFpsReading(fps, "ok", other.Seq);
                }
            }

            if (res is null && _pids.TryGetValue(pid, out var orig))
                res = new HelperFpsReading(ComputeFps(orig, now), "ok", orig.Seq);

            if (FpsDiag.Enabled)
            {
                var parts = new List<string>();
                foreach (var (k, v) in _pids)
                {
                    double f = ComputeFps(v, now);
                    if (f > 0 || k == pid)
                        parts.Add($"p{k}:seq={v.Seq},fps={f:0.0},age={(now - v.LastRecvMs):0}");
                }
                FpsDiag.NoteRead(pid, res?.Fps, res?.State ?? "null", "pids={" + string.Join("; ", parts) + "}");
            }
            return res;
        }
    }
}
