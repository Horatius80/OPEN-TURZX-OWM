// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Fps;

// S13 sec 4.1-4.2 metrics calculator. RED stub: signatures only, behaviour not implemented yet.
// One FpsWindow per present stream. Output reuses the telemetry FpsSample (feeds IFpsSource); no duplicate type.
// Compute returns EtwAvailable=true, SessionRunning=true, Target=null (target selection is S13 sec 3).

// One present event from the ETW stream (S13 sec 7 fake IFrameSource shape). QpcMs already in ms.
// Displayed=false: present not shown on screen (S13 4.2 excludes it from metrics). Replaces the "not-displayed" Mode convention.
public sealed record PresentEvent(double QpcMs, int Pid, long Swapchain, string Mode, bool Displayed = true);

public sealed class FpsWindow
{
    private const double GapMs = 2000.0;
    private double[] _t = new double[256];
    private string[] _m = new string[256];
    private int _head;
    private int _count;
    private double[] _scratch = new double[256];

    public FpsWindow(int windowMs = 1000, int lowWindowMs = 10000)
    {
        WindowMs = windowMs;
        LowWindowMs = lowWindowMs;
    }

    // fps.windowMs (S13 4.1): default 1000, range 250..5000.
    public int WindowMs { get; }

    // fps.lowWindowMs (S13 4.2): default 10000, range 1000..60000.
    public int LowWindowMs { get; }

    private int Cap => _t.Length;

    public void Add(PresentEvent e)
    {
        if (!e.Displayed)
        {
            return; // S13 4.2: not displayed presents are excluded
        }

        if (_count == Cap)
        {
            Grow();
        }

        int idx = (_head + _count) % Cap;
        _t[idx] = e.QpcMs;
        _m[idx] = e.Mode;
        _count++;

        double keep = e.QpcMs - Math.Max(WindowMs, LowWindowMs) - 1.0;
        while (_count > 0 && _t[_head] <= keep)
        {
            _head = (_head + 1) % Cap;
            _count--;
        }
    }

    public void Clear()
    {
        _head = 0;
        _count = 0;
    }

    private void Grow()
    {
        var nt = new double[Cap * 2];
        var nm = new string[Cap * 2];
        for (int i = 0; i < _count; i++)
        {
            int j = (_head + i) % Cap;
            nt[i] = _t[j];
            nm[i] = _m[j];
        }

        _t = nt;
        _m = nm;
        _head = 0;
    }

    public FpsSample Compute(double nowMs)
    {
        int n = 0;
        double first = 0, last = 0, sum = 0;
        string? mode = null;
        double prev = 0;
        int ftCount = 0;
        // ETW real-time sessions flush on a 1 s timer; anchor the rolling window to the latest recent frame
        // (when within GapMs) so normal 1 s batch delivery never drops FPS to 0 between flushes.
        double latest = double.NegativeInfinity;
        for (int i = _count - 1; i >= 0; i--)
        {
            double t = _t[(_head + i) % Cap];
            if (t <= nowMs) { latest = t; break; }
        }
        double effectiveNow = (latest > double.NegativeInfinity && nowMs - latest <= 1500.0) ? latest : nowMs;
        double lowStart = effectiveNow - LowWindowMs;
        double winStart = effectiveNow - WindowMs;
        if (_scratch.Length < _count)
        {
            _scratch = new double[_count];
        }

        bool havePrevLow = false;
        for (int i = 0; i < _count; i++)
        {
            int j = (_head + i) % Cap;
            double t = _t[j];
            if (t > nowMs)
            {
                break;
            }

            if (t > lowStart)
            {
                if (havePrevLow && t - prev <= GapMs)
                {
                    _scratch[ftCount++] = t - prev;
                }
            }

            if (t > winStart)
            {
                if (n == 0)
                {
                    first = t;
                }
                else if (t - prev <= GapMs)
                {
                    sum += t - prev;
                }
                else
                {
                    // gap: contributes no frametime
                }

                n++;
                last = t;
                mode = _m[j];
            }

            prev = t;
            havePrevLow = t > lowStart;
        }

        if (mode is not ("flip" or "composed"))
        {
            mode = null;
        }

        double fps = 0;
        double? ft = null;
        if (n >= 2 && last > first)
        {
            fps = Math.Min(1000.0, (n - 1) / (last - first) * 1000.0);
        }

        // window frametimes: recount consecutive non-gap frames
        int wc = 0;
        double wsum = 0;
        double p = 0;
        bool hp = false;
        for (int i = 0; i < _count; i++)
        {
            double t = _t[(_head + i) % Cap];
            if (t > nowMs)
            {
                break;
            }

            if (t > winStart)
            {
                if (hp && t - p <= GapMs)
                {
                    wsum += t - p;
                    wc++;
                }

                p = t;
                hp = true;
            }
        }

        if (wc > 0)
        {
            ft = wsum / wc;
        }

        double? low1 = null;
        if (ftCount >= 2)
        {
            Array.Sort(_scratch, 0, ftCount);
            int rank = (int)Math.Ceiling(0.99 * ftCount);
            double p99 = _scratch[Math.Clamp(rank, 1, ftCount) - 1];
            low1 = p99 <= 0 ? 1000.0 : Math.Min(1000.0, 1000.0 / p99);
        }

        _ = sum;
        return new FpsSample(true, true, mode, null, fps, low1, ft);
    }

    // Number of present timestamps in (nowMs - WindowMs, nowMs] (S13 4.1 sample set).
    public int PresentsInWindow(double nowMs)
    {
        int c = 0;
        double ws = nowMs - WindowMs;
        for (int i = 0; i < _count; i++)
        {
            double t = _t[(_head + i) % Cap];
            if (t > ws && t <= nowMs)
            {
                c++;
            }
        }

        return c;
    }
}
