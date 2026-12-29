// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace OpenTurzx.Core.Fps.Windows;

// S13 sec 5 / sec 9 PL4: real-time TraceEvent session (no log file, no ring0 driver). Never throws.
public sealed class EtwTraceSessionFactory : ITraceSessionFactory, IDisposable
{
    public static readonly string[] ProviderNames =
    {
        "Microsoft-Windows-DXGI",
        "Microsoft-Windows-D3D9",
        "Microsoft-Windows-DxgKrnl",
    };

    // S13 sec 5 / sec 9 PL3: per-provider kernel-side event-id filter (null = no id filter: D3D9 ids UNVERIFIED).
    public static readonly IReadOnlyDictionary<string, int[]?> EnablePlan = new Dictionary<string, int[]?>(StringComparer.Ordinal)
    {
        ["Microsoft-Windows-DXGI"] = new[] { 42, 43, 55, 56 },
        ["Microsoft-Windows-D3D9"] = null,
        ["Microsoft-Windows-DxgKrnl"] = new[] { 171, 184, 215 },
    };

    // True when (provider, id) is in the plan; checked before any payload getter is built.
    public static bool IsWanted(string? provider, int id)
    {
        if (provider is null || !EnablePlan.TryGetValue(provider, out var ids))
        {
            return false;
        }

        return ids is null || Array.IndexOf(ids, id) >= 0;
    }

    // 64 KB buffers (BufferQuantumKB) x 32 = 2 MB total: inside the spec range min 16 / max 64.
    internal const int BufferKb = 8;
    internal const int BufferTotalMb = 2;
    private const int StatsPeriodMs = 2000;

    private sealed class Running
    {
        public TraceEventSession Session = null!;
        public Thread Thread = null!;
        public Timer Stats = null!;
        public long LastLost;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Running> _running = new(StringComparer.Ordinal);
    private bool _disposed;
    private long _eventsReceived;
    private long _eventsAccepted;

    // Diagnostics: events delivered by ETW vs. passed to the mapper after the plan check.
    public long EventsReceived => Interlocked.Read(ref _eventsReceived);

    public long EventsAccepted => Interlocked.Read(ref _eventsAccepted);

    public EtwTraceSessionFactory(PresentPipeline? pipeline = null)
    {
        Pipeline = pipeline ?? new PresentPipeline();
    }

    public PresentPipeline Pipeline { get; }

    public IPresentSource Presents => Pipeline;

    private Action<string>? _sessionEnded;
    private Action<long>? _eventsLost;

    // Raised (once) when Process() returns without our Stop/Dispose, i.e. the session was stopped externally.
    event Action<string>? ITraceSessionFactory.SessionEnded
    {
        add { _sessionEnded += value; }
        remove { _sessionEnded -= value; }
    }

    // Raised every 2 s (only when > 0) with the events lost since the previous sample.
    event Action<long>? ITraceSessionFactory.EventsLost
    {
        add { _eventsLost += value; }
        remove { _eventsLost -= value; }
    }

    // Test hooks (InternalsVisibleTo Core.Tests): the same paths the stats timer / Process() return use.
    internal void RaiseEventsLost(long delta)
    {
        var h = _eventsLost;
        if (h is null) return;
        foreach (Action<long> d in h.GetInvocationList())
        {
            try { d(delta); } catch (Exception) { /* handler faults never reach the ETW/timer thread */ }
        }
    }

    internal void RaiseSessionEnded(string name)
    {
        var h = _sessionEnded;
        if (h is null) return;
        foreach (Action<string> d in h.GetInvocationList())
        {
            try { d(name); } catch (Exception) { }
        }
    }

    public TraceProviderInfo Provider { get; } = new(false, true);

    public TraceStartResult Start(string name, bool safeMode)
    {
        TraceEventSession? session = null;
        Running? running = null;
        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return TraceStartResult.Error;
                }
            }

            session = new TraceEventSession(name, TraceEventSessionOptions.Create)
            {
                BufferQuantumKB = BufferKb,
                BufferSizeMB = BufferTotalMb,
                StopOnDispose = true,
            };
            foreach (string p in ProviderNames)
            {
                bool isDxgKrnl = string.Equals(p, "Microsoft-Windows-DxgKrnl", StringComparison.OrdinalIgnoreCase);
                bool isD3d9 = string.Equals(p, "Microsoft-Windows-D3D9", StringComparison.OrdinalIgnoreCase);
                var ids = EnablePlan.TryGetValue(p, out var plan) ? plan : null;
                var opts = new TraceEventProviderOptions();
                if (ids is not null)
                {
                    opts.EventIDsToEnable = ids;
                }

                // DxgKrnl Base (0x1) carries Present (184) & PresentHistory (171/215) without 0x40 Resource / 0x80 Memory floods.
                // D3D9 Events (0x1) carries Present without analytic flood. DXGI uses EventIDsToEnable (42/43/55/56).
                ulong keywords = isDxgKrnl ? 0x1UL : isD3d9 ? 0x1UL : 0x2UL;
                session.EnableProvider(p, TraceEventLevel.Informational, keywords, opts);
            }

            running = new Running { Session = session };
            var source = session.Source;
            var parser = new RegisteredTraceEventParser(source);
            parser.All += OnEvent;
            running.Thread = new Thread(() =>
            {
                try
                {
                    source.Process();
                }
                catch (Exception)
                {
                    // session stopped or source disposed
                }

                OnProcessReturned(name, running);
            })
            {
                IsBackground = true,
                Name = "OpenTurzx-ETW",
            };
            running.Stats = new Timer(_ => Sample(running), null, StatsPeriodMs, StatsPeriodMs);
            lock (_gate)
            {
                _running[name] = running;
            }

            running.Thread.Start();
            return TraceStartResult.Ok;
        }
        catch (UnauthorizedAccessException)
        {
            Cleanup(name, running, session);
            return TraceStartResult.AccessDenied;
        }
        catch (Exception)
        {
            Cleanup(name, running, session);
            return TraceStartResult.Error;
        }
    }

    // Process() returned: if the entry is still ours (no Stop/Dispose removed it) the session was ended externally.
    private void OnProcessReturned(string name, Running r)
    {
        try
        {
            lock (_gate)
            {
                if (!_running.TryGetValue(name, out var cur) || !ReferenceEquals(cur, r))
                {
                    return;
                }

                _running.Remove(name);
            }

            try { r.Stats.Dispose(); } catch (Exception) { }
            SafeDispose(r.Session);
            RaiseSessionEnded(name);
        }
        catch (Exception)
        {
        }
    }

    // Start failed after (partial) registration: drop the _running entry and the Stats timer, stop the session.
    private void Cleanup(string name, Running? running, TraceEventSession? session)
    {
        if (running is not null)
        {
            lock (_gate)
            {
                if (_running.TryGetValue(name, out var cur) && ReferenceEquals(cur, running))
                {
                    _running.Remove(name);
                }
            }

            try
            {
                running.Stats?.Dispose();
            }
            catch (Exception)
            {
            }
        }

        SafeDispose(session);
    }

    public void Stop(string name)
    {
        Running? r;
        lock (_gate)
        {
            if (!_running.Remove(name, out r))
            {
                return;
            }
        }

        try
        {
            r.Stats.Dispose();
        }
        catch (Exception)
        {
        }

        SafeDispose(r.Session);
        try
        {
            r.Thread.Join(2000);
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        string[] names;
        lock (_gate)
        {
            _disposed = true;
            names = new string[_running.Count];
            _running.Keys.CopyTo(names, 0);
        }

        foreach (string n in names)
        {
            Stop(n);
        }
    }

    private void OnEvent(TraceEvent e)
    {
        try
        {
            Interlocked.Increment(ref _eventsReceived);
            int id = (int)e.ID;
            bool wanted = IsWanted(e.ProviderName, id);
            FpsDiag.NoteRaw(e.ProviderName ?? "?", id, e.ProcessID, wanted);
            if (!wanted)
            {
                return;
            }

            Interlocked.Increment(ref _eventsAccepted);
#pragma warning disable CS0618 // TimeStampQPC: discouraged but the only raw QPC (Stopwatch base, PL4)
            double qpcMs = e.TimeStampQPC * 1000.0 / Stopwatch.Frequency;
#pragma warning restore CS0618
            var raw = EtwPresentMapper.Map(e.ProviderName!, id, (int)e.Task, (int)e.Opcode, qpcMs, e.ProcessID, e.ThreadID, e.PayloadByName);
            if (raw != null)
            {
                FpsDiag.NoteMapped(raw.Layer, raw.Kind, raw.Pid);
                Pipeline.Push(raw);
            }
        }
        catch (Exception)
        {
            // never break the ETW callback thread
        }
    }

    private void Sample(Running r)
    {
        try
        {
            long lost = r.Session.EventsLost;
            long delta = lost - Interlocked.Exchange(ref r.LastLost, lost);
            if (delta > 0)
            {
                RaiseEventsLost(delta);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void SafeDispose(TraceEventSession? s)
    {
        try
        {
            s?.Dispose();
        }
        catch (Exception)
        {
        }
    }
}

// S13 sec 5 orphan cleanup: enumerate active ETW sessions, stop one by name. Never throws.
public sealed class EtwTraceSessionRegistry : ITraceSessionRegistry
{
    public IReadOnlyList<string> ActiveSessionNames()
    {
        try
        {
            return new List<string>(TraceEventSession.GetActiveSessionNames());
        }
        catch (Exception)
        {
            return new List<string>();
        }
    }

    public void Stop(string name)
    {
        try
        {
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            using var s = new TraceEventSession(name, TraceEventSessionOptions.Attach) { StopOnDispose = true };
            s.Stop(true);
        }
        catch (Exception)
        {
            // gone already or access denied
        }
    }
}
