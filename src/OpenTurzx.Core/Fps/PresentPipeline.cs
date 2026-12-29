// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Fps;

// S13 sec 9 PL1: present pipeline (layer ranking, start/stop pairing, mode tracking).
// Pure: no ETW/TraceEvent types. Input RawPresent, output PresentEvent via IPresentSource.

public enum PresentLayer
{
    Dxgi,
    D3d9,
    Win32k,
    DxgKrnl,
}

public enum RawPresentKind
{
    Start,
    Stop,
    Kernel,
    ModeOnly,
}

public sealed record RawPresent(
    PresentLayer Layer,
    double QpcMs,
    int Pid,
    int ThreadId,
    long Swapchain,
    RawPresentKind Kind,
    string? Mode = null,
    bool Failed = false);

public interface IPresentSource
{
    event Action<PresentEvent> Frame;
}

public sealed class PresentPipeline : IPresentSource
{
    private const double WindowMs = 2000.0;
    private const double PendingMs = 1000.0;
    private const int PruneEvery = 1024;

    private sealed class PidState
    {
        public readonly double[] Last = { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
        public string Mode = "unknown";
    }

    private readonly Dictionary<int, PidState> _pids = new();
    private readonly Dictionary<(int Pid, int Tid), (double Qpc, long Swapchain)> _pending = new();
    private IReadOnlySet<int> _ignore = new HashSet<int>();
    private int _sincePrune;

    public event Action<PresentEvent>? Frame;

    event Action<PresentEvent> IPresentSource.Frame
    {
        add => Frame += value;
        remove => Frame -= value;
    }

    public IReadOnlySet<int> IgnorePids
    {
        set => _ignore = value ?? new HashSet<int>();
    }

    private static int Rank(PresentLayer l) => l switch
    {
        PresentLayer.Dxgi or PresentLayer.D3d9 => 2,
        PresentLayer.Win32k => 1,
        _ => 0,
    };

    public void Push(RawPresent e)
    {
        if (_ignore.Contains(e.Pid))
        {
            return;
        }

        if (!_pids.TryGetValue(e.Pid, out var st))
        {
            st = new PidState();
            _pids[e.Pid] = st;
        }

        if (e.Mode is "flip" or "composed")
        {
            st.Mode = e.Mode;
        }

        if (e.Kind == RawPresentKind.ModeOnly)
        {
            return;
        }

        var rank = Rank(e.Layer);

        int counting = 0;
        for (int r = 2; r >= 0; r--)
        {
            if (e.QpcMs - st.Last[r] <= WindowMs)
            {
                counting = r;
                break;
            }
        }
        if (counting < 2 && e.Kind == RawPresentKind.Kernel)
        {
            foreach (var (pk, pv) in _pending)
            {
                if (pk.Pid == e.Pid && e.QpcMs - pv.Qpc <= 200.0) { counting = 2; break; }
            }
        }

        if (e.Kind == RawPresentKind.Start)
        {
            _pending[(e.Pid, e.ThreadId)] = (e.QpcMs, e.Swapchain);
        }
        else if (e.Kind == RawPresentKind.Stop)
        {
            if (_pending.Remove((e.Pid, e.ThreadId), out var p) && e.QpcMs - p.Qpc <= PendingMs)
            {
                if (!e.Failed) st.Last[rank] = e.QpcMs;
                if (rank >= counting)
                {
                    Frame?.Invoke(new PresentEvent(p.Qpc, e.Pid, p.Swapchain, st.Mode, !e.Failed));
                }
            }
        }
        else
        {
            if (!e.Failed) st.Last[rank] = e.QpcMs;
            if (rank >= counting)
            {
                Frame?.Invoke(new PresentEvent(e.QpcMs, e.Pid, e.Swapchain, st.Mode, !e.Failed));
            }
        }

        if (++_sincePrune >= PruneEvery)
        {
            _sincePrune = 0;
            Prune(e.QpcMs);
        }
    }

    private void Prune(double now)
    {
        List<int>? dead = null;
        foreach (var (pid, st) in _pids)
        {
            if (now - Math.Max(st.Last[0], Math.Max(st.Last[1], st.Last[2])) > WindowMs)
            {
                (dead ??= new()).Add(pid);
            }
        }

        if (dead != null)
        {
            foreach (var pid in dead)
            {
                _pids.Remove(pid);
            }
        }

        List<(int, int)>? old = null;
        foreach (var (k, v) in _pending)
        {
            if (now - v.Qpc > PendingMs)
            {
                (old ??= new()).Add(k);
            }
        }

        if (old != null)
        {
            foreach (var k in old)
            {
                _pending.Remove(k);
            }
        }
    }
}
