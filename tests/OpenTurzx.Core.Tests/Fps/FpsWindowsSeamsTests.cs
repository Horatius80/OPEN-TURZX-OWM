// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Fps.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S13 PL4 RED: thin Windows seams (process info/liveness, QPC clock, foreground). Deterministic; no windows, no focus change.
public sealed class FpsWindowsSeamsTests
{
    [Fact]
    public void OwnPid_IsAlive_AndExeNameIsFileNameOfCurrentProcess()
    {
        var p = new WindowsProcessInfo();
        int pid = Environment.ProcessId;
        Assert.True(p.IsAlive(pid));
        var expected = Path.GetFileName(Environment.ProcessPath!);
        var name = p.ExeName(pid);
        Assert.NotNull(name);
        Assert.Equal(expected, name, ignoreCase: true);
        Assert.False(name!.Contains(Path.DirectorySeparatorChar));
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(0)]
    [InlineData(-1)]
    public void ImpossiblePid_NotAlive_NoName(int pid)
    {
        var p = new WindowsProcessInfo();
        Assert.False(p.IsAlive(pid));
        Assert.Null(p.ExeName(pid));
    }

    [Fact]
    public void ProcessInfo_ImplementsBothSeams()
    {
        var p = new WindowsProcessInfo();
        Assert.IsAssignableFrom<IProcessInfo>(p);
        Assert.IsAssignableFrom<IProcessAlive>(p);
    }

    [Fact]
    public void Clock_IsMonotonic_AndMillisecondScaledLikeStopwatch()
    {
        IFpsClock c = new WindowsFpsClock();
        long sw0 = Stopwatch.GetTimestamp();
        long a = c.NowMs;
        long expected = (long)(sw0 * 1000.0 / Stopwatch.Frequency);
        long prev = a;
        for (int i = 0; i < 1000; i++)
        {
            long n = c.NowMs;
            Assert.True(n >= prev);
            prev = n;
        }
        long sw1 = Stopwatch.GetTimestamp();
        long upper = (long)(sw1 * 1000.0 / Stopwatch.Frequency);
        Assert.InRange(a, expected - 2, upper + 2);
        Assert.InRange(prev, a, upper + 2);
    }

    [Fact]
    public void Foreground_NeverThrows_FractionInUnitRange()
    {
        IForegroundInfo f = new WindowsForegroundInfo();
        var pid = f.ForegroundPid;
        var frac = f.WindowAreaFractionOfMonitor;
        _ = f.IsFullscreen;
        Assert.True(pid >= 0);
        Assert.InRange(frac, 0.0, 1.0);
        Assert.False(double.IsNaN(frac));
    }

    [Fact]
    public void EtwFactory_ProviderFacts_NoRing0_SafeModeLoaded()
    {
        using var f = new EtwTraceSessionFactory();
        Assert.False(f.Provider.RequiresRing0);
        Assert.True(f.Provider.SafeModeLoaded);
        Assert.Same(f.Pipeline, f.Presents);
        Assert.Equal(3, EtwTraceSessionFactory.ProviderNames.Length);
    }

    [Fact]
    public void EtwFactory_StopUnknownName_DoesNotThrow()
    {
        using var f = new EtwTraceSessionFactory();
        f.Stop("OpenTURZX-FPS-0-nonexistent");
        f.Stop("");
    }

    [Fact]
    public void EtwRegistry_ActiveSessionNames_ReturnsListWithoutThrowing()
    {
        var names = new EtwTraceSessionRegistry().ActiveSessionNames();
        Assert.NotNull(names);
        Assert.All(names, n => Assert.False(string.IsNullOrEmpty(n)));
    }

    [Fact]
    public void EtwRegistry_StopNonExistentName_DoesNotThrow()
    {
        var r = new EtwTraceSessionRegistry();
        r.Stop("OpenTURZX-FPS-0-nonexistent");
        r.Stop("");
        r.Stop(null!);
        Assert.DoesNotContain("OpenTURZX-FPS-0-nonexistent", r.ActiveSessionNames());
    }

    [Fact]
    public void EtwFactory_EnablePlan_PerProviderEventIds()
    {
        var plan = EtwTraceSessionFactory.EnablePlan;
        Assert.Equal(3, plan.Count);
        Assert.Equal(new[] { 42, 43, 55, 56 }, plan["Microsoft-Windows-DXGI"]!.OrderBy(x => x).ToArray());
        Assert.Equal(new[] { 171, 184, 215 }, plan["Microsoft-Windows-DxgKrnl"]!.OrderBy(x => x).ToArray());
        Assert.Null(plan["Microsoft-Windows-D3D9"]);
        foreach (var n in EtwTraceSessionFactory.ProviderNames)
        {
            Assert.True(plan.ContainsKey(n));
        }
    }

    [Theory]
    [InlineData("Microsoft-Windows-DXGI", 42, true)]
    [InlineData("Microsoft-Windows-DXGI", 99, false)]
    [InlineData("Microsoft-Windows-DxgKrnl", 215, true)]
    [InlineData("Microsoft-Windows-DxgKrnl", 1, false)]
    [InlineData("Microsoft-Windows-D3D9", 12345, true)]
    [InlineData("Other-Provider", 42, false)]
    public void EtwFactory_IsWanted_ChecksPlan(string provider, int id, bool expected)
    {
        Assert.Equal(expected, EtwTraceSessionFactory.IsWanted(provider, id));
    }

    [Fact]
    public void EtwFactory_Dispose_NeverStarted_DoesNotThrow_AndIsIdempotent()
    {
        var f = new EtwTraceSessionFactory();
        Assert.IsAssignableFrom<IDisposable>(f);
        f.Dispose();
        f.Dispose();
    }

    // S13 review Minor #6: seam events are real; handler exceptions never escape.
    [Fact]
    public void EtwFactory_SeamEvents_DeliverValues()
    {
        using var f = new EtwTraceSessionFactory();
        ITraceSessionFactory seam = f;
        long lost = 0;
        string? ended = null;
        seam.EventsLost += d => lost += d;
        seam.SessionEnded += n => ended = n;
        f.RaiseEventsLost(7);
        f.RaiseSessionEnded("OpenTURZX-FPS-x");
        Assert.Equal(7, lost);
        Assert.Equal("OpenTURZX-FPS-x", ended);
    }

    [Fact]
    public void EtwFactory_SeamEvents_UnsubscribeStopsDelivery_AndHandlerExceptionsDoNotEscape()
    {
        using var f = new EtwTraceSessionFactory();
        ITraceSessionFactory seam = f;
        int calls = 0;
        Action<long> h = _ => calls++;
        seam.EventsLost += h;
        seam.EventsLost -= h;
        f.RaiseEventsLost(1);
        Assert.Equal(0, calls);
        seam.EventsLost += _ => throw new InvalidOperationException("boom");
        seam.SessionEnded += _ => throw new InvalidOperationException("boom");
        var ex = Record.Exception(() => { f.RaiseEventsLost(1); f.RaiseSessionEnded("n"); });
        Assert.Null(ex);
        int after = 0;
        seam.SessionEnded += _ => after++;
        f.RaiseSessionEnded("n");
        Assert.Equal(1, after);
    }
}
