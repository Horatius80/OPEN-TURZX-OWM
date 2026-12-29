// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Logging;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S08 6.3 logging + audit e2e-no-connect-trace causes 1-3 (DeviceRuntime).
// RED: DeviceRuntimeOptions.Log is a stub (declared, not consumed yet). Temp dir + fakes only; headless, no hardware.
public sealed class DeviceRuntimeProdTests : IDisposable
{
    private static readonly DeviceCandidate Candidate =
        new(TransportChoice.Serial, 0x0525, 0xA4A7, "A&1A2ADB59&0&2", "COM7");

    private readonly string _dir;

    public DeviceRuntimeProdTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-devrt-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private RollingLog OpenLog() => new(new RollingLogOptions
    {
        Directory = _dir,
        Clock = () => new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero),
    });

    private string AllLogText() =>
        string.Concat(Directory.GetFiles(_dir, "app-*.log").Select(f => File.ReadAllText(f)));

    private static string[] LinesWithLevelAndComponent(string text, string level) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.Contains($" {level} device ", StringComparison.Ordinal))
            .ToArray();

    private sealed class FakeLink : IDeviceLink
    {
        private readonly Func<bool> _open;
        public FakeLink(Func<bool> open) => _open = open;

        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() => _open();
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    // Manual scheduler: RunTicks invokes every registered tick n times, in order, on the caller thread.
    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add(tick);
            return new Stop();
        }

        public void RunTicks(int n)
        {
            for (int i = 0; i < n; i++)
                foreach (Action t in _ticks.ToArray()) t();
        }

        private sealed class Stop : IDisposable
        {
            public void Dispose() { }
        }
    }

    // Real thread-pool timer: first tick is due immediately, on a pool thread (not the caller).
    private sealed class ThreadTimerScheduler : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) =>
            new Timer(_ => tick(), null, period, period);

        public Task RunFirst(Action work) => Task.Run(work);
    }

    [Fact]
    public void OpenThrows_LogsOneWarnOrErrorLine_ComponentDeviceWithLastFourSerialOnly()
    {
        using RollingLog log = OpenLog();
        var rt = new DeviceRuntime(
            () => new[] { Candidate },
            _ => new FakeLink(() => throw new InvalidOperationException("port busy")),
            new ManualScheduler(),
            new DeviceRuntimeOptions { Log = log });

        Exception? start = Record.Exception(() => rt.StartDiscovery());
        Assert.Null(start);

        string text = AllLogText();
        string[] lines = LinesWithLevelAndComponent(text, "WARN").Concat(LinesWithLevelAndComponent(text, "ERROR")).ToArray();
        Assert.Single(lines);
        Assert.DoesNotContain("A&1A2ADB59", text);
        Assert.Contains("****COM7", lines[0]);
        rt.StopPipeline();
    }

    [Fact]
    public void ScanThrows_IsLogged_AndLaterTicksStillRun()
    {
        using RollingLog log = OpenLog();
        int scans = 0;
        IReadOnlyList<DeviceCandidate> Scan()
        {
            scans++;
            if (scans == 1) throw new IOException("enumerator failed");
            return new[] { Candidate };
        }

        var sched = new ManualScheduler();
        var rt = new DeviceRuntime(Scan, _ => new FakeLink(() => true), sched, new DeviceRuntimeOptions { Log = log });

        Exception? start = Record.Exception(() => rt.StartDiscovery());
        Assert.Null(start);
        Exception? ticks = Record.Exception(() => sched.RunTicks(2));
        Assert.Null(ticks);

        Assert.True(scans >= 2, $"later ticks must still scan (scans={scans})");
        Assert.Single(rt.Devices);
        string text = AllLogText();
        int warnOrError = LinesWithLevelAndComponent(text, "WARN").Length + LinesWithLevelAndComponent(text, "ERROR").Length;
        Assert.True(warnOrError >= 1, "scan failure must be logged at WARN or ERROR under component device");
        rt.StopPipeline();
    }

    [Fact]
    public void StartDiscovery_ReturnsWithin200ms_WhenLinkOpenBlocksFiveSeconds()
    {
        var openStarted = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var rt = new DeviceRuntime(
            () => new[] { Candidate },
            _ => new FakeLink(() =>
            {
                openStarted.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return true;
            }),
            new ThreadTimerScheduler(),
            new DeviceRuntimeOptions { RescanInterval = TimeSpan.FromSeconds(10) });
        try
        {
            var sw = Stopwatch.StartNew();
            rt.StartDiscovery();
            sw.Stop();

            Assert.True(sw.ElapsedMilliseconds < 200, $"StartDiscovery blocked for {sw.ElapsedMilliseconds} ms");
            Assert.True(openStarted.Wait(TimeSpan.FromSeconds(3)), "first scan never reached link Open off the caller thread");
        }
        finally
        {
            release.Set();
            rt.StopPipeline();
        }
    }

    // ---- device lifecycle Info logs (RED) ----

    private sealed class IdentLink : IDeviceLink, IDeviceIdentity
    {
        public int Sends;
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public string? PanelName => "5inch";
        public string? RomVersion => "1.92";
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) { Sends++; return true; }
    }

    private sealed class TestClock : OpenTurzx.Core.Telemetry.ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    [Fact]
    public void Lifecycle_ScanFoundOpenOkLost_AreLoggedAtInfo_ScanOnlyWhenCountChanges_SerialRedacted()
    {
        using RollingLog log = OpenLog();
        var found = new List<DeviceCandidate> { Candidate };
        var sched = new ManualScheduler();
        var rt = new DeviceRuntime(() => found.ToList(), _ => new IdentLink(), sched, new DeviceRuntimeOptions { Log = log });

        rt.StartDiscovery();
        sched.RunTicks(3);
        found.Clear();
        sched.RunTicks(2);
        rt.StopPipeline();

        string text = AllLogText();
        string[] info = LinesWithLevelAndComponent(text, "INFO");
        Assert.Equal(1, info.Count(l => l.Contains("scan: 1 candidates", StringComparison.Ordinal)));
        Assert.Equal(1, info.Count(l => l.Contains("scan: 0 candidates", StringComparison.Ordinal)));
        Assert.Single(info, l => l.Contains("found ", StringComparison.Ordinal) && l.Contains("Serial", StringComparison.Ordinal));
        Assert.Single(info, l => l.Contains("open ok ", StringComparison.Ordinal)
            && l.Contains("panel=5inch", StringComparison.Ordinal) && l.Contains("rom=1.92", StringComparison.Ordinal));
        Assert.Single(info, l => l.Contains("lost ", StringComparison.Ordinal));
        Assert.DoesNotContain("A&1A2ADB59", text);
        Assert.Contains("Serial:****COM7", text);
    }

    [Fact]
    public void Session_LogsStartFirstFrameAndSixtySecondCounter_NeverFrameContent()
    {
        using RollingLog log = OpenLog();
        var link = new IdentLink();
        var rtSched = new ManualScheduler();
        var sessSched = new ManualScheduler();
        var clock = new TestClock();
        var rt = new DeviceRuntime(() => new[] { Candidate }, _ => link, rtSched, new DeviceRuntimeOptions { Log = log });
        using var mgr = new DeviceSessionManager(
            rt,
            _ => new DeviceSessionConfig(null, 0, new FrameDeviceSettings()),
            (_, _) => throw new InvalidOperationException("no theme expected"),
            sessSched, clock, log: log);

        rt.StartDiscovery();
        Assert.Equal(1, mgr.ActiveSessionCount);
        for (int i = 0; i < 70; i++) { clock.MonotonicMs += 1000; sessSched.RunTicks(1); }
        rt.StopPipeline();

        string text = AllLogText();
        Assert.Contains("session start ", text);
        Assert.Contains("theme=", text);
        Assert.Equal(1, text.Split((char)10).Count(l => l.Contains(" INFO ", StringComparison.Ordinal) && l.Contains("first frame", StringComparison.Ordinal)));
        string[] counters = text.Split((char)10).Where(l => l.Contains(" DEBUG ", StringComparison.Ordinal) && l.Contains("frames sent=", StringComparison.Ordinal)).ToArray();
        Assert.Single(counters);
        Assert.True(link.Sends > 0);
        Assert.DoesNotContain("A&1A2ADB59", text);
    }
}
