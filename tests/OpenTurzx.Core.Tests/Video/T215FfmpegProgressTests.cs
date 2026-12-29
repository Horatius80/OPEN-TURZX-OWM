// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using OpenTurzx.Core.Video;
using Xunit;

namespace OpenTurzx.Core.Tests.Video;

// T215 slice 1: ffmpeg stderr progress parser + ProcessVideoToolHost.Progress.
public class T215FfmpegProgressTests
{
    private const string Dur = "  Duration: 00:00:10.04, start: 0.000000, bitrate: 1234 kb/s";
    private const string DurNa = "  Duration: N/A, bitrate: N/A";
    private const string DurZero = "  Duration: 00:00:00.00, start: 0.000000, bitrate: N/A";
    private const string P0 = "frame=    0 fps=0.0 q=0.0 size=       0kB time=N/A bitrate=N/A speed=N/A";
    private const string P1 = "frame=  150 fps= 75 q=28.0 size=     256kB time=00:00:05.02 bitrate= 417.9kbits/s speed=2.51x";
    private const string P2 = "frame=  300 fps= 75 q=28.0 size=     512kB time=00:00:10.04 bitrate= 417.9kbits/s speed=2.51x";
    private const string POver = "frame=  300 fps= 75 q=28.0 size=     512kB time=00:00:12.00 bitrate= 417.9kbits/s speed=2.51x";
    private const string PNeg = "frame=    1 fps=0.0 q=0.0 size=       0kB time=-00:00:00.04 bitrate=N/A speed=N/A";
    private const string Summary = "video:512kB audio:0kB subtitle:0kB other streams:0kB global headers:0kB muxing overhead: 1.2%";

    private static string T(string time) => "frame=1 fps=1 q=1 size=1kB time=" + time + " bitrate=1kbits/s speed=1x";

    private static FfmpegProgressParser WithDur(string dur = Dur)
    {
        var p = new FfmpegProgressParser();
        Assert.False(p.TryFeed(dur, out _));
        return p;
    }

    [Fact]
    public void DurationThenHalfProgressIsFifty()
    {
        var p = WithDur();
        Assert.True(p.HasDuration);
        Assert.True(p.TryFeed(P1, out var pct));
        Assert.Equal(50.0, pct, 6);
        Assert.True(p.TryFeed(P2, out pct));
        Assert.Equal(100.0, pct, 6);
    }

    [Fact]
    public void FirstValidValueMayBeZero()
    {
        var p = WithDur();
        Assert.True(p.TryFeed(T("00:00:00.00"), out var pct));
        Assert.Equal(0.0, pct, 6);
    }

    [Fact]
    public void ProgressBeforeDurationIsIgnored()
    {
        var p = new FfmpegProgressParser();
        Assert.False(p.TryFeed(P1, out var pct));
        Assert.Equal(0.0, pct);
        Assert.False(p.HasDuration);
    }

    [Fact]
    public void DurationNaGivesNoPercent()
    {
        var p = WithDur(DurNa);
        Assert.False(p.HasDuration);
        Assert.False(p.TryFeed(P1, out _));
    }

    [Fact]
    public void ZeroDurationGivesNoPercent()
    {
        var p = WithDur(DurZero);
        Assert.False(p.HasDuration);
        Assert.False(p.TryFeed(P1, out _));
    }

    [Fact]
    public void TimeBeyondDurationClampsTo100()
    {
        var p = WithDur("  Duration: 00:00:10.00, start: 0");
        Assert.True(p.TryFeed(POver, out var pct));
        Assert.Equal(100.0, pct, 6);
    }

    [Fact]
    public void TimeNaIsIgnored()
    {
        var p = WithDur();
        Assert.False(p.TryFeed(P0, out _));
    }

    [Fact]
    public void NegativeTimeIsIgnored()
    {
        var p = WithDur();
        Assert.False(p.TryFeed(PNeg, out _));
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void MultiSegmentChunkLastWins(string sep)
    {
        var p = WithDur("  Duration: 00:00:10.00, start: 0");
        Assert.True(p.TryFeed(T("00:00:01.00") + sep + T("00:00:02.00"), out var pct));
        Assert.Equal(20.0, pct, 6);
    }

    [Fact]
    public void RegressionTimeIsNotReported()
    {
        var p = WithDur("  Duration: 00:00:10.00, start: 0");
        Assert.True(p.TryFeed(T("00:00:05.00"), out var pct));
        Assert.Equal(50.0, pct, 6);
        Assert.False(p.TryFeed(T("00:00:03.00"), out pct));
        Assert.Equal(50.0, pct, 6);
    }

    [Fact]
    public void RepeatedTimeIsNotReported()
    {
        var p = WithDur();
        Assert.True(p.TryFeed(P1, out _));
        Assert.False(p.TryFeed(P1, out var pct));
        Assert.Equal(50.0, pct, 6);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NullEmptyWhitespaceIsFalse(string? text)
    {
        var p = WithDur();
        Assert.False(p.TryFeed(text, out var pct));
        Assert.Equal(0.0, pct);
    }

    [Fact]
    public void SecondDurationLineIsIgnored()
    {
        var p = WithDur("  Duration: 00:00:10.00, start: 0");
        Assert.False(p.TryFeed("  Duration: 00:01:00.00, start: 0", out _));
        Assert.True(p.TryFeed(T("00:00:05.00"), out var pct));
        Assert.Equal(50.0, pct, 6);
    }

    [Fact]
    public void OutTimeTokenIsIgnored()
    {
        var p = WithDur();
        Assert.False(p.TryFeed("out_time=00:00:05.00", out _));
    }

    [Fact]
    public void SummaryLineIsIgnored()
    {
        var p = WithDur();
        Assert.False(p.TryFeed(Summary, out _));
    }

    [Theory]
    [InlineData("100:00:00.00", 360000.0)]
    [InlineData("1:02:03.5", 3723.5)]
    [InlineData("1:02:03.50", 3723.5)]
    [InlineData("00:00:05.02", 5.02)]
    [InlineData("0:00:01", 1.0)]
    [InlineData("00:00:00.123456789", 0.1234567)]
    public void ParseClockAcceptsValidForms(string value, double seconds)
    {
        Assert.True(FfmpegProgressParser.TryParseClock(value, out var c));
        Assert.Equal(seconds, c.TotalSeconds, 6);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("N/A")]
    [InlineData("-00:00:00.04")]
    [InlineData("garbage")]
    [InlineData("00:61:00.00")]
    [InlineData("00:00:05.")]
    public void ParseClockRejectsInvalid(string? value)
    {
        Assert.False(FfmpegProgressParser.TryParseClock(value, out _));
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void CultureDoesNotAffectParsing(string culture)
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var p = WithDur();
            Assert.True(p.TryFeed(P1, out var pct));
            Assert.Equal(50.0, pct, 6);
            Assert.True(FfmpegProgressParser.TryParseClock("1:02:03.5", out var c));
            Assert.Equal(3723.5, c.TotalSeconds, 6);
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    // ---- host ----
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private sealed class SyncProgress : IProgress<double>
    {
        public readonly List<double> Values = new();
        public bool Throw;
        public void Report(double value)
        {
            lock (Values) Values.Add(value);
            if (Throw) throw new InvalidOperationException("boom");
        }
    }

    private const string StubTwoTimes =
        "echo Duration: 00:00:10.00 1>&2& echo time=00:00:05.00 1>&2& echo time=00:00:10.00 1>&2";

    [Fact]
    public void HostReportsIncreasingAndFinal100()
    {
        var prog = new SyncProgress();
        var host = new ProcessVideoToolHost { Progress = prog };
        var o = host.Run(Cmd, new[] { "/c", StubTwoTimes }, null);
        Assert.Equal(0, o.ExitCode);
        Assert.NotEmpty(prog.Values);
        for (int i = 1; i < prog.Values.Count; i++) Assert.True(prog.Values[i] > prog.Values[i - 1]);
        Assert.Contains(50.0, prog.Values);
        Assert.Equal(100.0, prog.Values[^1], 6);
        Assert.Single(prog.Values, v => v >= 100.0);
    }

    [Fact]
    public void HostNonZeroExitHasNoSyntheticHundred()
    {
        var prog = new SyncProgress();
        var host = new ProcessVideoToolHost { Progress = prog };
        var o = host.Run(Cmd, new[] { "/c", "echo Duration: 00:00:10.00 1>&2& echo time=00:00:05.00 1>&2& exit 3" }, null);
        Assert.Equal(3, o.ExitCode);
        Assert.Contains(50.0, prog.Values);
        Assert.DoesNotContain(100.0, prog.Values);
    }

    [Fact]
    public void HostWithoutProgressRunsUnchanged()
    {
        var host = new ProcessVideoToolHost();
        var o = host.Run(Cmd, new[] { "/c", StubTwoTimes }, null);
        Assert.Equal(0, o.ExitCode);
        Assert.Contains("Duration:", o.StdErr);
    }

    [Fact]
    public void HostProgressThrowingDoesNotBreakRun()
    {
        var prog = new SyncProgress { Throw = true };
        var host = new ProcessVideoToolHost { Progress = prog };
        var o = host.Run(Cmd, new[] { "/c", StubTwoTimes }, null);
        Assert.Equal(0, o.ExitCode);
        Assert.Contains("time=00:00:10.00", o.StdErr);
        Assert.Single(prog.Values);
    }

    [Fact]
    public void HostCancelMidRunHasNoSyntheticHundred()
    {
        var prog = new SyncProgress();
        var host = new ProcessVideoToolHost { Progress = prog };
        VideoToolOutput? result = null;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                result = host.Run(Cmd, new[] { "/c", "echo Duration: 00:00:10.00 1>&2& echo time=00:00:05.00 1>&2& ping -n 30 127.0.0.1 >nul" }, null);
            }
            catch (Exception ex) { error = ex; }
        });
        t.Start();
        for (int i = 0; i < 100; i++)
        {
            lock (prog.Values) if (prog.Values.Count > 0) break;
            Thread.Sleep(100);
        }
        host.Cancel();
        Assert.True(t.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(error);
        Assert.Equal(ProcessVideoToolHost.CancelledExitCode, result!.ExitCode);
        Assert.NotEmpty(prog.Values);
        Assert.DoesNotContain(100.0, prog.Values);
    }

    [Fact]
    public void HostProbeLikeStderrWithoutDurationReportsNothing()
    {
        var prog = new SyncProgress();
        var host = new ProcessVideoToolHost { Progress = prog };
        var o = host.Run(Cmd, new[] { "/c", "echo time=00:00:05.00 1>&2& echo hello 1>&2" }, null);
        Assert.Equal(0, o.ExitCode);
        Assert.Empty(prog.Values);
    }
}
