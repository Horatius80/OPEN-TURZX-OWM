// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// Perf guard for the 2.2a host rotation (S02 ROT): 480x1920 BGRA -> 90 CW, 50 timed runs after warm-up.
// Median must stay under 5 ms. Runs in the default suite (fast: ~50 x one buffer pass).
[Trait("Category", "Perf")]
public class FrameOrientationPerfTests
{
    private const int Width = 480;
    private const int Height = 1920;
    private const int WarmupRuns = 5;
    private const int TimedRuns = 50;
    private const double MedianBudgetMs = 5.0;

    [Fact]
    public void Rotate_480x1920_90_Cw_Median_Under_5_Ms_And_Maps_Corner_Correctly()
    {
        uint[] px = new uint[Width * Height];
        for (int i = 0; i < px.Length; i++) px[i] = 0xFF000000u | (uint)i;
        var src = new Bgra32Image(Width, Height, px);

        for (int i = 0; i < WarmupRuns; i++) _ = FrameOrientation.Rotate(src, 90);

        var ms = new double[TimedRuns];
        Bgra32Image? last = null;
        for (int i = 0; i < TimedRuns; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            last = FrameOrientation.Rotate(src, 90);
            ms[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }

        Assert.NotNull(last);
        // 90 CW: source (0,0) -> dest (Height-1, 0); dest is Height wide x Width high.
        Assert.Equal(Height, last!.Width);
        Assert.Equal(Width, last.Height);
        Assert.Equal(px[0], last.Pixels[Height - 1]);

        Array.Sort(ms);
        double median = (ms[(TimedRuns / 2) - 1] + ms[TimedRuns / 2]) / 2.0;
        Console.WriteLine($"PERF rotate480x1920_90cw median_ms={median:F3} runs={TimedRuns}");
        Assert.True(median < MedianBudgetMs, $"median {median:F3} ms >= budget {MedianBudgetMs} ms");
    }
}
