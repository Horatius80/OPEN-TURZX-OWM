// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Fps;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S13 sec 9 PL1 RED: PresentPipeline pairing, layer ranking, gap rules, ignore list.
// Fake RawPresent input with explicit QPC timestamps; no ETW; headless.
public sealed class PresentPipelineTests
{
    private const int Pid = 4242;
    private const long Sc = 1;

    private static RawPresent UserStart(double t, int tid = 1, long sc = Sc, int pid = Pid) =>
        new(PresentLayer.Dxgi, t, pid, tid, sc, RawPresentKind.Start);

    private static RawPresent UserStop(double t, int tid = 1, long sc = Sc, int pid = Pid, bool failed = false) =>
        new(PresentLayer.Dxgi, t, pid, tid, sc, RawPresentKind.Stop, null, failed);

    private static RawPresent Kernel(PresentLayer layer, double t, int pid = Pid, string? mode = null) =>
        new(layer, t, pid, 0, Sc, RawPresentKind.Kernel, mode);

    private static List<PresentEvent> Run(IEnumerable<RawPresent> events, Action<PresentPipeline>? configure = null)
    {
        var pipeline = new PresentPipeline();
        configure?.Invoke(pipeline);
        var output = new List<PresentEvent>();
        pipeline.Frame += output.Add;
        foreach (var e in events)
        {
            pipeline.Push(e);
        }

        return output;
    }

    [Fact]
    public void UserPair_EmitsStartQpcAndSwapchain_WithUnknownModeWhenNoneReported()
    {
        var output = Run(new[] { UserStart(100.0), UserStop(116.7) });

        var e = Assert.Single(output);
        Assert.Equal(100.0, e.QpcMs);
        Assert.Equal(Pid, e.Pid);
        Assert.Equal(Sc, e.Swapchain);
        Assert.True(e.Displayed);
        Assert.Equal("unknown", e.Mode);
    }

    [Fact]
    public void PerThreadPairing_MatchesEachStopToItsOwnThreadStart()
    {
        // Thread 1 (swapchain 11) starts at 0; thread 2 (swapchain 22) starts at 1 and stops first.
        var output = Run(new[]
        {
            UserStart(0.0, tid: 1, sc: 11),
            UserStart(1.0, tid: 2, sc: 22),
            UserStop(5.0, tid: 2, sc: 22),
            UserStop(9.0, tid: 1, sc: 11),
        });

        Assert.Equal(2, output.Count);
        Assert.Equal(new[] { 1.0, 0.0 }, output.Select(e => e.QpcMs).ToArray());
        Assert.Equal(new long[] { 22, 11 }, output.Select(e => e.Swapchain).ToArray());
    }

    [Fact]
    public void StopWithoutStart_IsIgnored()
    {
        // Lone Stop at 0 must produce nothing; the following valid pair must produce exactly one event.
        var output = Run(new[]
        {
            UserStop(0.0),
            UserStart(10.0),
            UserStop(20.0),
        });

        var e = Assert.Single(output);
        Assert.Equal(10.0, e.QpcMs);
    }

    [Fact]
    public void PendingStartOlderThan1000Ms_IsDiscarded()
    {
        // Start at 0, Stop at 1500 (1500 ms later) finds no pending Start; the pair at 1600/1610 counts.
        var output = Run(new[]
        {
            UserStart(0.0),
            UserStop(1500.0),
            UserStart(1600.0),
            UserStop(1610.0),
        });

        var e = Assert.Single(output);
        Assert.Equal(1600.0, e.QpcMs);
    }

    [Fact]
    public void FailedStop_EmitsEventWithDisplayedFalse()
    {
        var output = Run(new[] { UserStart(0.0), UserStop(16.0, failed: true) });

        var e = Assert.Single(output);
        Assert.Equal(0.0, e.QpcMs);
        Assert.False(e.Displayed);
    }

    [Fact]
    public void DxgiPresent_SuppressesSamePidDxgKrnlCounting_ButAttachesKernelMode()
    {
        // Kernel events of the same pid arrive while the user layer is active: they must not add frames,
        // but their Mode "flip" must be attached to the single user-layer frame.
        var output = Run(new[]
        {
            UserStart(100.0),
            Kernel(PresentLayer.DxgKrnl, 105.0, mode: "flip"),
            Kernel(PresentLayer.DxgKrnl, 110.0, mode: "flip"),
            UserStop(116.0),
        });

        var e = Assert.Single(output);
        Assert.Equal(100.0, e.QpcMs);
        Assert.Equal("flip", e.Mode);
    }

    [Fact]
    public void KernelOnlyPid_CountsKernelEvents_AsFrames()
    {
        // Vulkan/OpenGL path: no user-layer events, every DxgKrnl present is one frame.
        var output = Run(new[]
        {
            Kernel(PresentLayer.DxgKrnl, 0.0, mode: "flip"),
            Kernel(PresentLayer.DxgKrnl, 16.7, mode: "flip"),
            Kernel(PresentLayer.DxgKrnl, 33.4, mode: "flip"),
        });

        Assert.Equal(3, output.Count);
        Assert.Equal(new[] { 0.0, 16.7, 33.4 }, output.Select(e => e.QpcMs).ToArray());
        Assert.All(output, e => Assert.Equal(Pid, e.Pid));
    }

    [Fact]
    public void KernelLayer_CountsAgain_After2000MsWithoutUserEvents()
    {
        // User pair ends at 10. Kernel at 500 is inside the 2000 ms window (suppressed);
        // kernel at 2100 is 2090 ms after the last user event (counts).
        var output = Run(new[]
        {
            UserStart(0.0),
            UserStop(10.0),
            Kernel(PresentLayer.DxgKrnl, 500.0),
            Kernel(PresentLayer.DxgKrnl, 2100.0),
        });

        Assert.Equal(2, output.Count);
        Assert.Equal(new[] { 0.0, 2100.0 }, output.Select(e => e.QpcMs).ToArray());
    }

    [Fact]
    public void Win32k_OutranksDxgKrnl_OnlyWin32kCountsFrames()
    {
        // Interleaved Win32k (0, 16, 32) and DxgKrnl (0.5, 16.5, 32.5) of the same pid: only Win32k frames count.
        var output = Run(new[]
        {
            Kernel(PresentLayer.Win32k, 0.0),
            Kernel(PresentLayer.DxgKrnl, 0.5),
            Kernel(PresentLayer.Win32k, 16.0),
            Kernel(PresentLayer.DxgKrnl, 16.5),
            Kernel(PresentLayer.Win32k, 32.0),
            Kernel(PresentLayer.DxgKrnl, 32.5),
        });

        Assert.Equal(3, output.Count);
        Assert.Equal(new[] { 0.0, 16.0, 32.0 }, output.Select(e => e.QpcMs).ToArray());
    }

    [Fact]
    public void IgnorePids_DropsEventsOfIgnoredPids()
    {
        // Pid 77 is ignored (user pair and kernel event); pid 88 user pair must still emit exactly one event.
        var output = Run(new[]
        {
            UserStart(0.0, pid: 77),
            UserStop(10.0, pid: 77),
            Kernel(PresentLayer.DxgKrnl, 20.0, pid: 77),
            UserStart(30.0, pid: 88, sc: 2),
            UserStop(40.0, pid: 88, sc: 2),
        }, p => p.IgnorePids = new HashSet<int> { 77 });

        var e = Assert.Single(output);
        Assert.Equal(88, e.Pid);
        Assert.Equal(30.0, e.QpcMs);
    }

    [Fact]
    public void ModeOnly_UpdatesPidMode_ButNeverEmitsOrChangesCountingLayer()
    {
        // Win32k ModeOnly "flip" at 0 must neither emit a frame nor make Win32k the counting layer
        // (which would suppress the DxgKrnl frames at 10 and 26.7). Both DxgKrnl frames count, carrying "flip".
        var output = Run(new[]
        {
            new RawPresent(PresentLayer.Win32k, 0.0, Pid, 0, Sc, RawPresentKind.ModeOnly, "flip"),
            new RawPresent(PresentLayer.DxgKrnl, 10.0, Pid, 0, Sc, RawPresentKind.Kernel),
            new RawPresent(PresentLayer.DxgKrnl, 26.7, Pid, 0, Sc, RawPresentKind.Kernel),
        });

        Assert.Equal(2, output.Count);
        Assert.Equal(new[] { 10.0, 26.7 }, output.Select(e => e.QpcMs).ToArray());
        Assert.All(output, e => Assert.Equal("flip", e.Mode));
    }
}
