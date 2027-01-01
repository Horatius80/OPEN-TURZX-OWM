// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Fps;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// T1242: hours of present events of many programs must not pile up samples or exe name lookups.
public sealed class FpsTargetMemoryTests
{
    private sealed class CountingProcesses : IProcessInfo
    {
        public Dictionary<int, string?> Names { get; } = new();
        public Dictionary<int, int> Asked { get; } = new();

        public string? ExeName(int pid)
        {
            Asked[pid] = Asked.GetValueOrDefault(pid) + 1;
            return Names.GetValueOrDefault(pid);
        }

        public bool IsAlive(int pid) => Names.ContainsKey(pid);
    }

    private sealed class Foreground : IForegroundInfo
    {
        public int ForegroundPid => 100;
        public double WindowAreaFractionOfMonitor => 1.0;
        public bool IsFullscreen => true;
    }

    private readonly CountingProcesses _procs = new();
    private readonly FpsTargetSelector _selector;

    public FpsTargetMemoryTests()
    {
        _procs.Names[100] = "game.exe";
        _selector = new FpsTargetSelector(new FpsTargetOptions(), _procs, new Foreground());
    }

    // One present every 10 ms (100 fps) after fromMs up to toMs, Select every 500 ms.
    private FpsTargetResult Run(int pid, int fromMs, int toMs)
    {
        FpsTargetResult last = _selector.Select(fromMs);
        for (int t = fromMs + 10; t <= toMs; t += 10)
        {
            _selector.Observe(new PresentEvent(t, pid, 1, "flip"));
            if (t % 500 == 0) last = _selector.Select(t);
        }
        return last;
    }

    [Fact]
    public void LongRun_KeepsOnlyTheRecentSamples_AndTheSameFps()
    {
        var result = Run(100, 0, 100_000);
        Assert.InRange(_selector.SampleCount, 100, 202);
        Assert.Equal("game.exe", result.Target);
        Assert.InRange(result.Fps, 99.9, 100.1);
    }

    [Fact]
    public void SilentProcess_IsForgottenAfter60Seconds()
    {
        Run(100, 0, 1000);
        _selector.Select(30_000);
        Assert.Equal(1, _selector.SampleCount);
        _selector.Select(61_500);
        Assert.Equal(0, _selector.SampleCount);
    }

    [Fact]
    public void ExeName_IsAskedOnce_AndAgainAfterTheProcessWasForgotten()
    {
        Run(100, 0, 10_000);
        Assert.Equal(1, _procs.Asked[100]);

        _procs.Names[100] = "other.exe";
        _selector.Select(80_000);
        var result = Run(100, 80_000, 82_000);
        Assert.Equal("other.exe", result.Target);
        Assert.Equal(2, _procs.Asked[100]);
    }

    [Fact]
    public void ProcessEnded_DropsTheCachedName()
    {
        Run(100, 0, 2000);
        _selector.ProcessEnded(100);
        _procs.Names[100] = "other.exe";
        Assert.Equal("other.exe", Run(100, 2000, 4000).Target);
    }

    [Fact]
    public void UnknownName_IsAskedAgain()
    {
        _procs.Names[100] = null;
        Assert.Equal("pid:100", Run(100, 0, 1000).Target);
        _procs.Names[100] = "game.exe";
        Assert.Equal("game.exe", Run(100, 1000, 2000).Target);
    }
}
