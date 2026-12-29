// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Fps;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S13 sec 7 RED: F01-F06, F19, F20 (exact numbers from the spec text).
// Fake present events with explicit timestamps; no real ETW; headless.
public sealed class FpsMetricsTests
{
    private const int Pid = 4242;
    private const long Swapchain = 1;

    // n timestamps: startMs + i * stepMs.
    private static IEnumerable<double> Uniform(double startMs, double stepMs, int count) =>
        Enumerable.Range(0, count).Select(i => startMs + i * stepMs);

    // Timestamps from a frametime list (first frame at 0, then cumulative sums).
    private static IEnumerable<double> FromFrametimes(params double[] frametimesMs)
    {
        double t = 0;
        yield return t;
        foreach (var dt in frametimesMs)
        {
            t += dt;
            yield return t;
        }
    }

    private static FpsWindow Feed(FpsWindow window, IEnumerable<double> timesMs, string mode = "flip")
    {
        foreach (var t in timesMs)
            window.Add(new PresentEvent(t, Pid, Swapchain, mode));
        return window;
    }

    // Asserts a value is present and returns it (null means the spec value was not produced).
    private static double Val(double? value)
    {
        Assert.True(value.HasValue, "expected a numeric value, got null");
        return value!.Value;
    }

    [Fact]
    public void F01_SteadyFps_Gives60Fps_And16Point7FrametimeMs()
    {
        // Frame every 1000/60 ms for 2 s; window 1000 ms; evaluated at last frame.
        var window = Feed(new FpsWindow(1000), Uniform(0, 1000.0 / 60, 121));

        var s = window.Compute(2000.0);

        Assert.Equal(60.0, Val(s.Fps), 6);
        Assert.Equal(16.7, Val(s.FrametimeMs), 1);
    }

    [Fact]
    public void F02_ExactCount_10msSpacing_Gives100Fps_And10msFrametime()
    {
        // 101 frames at exactly 10 ms spacing (0..1000 ms); window 1000 ms.
        var window = Feed(new FpsWindow(1000), Uniform(0, 10, 101));

        var s = window.Compute(1000.0);

        Assert.Equal(100.0, Val(s.Fps), 6);
        Assert.Equal(10.0, Val(s.FrametimeMs), 6);
    }

    [Fact]
    public void F03a_OnePercentLow_99x10_plus_1x50_Gives100()
    {
        // 100 frametimes: 99 x 10 ms + 1 x 50 ms. Rank ceil(0.99 x 100) = 99 -> 10 ms -> 100.0.
        var frametimes = Enumerable.Repeat(10.0, 99).Append(50.0).ToArray();
        var window = Feed(new FpsWindow(), FromFrametimes(frametimes));

        var s = window.Compute(frametimes.Sum());

        Assert.Equal(100.0, Val(s.Low1), 6);
    }

    [Fact]
    public void F03b_OnePercentLow_98x10_plus_2x50_Gives20()
    {
        // 100 frametimes: 98 x 10 ms + 2 x 50 ms. Rank 99 -> 50 ms -> 20.0.
        var frametimes = Enumerable.Repeat(10.0, 98).Concat(Enumerable.Repeat(50.0, 2)).ToArray();
        var window = Feed(new FpsWindow(), FromFrametimes(frametimes));

        var s = window.Compute(frametimes.Sum());

        Assert.Equal(20.0, Val(s.Low1), 6);
    }

    [Fact]
    public void F03c_OnePercentLow_9x10_plus_1x40_n10_Gives25()
    {
        // 10 frametimes: 9 x 10 ms + 1 x 40 ms. Rank ceil(0.99 x 10) = 10 -> 40 ms -> 25.0.
        var frametimes = Enumerable.Repeat(10.0, 9).Append(40.0).ToArray();
        var window = Feed(new FpsWindow(), FromFrametimes(frametimes));

        var s = window.Compute(frametimes.Sum());

        Assert.Equal(25.0, Val(s.Low1), 6);
    }

    [Fact]
    public void F04_FewerThan2FramesInWindow_GivesFps0_FrametimeNull_Low1Null()
    {
        // Target alive: one present at 4500 ms inside the 1 s window ending at 5000 ms.
        var window = Feed(new FpsWindow(1000), new[] { 4500.0 });

        var s = window.Compute(5000.0);

        Assert.Equal(0.0, Val(s.Fps), 6);
        Assert.Null(s.FrametimeMs);
        Assert.Null(s.Low1);
    }

    [Fact]
    public void F05_Gap_AfterTwoSeconds_GivesFps0_AndResumeAddsNoGapFrametime()
    {
        // Frames 0..1000 ms at 10 ms, then 3 s silence, then frames 4000..4100 ms at 10 ms.
        var window = Feed(new FpsWindow(1000), Uniform(0, 10, 101));

        // 2 s after last frame: window (2000, 3000] is empty -> fps 0, no frametime.
        var silent = window.Compute(3000.0);
        Assert.Equal(0.0, Val(silent.Fps), 6);
        Assert.Null(silent.FrametimeMs);

        // Frames resume. The 3000 ms gap frametime must not be counted (first frame after gap adds none).
        Feed(window, Uniform(4000, 10, 11));
        var resumed = window.Compute(4100.0);
        Assert.Equal(100.0, Val(resumed.Fps), 6);
        Assert.Equal(10.0, Val(resumed.FrametimeMs), 6);

        var wide = Feed(new FpsWindow(5000), Uniform(0, 10, 101).Concat(Uniform(4000, 10, 11)));
        Assert.Equal(10.0, Val(wide.Compute(4100.0).FrametimeMs), 6);
    }

    [Theory]
    [InlineData(250, 25)]
    [InlineData(1000, 100)]
    [InlineData(5000, 500)]
    public void F06_WindowSetting_ChangesSampleSetExactly(int windowMs, int expectedPresents)
    {
        // Presents every 10 ms from 0 to 10000 ms; evaluated at 10000 ms.
        // Sample set is (now - window, now]: 250 -> 25, 1000 -> 100, 5000 -> 500.
        var window = Feed(new FpsWindow(windowMs), Uniform(0, 10, 1001));

        Assert.Equal(expectedPresents, window.PresentsInWindow(10000.0));
    }

    [Fact]
    public void F06_Boundary_NowMinusWindowExcluded_NowMinusWindowPlus1Included()
    {
        // Window 1000 at now 10000: 9000 is now - window (excluded), 9001 is now - window + 1 (included).
        var window = Feed(new FpsWindow(1000), new[] { 9000.0, 9001.0, 9500.0, 10000.0 });

        Assert.Equal(3, window.PresentsInWindow(10000.0));
    }

    [Fact]
    public void F19_PresentMode_FollowsLastFrame_UnknownGivesNull()
    {
        // Last frame flip after composed -> flip.
        var flipLast = Feed(new FpsWindow(), Uniform(0, 10, 5), "composed");
        Feed(flipLast, new[] { 50.0 }, "flip");
        Assert.Equal("flip", flipLast.Compute(50.0).Mode);

        // Last frame composed after flip -> composed.
        var composedLast = Feed(new FpsWindow(), Uniform(0, 10, 5), "flip");
        Feed(composedLast, new[] { 50.0 }, "composed");
        Assert.Equal("composed", composedLast.Compute(50.0).Mode);

        // Last frame unknown -> null.
        var unknownLast = Feed(new FpsWindow(), Uniform(0, 10, 5), "flip");
        Feed(unknownLast, new[] { 50.0 }, "unknown");
        Assert.Null(unknownLast.Compute(50.0).Mode);
    }

    [Fact]
    public void F20_Clamp_2000FpsSpacing_Gives1000()
    {
        // Frames every 0.5 ms (2000 FPS) over 0..1000 ms; window 1000 ms.
        var window = Feed(new FpsWindow(1000), Uniform(0, 0.5, 2001));

        var s = window.Compute(1000.0);

        Assert.Equal(1000.0, Val(s.Fps), 6);
    }
}
