// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests;

// T666 (PM A-043/A-044): brightness/rotation for a not yet connected device is queued and sent once on connect.
public sealed class SessionLiveDeviceSinkQueueTests
{
    private const string Id = "Serial:SER-1";

    private readonly RecordingLink _link = new();
    private readonly ManualScheduler _scheduler = new();
    private readonly DeviceRuntime _runtime;
    private readonly SessionLiveDeviceSink _sink;

    public SessionLiveDeviceSinkQueueTests()
    {
        var candidate = new DeviceCandidate(TransportChoice.Serial, 0x1A86, 0x5722, "SER-1", "addr-a");
        _runtime = new DeviceRuntime(() => new[] { candidate }, _ => _link, _scheduler);
        var sessions = new DeviceSessionManager(_runtime, _ => null, (_, _) => throw new InvalidOperationException(),
            _scheduler, new Clock());
        _sink = new SessionLiveDeviceSink(_runtime, sessions, Path.GetTempPath());
    }

    private void Connect()
    {
        _runtime.StartDiscovery();
        _scheduler.TickAll();
        _scheduler.TickAll();
    }

    [Fact]
    public void NotConnected_Brightness_SentOnceOnConnect_LatestValueOnly()
    {
        _sink.ApplyBrightness(Id, 20);
        _sink.ApplyBrightness(Id, 40);
        Assert.Empty(_link.Log);

        Connect();

        Assert.Equal(new[] { "open", "brightness:40" }, _link.Log);
    }

    [Fact]
    public void NotConnected_Rotation_SentOnceOnConnect()
    {
        _sink.ApplyDisplay(Id, 180, 1);
        Assert.Empty(_link.Log);

        Connect();

        Assert.Equal(new[] { "open", "rotation:180" }, _link.Log);
    }

    [Fact]
    public void Connected_SentImmediatelyExactlyOnce()
    {
        Connect();

        _sink.ApplyBrightness(Id, 30);
        _sink.ApplyDisplay(Id, 180, 0);

        Assert.Equal(new[] { "open", "brightness:30", "rotation:180" }, _link.Log);
        _scheduler.TickAll();
        Assert.Equal(new[] { "open", "brightness:30", "rotation:180" }, _link.Log);
    }

    // T926: a running session owns brightness/rotation; it sends them from its own tick, never via the queue too.
    [Fact]
    public void RunningSession_BrightnessAndRotation_ReachLinkOnce_ThroughSession()
    {
        var clock = new SteppingClock();
        var config = new DeviceSessionConfig(null, 0, new FrameDeviceSettings());
        using var sessions = new DeviceSessionManager(_runtime, _ => config, (_, _) => throw new InvalidOperationException(),
            _scheduler, clock);
        var sink = new SessionLiveDeviceSink(_runtime, sessions, Path.GetTempPath());
        Connect();
        _link.Log.Clear();

        sink.ApplyBrightness(Id, 30);
        sink.ApplyDisplay(Id, 180, 0);
        Assert.Empty(_link.Log);

        for (int i = 0; i < 3; i++) { clock.MonotonicMs += 1000; _scheduler.TickAll(); }

        Assert.Equal("brightness:30", Assert.Single(_link.Log, e => e.StartsWith("brightness:", StringComparison.Ordinal)));
        Assert.Equal("rotation:180", Assert.Single(_link.Log, e => e.StartsWith("rotation:", StringComparison.Ordinal)));
    }

    // T936: a rotation change under a running theme must not re-initialise the connection (no extra open/brightness).
    [Fact]
    public void RunningTheme_RotationChange_SendsRotationOnceAndBrightnessAtMostOncePerConnection()
    {
        var clock = new SteppingClock();
        var config = new DeviceSessionConfig(new OpenThemeDocument { Name = "T936" }, 0, new FrameDeviceSettings(), Brightness: 100);
        using var sessions = new DeviceSessionManager(_runtime, _ => config, (_, _) => new BlankSource(), _scheduler, clock);
        var sink = new SessionLiveDeviceSink(_runtime, sessions, Path.GetTempPath());
        void Run()
        {
            for (int i = 0; i < 3; i++) { clock.MonotonicMs += 1000; _scheduler.TickAll(); }
        }

        Connect();
        Run();
        Assert.Equal(new[] { "open", "brightness:100", "rotation:0" }, _link.Log);

        _link.Log.Clear();
        sink.ApplyDisplay(Id, 180, 0);
        Run();
        Assert.Equal(new[] { "rotation:180" }, _link.Log);

        _link.Log.Clear();
        sink.ApplyDisplay(Id, 180, 0);
        Run();
        Assert.Empty(_link.Log);
    }

    private sealed class BlankSource : IFrameSource
    {
        public Bgra32Image RenderNext() => new(64, 32, new uint[64 * 32]);
    }

    private sealed class SteppingClock : ITimeSource { public long MonotonicMs { get; set; } }

    [Fact]
    public void PersistentConfig_UnknownOrNotConnectedId_False()
    {
        Assert.False(_sink.ApplyPersistentConfig("Serial:NOPE", 50, 2, 1, 4));
        Assert.False(_sink.ApplyPersistentConfig(Id, 50, 2, 1, 4));
        Assert.Empty(_link.Log);
    }

    [Fact]
    public void PersistentConfig_LinkWithoutMaintenanceSeam_False()
    {
        Connect();

        Assert.False(_sink.ApplyPersistentConfig(Id, 50, 2, 1, 4));
        Assert.Equal(new[] { "open" }, _link.Log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PersistentConfig_ReturnsSaveConfigResult_ArgsInOrder(bool ack)
    {
        var link = new MaintenanceLink { Ack = ack };
        var candidate = new DeviceCandidate(TransportChoice.Serial, 0x1A86, 0x5722, "SER-1", "addr-a");
        var scheduler = new ManualScheduler();
        var runtime = new DeviceRuntime(() => new[] { candidate }, _ => link, scheduler);
        var sessions = new DeviceSessionManager(runtime, _ => null, (_, _) => throw new InvalidOperationException(),
            scheduler, new Clock());
        var sink = new SessionLiveDeviceSink(runtime, sessions, Path.GetTempPath());
        runtime.StartDiscovery();
        scheduler.TickAll();
        scheduler.TickAll();

        Assert.Equal(ack, sink.ApplyPersistentConfig(Id, 50, 2, 1, 4));
        // T998: no session for the id, so the saved flip byte is sent as-is (1 stays 1).
        Assert.Equal((50, 2, 1, 4), Assert.Single(link.Saved));
    }

    // T970: the op 125 flip byte is the 180 degree video turn of the session, never the saved flip argument.
    [Theory]
    [InlineData(180, 0, 1)]
    [InlineData(180, 1, 1)]
    [InlineData(0, 1, 0)]
    [InlineData(90, 1, 0)]
    [InlineData(270, 1, 0)]
    public void PersistentConfig_FlipByte_FollowsSessionRotation(int rotation, int savedFlip, int expectedFlip)
    {
        var link = new MaintenanceLink { Ack = true };
        var candidate = new DeviceCandidate(TransportChoice.Serial, 0x1A86, 0x5722, "SER-1", "addr-a");
        var scheduler = new ManualScheduler();
        var runtime = new DeviceRuntime(() => new[] { candidate }, _ => link, scheduler);
        var config = new DeviceSessionConfig(null, rotation, new FrameDeviceSettings());
        using var sessions = new DeviceSessionManager(runtime, _ => config, (_, _) => throw new InvalidOperationException(),
            scheduler, new Clock());
        var sink = new SessionLiveDeviceSink(runtime, sessions, Path.GetTempPath());
        runtime.StartDiscovery();
        scheduler.TickAll();
        scheduler.TickAll();

        Assert.True(sink.ApplyPersistentConfig(Id, 50, 2, savedFlip, 4));
        Assert.Equal((50, 2, expectedFlip, 4), Assert.Single(link.Saved));
    }

    private sealed class MaintenanceLink : IDeviceLink, IDeviceMaintenanceLink
    {
        public bool Ack { get; set; }
        public List<(int, int, int, int)> Saved { get; } = new();
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
        public bool Reboot() => true;
        public bool SaveConfig(int brightness, int startMode, int imageFlip, int sleepDelay)
        {
            Saved.Add((brightness, startMode, imageFlip, sleepDelay));
            return Ack;
        }
    }

    private sealed class Clock : ITimeSource { public long MonotonicMs => 0; }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add(tick);
            return new MemoryStream();
        }

        public void TickAll()
        {
            foreach (var tick in _ticks.ToArray()) tick();
        }
    }

    private sealed class RecordingLink : IDeviceLink
    {
        public List<string> Log { get; } = new();
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() { Log.Add("open"); return true; }
        public void Close() { }
        public bool SetBrightness(int percent) { Log.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { Log.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }
}
