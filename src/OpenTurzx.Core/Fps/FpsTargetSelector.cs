// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Fps;

// S13 sec 3 target selection.

public enum FpsMode
{
    Auto,
    Pin,
    Off,
}

// Settings (S13 3.2 / 3.3): fps.mode, pinned exe, fps.ignoreBrowsers, own pid, user ignore list (S08).
public sealed record FpsTargetOptions(
    FpsMode Mode = FpsMode.Auto,
    string? PinnedExe = null,
    bool IgnoreBrowsers = true,
    int OwnPid = 0,
    IReadOnlyCollection<string>? UserIgnore = null);

// Seam for pid -> exe name (S13 3.1) and liveness. Null name = unknown (pid shows as "pid:<n>").
public interface IProcessInfo
{
    string? ExeName(int pid);
    bool IsAlive(int pid);
}

// Seam for foreground window (S13 3.1, user32 only). AreaFraction = window rect area / monitor area.
public interface IForegroundInfo
{
    int ForegroundPid { get; }
    double WindowAreaFractionOfMonitor { get; }
    bool IsFullscreen { get; }
}

// Target = exe name, "" when no target. Pid/Swapchain null when no target.
public sealed record FpsTargetResult(int? Pid, long? Swapchain, string Target, double Fps);

public sealed class FpsTargetSelector
{
    public FpsTargetSelector(FpsTargetOptions options, IProcessInfo processes, IForegroundInfo foreground)
    {
        Options = options;
        Processes = processes;
        Foreground = foreground;
    }

    // Settable for runtime settings changes; EtwFpsSource.SetOptions serialises it with Observe/Select under its lock.
    public FpsTargetOptions Options { get; set; }
    public IProcessInfo Processes { get; }
    public IForegroundInfo Foreground { get; }

    private const double SilenceMs = 2000.0;
    private const double StableMs = 1000.0;
    private const double ForgetMs = 60000.0;
    private const double Eps = 1e-6;

    private static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm.exe", "explorer.exe", "ShellExperienceHost.exe", "SearchHost.exe", "StartMenuExperienceHost.exe",
        "TextInputHost.exe", "ApplicationFrameHost.exe", "LockApp.exe", "csrss.exe", "winlogon.exe",
    };

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe",
    };

    // S13 browser list, shared with the helper-path target rule (HLP-I7b).
    public static bool IsBrowserExe(string? name) => name != null && Browsers.Contains(name);

    private readonly Dictionary<int, Dictionary<long, List<double>>> _frames = new();
    private readonly Dictionary<int, long> _stream = new();
    private readonly Dictionary<int, string> _names = new();
    private int? _current;
    private int? _pending;
    private double _pendingSince;

    // Feed one present event (ETW).
    public void Observe(PresentEvent e)
    {
        if (!_frames.TryGetValue(e.Pid, out var chains))
        {
            chains = new Dictionary<long, List<double>>();
            _frames[e.Pid] = chains;
        }
        if (!chains.TryGetValue(e.Swapchain, out var list))
        {
            list = new List<double>();
            chains[e.Swapchain] = list;
        }
        list.Add(e.QpcMs);
        if (list.Count > 20000)
        {
            list.RemoveRange(0, 10000);
        }
    }

    // Game-exit / process-end event (S13 4.4, F13).
    public void ProcessEnded(int pid)
    {
        Forget(pid);
        if (_current == pid)
        {
            _current = null;
        }
        if (_pending == pid)
        {
            _pending = null;
        }
    }

    internal int SampleCount
    {
        get
        {
            int n = 0;
            foreach (var chains in _frames.Values)
                foreach (var list in chains.Values)
                    n += list.Count;
            return n;
        }
    }

    private void Forget(int pid)
    {
        _frames.Remove(pid);
        _stream.Remove(pid);
        _names.Remove(pid);
    }

    // An unknown name is not kept, so it is asked for again.
    private string? NameOf(int pid)
    {
        if (_names.TryGetValue(pid, out var known)) return known;
        var name = Processes.ExeName(pid);
        if (name != null) _names[pid] = name;
        return name;
    }

    // Samples older than the silence limit no longer change any result; the newest one stays to measure the silence.
    private void DropOld(double now)
    {
        foreach (var pid in new List<int>(_frames.Keys))
        {
            var chains = _frames[pid];
            foreach (var id in new List<long>(chains.Keys))
            {
                var list = chains[id];
                if (now - list[^1] > ForgetMs)
                {
                    chains.Remove(id);
                    continue;
                }
                int old = 0;
                while (old < list.Count - 1 && list[old] < now - SilenceMs) old++;
                list.RemoveRange(0, old);
            }
            if (chains.Count == 0) Forget(pid);
        }
    }

    private double LastPresent(int pid, double now)
    {
        double last = double.NegativeInfinity;
        if (_frames.TryGetValue(pid, out var chains))
        {
            foreach (var list in chains.Values)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (list[i] <= now)
                    {
                        if (list[i] > last)
                        {
                            last = list[i];
                        }
                        break;
                    }
                }
            }
        }
        return last;
    }

    private bool Presenting(int pid, double now) => now - LastPresent(pid, now) < SilenceMs - Eps;

    private bool Ignored(int pid, string? name, bool pin)
    {
        if (Options.OwnPid != 0 && pid == Options.OwnPid)
        {
            return true;
        }
        if (name == null)
        {
            return false;
        }
        if (BuiltIn.Contains(name))
        {
            return true;
        }
        if (Options.UserIgnore != null)
        {
            foreach (var u in Options.UserIgnore)
            {
                if (string.Equals(u, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return !pin && Options.IgnoreBrowsers && Browsers.Contains(name);
    }

    private static double Rate(List<double> list, double now)
    {
        int n = 0;
        double first = double.PositiveInfinity, last = double.NegativeInfinity;
        foreach (var t in list)
        {
            if (t <= now && t > now - 1000.0 + Eps)
            {
                n++;
                if (t < first) { first = t; }
                if (t > last) { last = t; }
            }
        }
        return n < 2 || last <= first ? 0.0 : (n - 1) * 1000.0 / (last - first);
    }

    private FpsTargetResult Report(int pid, double now)
    {
        var rates = new Dictionary<long, double>();
        double best = 0;
        long bestId = 0;
        bool any = false;
        foreach (var kv in _frames[pid])
        {
            double r = Rate(kv.Value, now);
            rates[kv.Key] = r;
            if (!any || r > best)
            {
                best = r;
                bestId = kv.Key;
                any = true;
            }
        }
        // Streams below 5 Hz are dropped when another stream is above 20 Hz.
        if (best > 20.0)
        {
            foreach (var k in new List<long>(rates.Keys))
            {
                if (rates[k] < 5.0)
                {
                    rates.Remove(k);
                }
            }
        }
        long chosen = bestId;
        if (_stream.TryGetValue(pid, out var prev) && rates.TryGetValue(prev, out var pr) && pr > 0 && pr * 1.2 >= best)
        {
            chosen = prev;
        }
        _stream[pid] = chosen;
        string name = NameOf(pid) ?? ("pid:" + pid);
        return new FpsTargetResult(pid, chosen, name, rates.TryGetValue(chosen, out var fps) ? fps : 0.0);
    }

    // Re-evaluate at nowMs (injectable clock).
    public FpsTargetResult Select(double nowMs)
    {
        var none = new FpsTargetResult(null, null, string.Empty, 0.0);
        DropOld(nowMs);
        if (Options.Mode == FpsMode.Off)
        {
            _current = null;
            return none;
        }

        var cands = new List<int>();
        foreach (var pid in _frames.Keys)
        {
            if (Presenting(pid, nowMs))
            {
                cands.Add(pid);
            }
        }

        if (Options.Mode == FpsMode.Pin)
        {
            int? pick = null;
            double bestLast = double.NegativeInfinity;
            if (!string.IsNullOrEmpty(Options.PinnedExe))
            {
                foreach (var pid in cands)
                {
                    var name = NameOf(pid);
                    if (name == null || !string.Equals(name, Options.PinnedExe, StringComparison.OrdinalIgnoreCase)
                        || Ignored(pid, name, true))
                    {
                        continue;
                    }
                    double l = LastPresent(pid, nowMs);
                    if (l > bestLast)
                    {
                        bestLast = l;
                        pick = pid;
                    }
                }
            }
            _current = pick;
            return pick is int p ? Report(p, nowMs) : none;
        }

        cands.RemoveAll(pid => Ignored(pid, NameOf(pid), false));

        // Foreground pid covering the monitor (fullscreen or >= 98%) and the plain foreground rule both pick the
        // foreground pid when it presents; otherwise no new desired target.
        int? desired = null;
        int fg = Foreground.ForegroundPid;
        if (cands.Contains(fg))
        {
            desired = fg;
        }

        bool currentOk = _current is int c && cands.Contains(c);
        if (!currentOk)
        {
            _current = desired;
            _pending = null;
        }
        else if (desired == null || desired == _current)
        {
            _pending = null;
        }
        else
        {
            if (_pending != desired)
            {
                _pending = desired;
                _pendingSince = nowMs;
            }
            if (nowMs - _pendingSince >= StableMs - Eps)
            {
                _current = desired;
                _pending = null;
            }
        }

        return _current is int t ? Report(t, nowMs) : none;
    }
}
