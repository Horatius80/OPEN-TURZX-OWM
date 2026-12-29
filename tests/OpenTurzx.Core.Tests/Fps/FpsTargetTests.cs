// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Fps;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S13 sec 7 RED: F07-F13 (exact numbers from the spec text, sec 3 target selection).
// Fake process list, foreground provider and present events with explicit timestamps; no real ETW, no real processes.
public sealed class FpsTargetTests
{
    private const int OwnPid = 777;

    private sealed class FakeProcesses : IProcessInfo
    {
        private readonly Dictionary<int, string> _names = new();

        public FakeProcesses With(int pid, string name)
        {
            _names[pid] = name;
            return this;
        }

        public void Exit(int pid) => _names.Remove(pid);

        public string? ExeName(int pid) => _names.TryGetValue(pid, out var n) ? n : null;

        public bool IsAlive(int pid) => _names.ContainsKey(pid);
    }

    private sealed class FakeForeground : IForegroundInfo
    {
        public FakeForeground(int pid, double area, bool fullscreen)
        {
            Set(pid, area, fullscreen);
        }

        public void Set(int pid, double area, bool fullscreen)
        {
            ForegroundPid = pid;
            WindowAreaFractionOfMonitor = area;
            IsFullscreen = fullscreen;
        }

        public int ForegroundPid { get; private set; }
        public double WindowAreaFractionOfMonitor { get; private set; }
        public bool IsFullscreen { get; private set; }
    }

    // Presents at hz from fromMs up to and including toMs (explicit timestamps).
    private static void Feed(FpsTargetSelector s, int pid, long swapchain, double fromMs, double toMs, double hz)
    {
        double step = 1000.0 / hz;
        for (double t = fromMs; t <= toMs + 1e-9; t += step)
        {
            s.Observe(new PresentEvent(t, pid, swapchain, "flip"));
        }
    }

    private static FpsTargetSelector Make(FpsTargetOptions? options, FakeProcesses procs, FakeForeground fg) =>
        new(options ?? new FpsTargetOptions(), procs, fg);

    private static void AssertTarget(FpsTargetResult r, int? pid, string target)
    {
        Assert.Equal<int?>(pid, r.Pid);
        Assert.Equal(target, r.Target, ignoreCase: true);
    }

    [Fact]
    public void F07_Swapchains_ReportHighestStream_NeverSums_NoFlapOnSmallDifference()
    {
        var procs = new FakeProcesses().With(100, "game.exe");

        // A at 60 Hz (swapchain 1) plus B at 2 Hz (swapchain 2) -> 60.
        var fg = new FakeForeground(100, 1.0, true);
        var s = Make(null, procs, fg);
        Feed(s, 100, 1, 0, 2000, 60.0);
        Feed(s, 100, 2, 0, 2000, 2.0);
        var r = s.Select(2000);
        Assert.Equal<long?>(1, r.Swapchain);
        Assert.InRange(r.Fps, 59.9, 60.1);

        // Two streams 60 and 30 -> 60, never 90 (swapchain 3 at 30 Hz).
        var s2 = Make(null, procs, new FakeForeground(100, 1.0, true));
        Feed(s2, 100, 1, 0, 2000, 60.0);
        Feed(s2, 100, 3, 0, 2000, 30.0);
        var r2 = s2.Select(2000);
        Assert.Equal<long?>(1, r2.Swapchain);
        Assert.InRange(r2.Fps, 59.9, 60.1);

        // 60 vs 58 (swapchain 4) does not flap: every sample 2000..3000 ms stays on swapchain 1 at ~60.
        var s3 = Make(null, procs, new FakeForeground(100, 1.0, true));
        Feed(s3, 100, 1, 0, 3000, 60.0);
        Feed(s3, 100, 4, 0, 3000, 58.0);
        for (double now = 2000; now <= 3000; now += 100)
        {
            var r3 = s3.Select(now);
            Assert.Equal<long?>(1, r3.Swapchain);
            Assert.InRange(r3.Fps, 59.9, 60.1);
        }
    }

    [Fact]
    public void F08_AutoSelect_ForegroundCoveringMonitor_Wins_BorderlessAt98Selects_90WithoutFullscreenFallsToForegroundRule()
    {
        var procs = new FakeProcesses().With(100, "a.exe").With(200, "b.exe").With(300, "c.exe");

        // Three pids presenting; only pid 200 is foreground and covers the monitor -> 200.
        var s1 = Make(null, procs, new FakeForeground(200, 1.0, true));
        Feed(s1, 100, 1, 0, 2000, 60.0);
        Feed(s1, 200, 1, 0, 2000, 60.0);
        Feed(s1, 300, 1, 0, 2000, 60.0);
        AssertTarget(s1.Select(2000), 200, "b.exe");

        // Borderless at 98% area (no fullscreen flag) selects the foreground pid.
        var s2 = Make(null, procs, new FakeForeground(200, 0.98, false));
        Feed(s2, 100, 1, 0, 2000, 60.0);
        Feed(s2, 200, 1, 0, 2000, 60.0);
        AssertTarget(s2.Select(2000), 200, "b.exe");

        // 90% area without fullscreen falls to the foreground rule: foreground pid 300 presents -> 300.
        var s3 = Make(null, procs, new FakeForeground(300, 0.90, false));
        Feed(s3, 100, 1, 0, 2000, 60.0);
        Feed(s3, 300, 1, 0, 2000, 60.0);
        AssertTarget(s3.Select(2000), 300, "c.exe");

        // 97% area, foreground pid 400 not presenting: the presenting pid 100 is NOT selected -> no target.
        var s4 = Make(null, procs, new FakeForeground(400, 0.97, false));
        Feed(s4, 100, 1, 0, 2000, 60.0);
        AssertTarget(s4.Select(2000), null, string.Empty);
    }

    [Fact]
    public void F09_Hysteresis_NewCandidateNeedsOneSecond_CurrentSilentTwoSecondsSwitchesImmediately()
    {
        var procs = new FakeProcesses().With(100, "a.exe").With(200, "b.exe");

        // Stable new candidate: target 100 keeps at +0.5 s, switches at +1.0 s.
        var fg = new FakeForeground(100, 1.0, true);
        var s1 = Make(null, procs, fg);
        Feed(s1, 100, 1, 0, 3000, 60.0);
        Feed(s1, 200, 1, 0, 3000, 60.0);
        AssertTarget(s1.Select(1500), 100, "a.exe");
        fg.Set(200, 1.0, true);
        AssertTarget(s1.Select(2000), 100, "a.exe");
        AssertTarget(s1.Select(2500), 100, "a.exe");
        AssertTarget(s1.Select(3000), 200, "b.exe");

        // Current target 100 silent from 500 ms; candidate 200 starts at 2400 ms.
        // At 2400 (silence 1.9 s) old target kept; at 2500 (silence 2.0 s) switches immediately, stable only 0.1 s.
        var procs2 = new FakeProcesses().With(100, "a.exe").With(200, "b.exe");
        var fg2 = new FakeForeground(100, 1.0, true);
        var s2 = Make(null, procs2, fg2);
        Feed(s2, 100, 1, 0, 500, 60.0);
        Feed(s2, 200, 1, 2400, 3000, 60.0);
        AssertTarget(s2.Select(500), 100, "a.exe");
        fg2.Set(200, 1.0, true);
        AssertTarget(s2.Select(2400), 100, "a.exe");
        AssertTarget(s2.Select(2500), 200, "b.exe");

        // Control: same timing but target 100 keeps presenting -> no switch at 2500 (only 0.1 s stable).
        var procs3 = new FakeProcesses().With(100, "a.exe").With(200, "b.exe");
        var fg3 = new FakeForeground(100, 1.0, true);
        var s3 = Make(null, procs3, fg3);
        Feed(s3, 100, 1, 0, 3000, 60.0);
        Feed(s3, 200, 1, 2400, 3000, 60.0);
        AssertTarget(s3.Select(2400), 100, "a.exe");
        fg3.Set(200, 1.0, true);
        AssertTarget(s3.Select(2500), 100, "a.exe");
    }

    [Fact]
    public void F10_Pin_ExeNameAnyCase_SelectedWhileNotForeground_AbsentGivesZeroAndEmptyTarget()
    {
        var procs = new FakeProcesses().With(100, "GAME.EXE").With(200, "other.exe");
        var pin = new FpsTargetOptions(Mode: FpsMode.Pin, PinnedExe: "game.exe");

        // Pinned game presents but is not foreground; foreground is other.exe -> pinned game selected.
        var s1 = Make(pin, procs, new FakeForeground(200, 1.0, true));
        Feed(s1, 100, 1, 0, 2000, 60.0);
        Feed(s1, 200, 1, 0, 2000, 60.0);
        AssertTarget(s1.Select(2000), 100, "GAME.EXE");

        // Pinned exe not running (no presenting pid for it) -> fps 0, target "".
        var s2 = Make(pin, procs, new FakeForeground(200, 1.0, true));
        Feed(s2, 200, 1, 0, 2000, 60.0);
        var r2 = s2.Select(2000);
        Assert.Equal(0.0, r2.Fps);
        AssertTarget(r2, null, string.Empty);
    }

    [Fact]
    public void F11_IgnoreList_DwmExplorerOwnPid_NeverSelected_BrowserFlagControlsAutoOnly()
    {
        // dwm.exe as sole presenter and foreground -> never selected.
        var p1 = new FakeProcesses().With(900, "dwm.exe");
        var s1 = Make(null, p1, new FakeForeground(900, 1.0, true));
        Feed(s1, 900, 1, 0, 2000, 60.0);
        var r1 = s1.Select(2000);
        Assert.Equal(0.0, r1.Fps);
        AssertTarget(r1, null, string.Empty);

        // Own pid as sole presenter and foreground -> never selected.
        var p2 = new FakeProcesses().With(OwnPid, "OpenTurzx.exe");
        var s2 = Make(new FpsTargetOptions(OwnPid: OwnPid), p2, new FakeForeground(OwnPid, 1.0, true));
        Feed(s2, OwnPid, 1, 0, 2000, 60.0);
        var r2 = s2.Select(2000);
        Assert.Equal(0.0, r2.Fps);
        AssertTarget(r2, null, string.Empty);

        // explorer.exe as sole presenter and foreground -> never selected.
        var p3 = new FakeProcesses().With(901, "explorer.exe");
        var s3 = Make(null, p3, new FakeForeground(901, 1.0, true));
        Feed(s3, 901, 1, 0, 2000, 60.0);
        var r3 = s3.Select(2000);
        Assert.Equal(0.0, r3.Fps);
        AssertTarget(r3, null, string.Empty);

        // Browser foreground and presenting, ignoreBrowsers true -> not selected in auto.
        var p4 = new FakeProcesses().With(950, "chrome.exe");
        var s4 = Make(new FpsTargetOptions(IgnoreBrowsers: true), p4, new FakeForeground(950, 1.0, true));
        Feed(s4, 950, 1, 0, 2000, 60.0);
        AssertTarget(s4.Select(2000), null, string.Empty);

        // Same browser, ignoreBrowsers false -> selectable.
        var s5 = Make(new FpsTargetOptions(IgnoreBrowsers: false), p4, new FakeForeground(950, 1.0, true));
        Feed(s5, 950, 1, 0, 2000, 60.0);
        AssertTarget(s5.Select(2000), 950, "chrome.exe");

        // Pinned browser allowed even with ignoreBrowsers true (pin mode, foreground is elsewhere).
        var pin = new FpsTargetOptions(Mode: FpsMode.Pin, PinnedExe: "chrome.exe", IgnoreBrowsers: true);
        var s6 = Make(pin, p4, new FakeForeground(300, 1.0, true));
        Feed(s6, 950, 1, 0, 2000, 60.0);
        AssertTarget(s6.Select(2000), 950, "chrome.exe");
    }

    [Fact]
    public void F12_AltTab_TargetStillPresenting_ValueKept_StopsPresenting_ZeroAfterTwoSeconds()
    {
        var procs = new FakeProcesses().With(100, "game.exe").With(300, "other.exe");

        // Target loses foreground but keeps presenting (borderless) -> value kept.
        var fg1 = new FakeForeground(100, 0.98, false);
        var s1 = Make(null, procs, fg1);
        Feed(s1, 100, 1, 0, 3000, 60.0);
        AssertTarget(s1.Select(1000), 100, "game.exe");
        fg1.Set(300, 0.5, false);
        var r1 = s1.Select(2500);
        AssertTarget(r1, 100, "game.exe");
        Assert.InRange(r1.Fps, 59.9, 60.1);

        // Target loses foreground and stops presenting at 2000 ms -> 0 after 2 s, target cleared.
        var procs2 = new FakeProcesses().With(100, "game.exe").With(300, "other.exe");
        var fg2 = new FakeForeground(100, 0.98, false);
        var s2 = Make(null, procs2, fg2);
        Feed(s2, 100, 1, 0, 2000, 60.0);
        AssertTarget(s2.Select(1000), 100, "game.exe");
        fg2.Set(300, 0.5, false);
        var r2 = s2.Select(4000);
        Assert.Equal(0.0, r2.Fps);
        AssertTarget(r2, null, string.Empty);
    }

    [Fact]
    public void F13_GameExitEvent_FpsZeroNoException_NextCandidatePicked()
    {
        var procs = new FakeProcesses().With(100, "game.exe").With(200, "next.exe");
        var fg = new FakeForeground(100, 1.0, true);
        var s = Make(null, procs, fg);
        Feed(s, 100, 1, 0, 2000, 60.0);
        Feed(s, 200, 1, 0, 4000, 60.0);
        AssertTarget(s.Select(1000), 100, "game.exe");

        // Game exits at 2000 ms: process end event + not alive; next candidate becomes foreground.
        procs.Exit(100);
        s.ProcessEnded(100);
        fg.Set(200, 1.0, true);
        var atExit = s.Select(2000);
        Assert.NotEqual<int?>(100, atExit.Pid);
        Assert.False(string.Equals(atExit.Target, "game.exe", StringComparison.OrdinalIgnoreCase));

        // Within 2 s the next candidate (stable 1 s) is picked.
        AssertTarget(s.Select(4000), 200, "next.exe");
        Assert.InRange(s.Select(4000).Fps, 59.9, 60.1);

        // No next candidate: fps 0 and target "" within 2 s of exit.
        var procs2 = new FakeProcesses().With(100, "game.exe");
        var s2 = Make(null, procs2, new FakeForeground(100, 1.0, true));
        Feed(s2, 100, 1, 0, 2000, 60.0);
        s2.Select(1000);
        procs2.Exit(100);
        s2.ProcessEnded(100);
        var r2 = s2.Select(4000);
        Assert.Equal(0.0, r2.Fps);
        AssertTarget(r2, null, string.Empty);
    }
}
