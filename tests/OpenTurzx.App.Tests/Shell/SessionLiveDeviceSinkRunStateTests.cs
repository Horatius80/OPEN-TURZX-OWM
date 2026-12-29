// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests;

// T791: a newly built detail page reflects the real DeviceSessionManager run state.
public sealed class SessionLiveDeviceSinkRunStateTests : IDisposable
{
    private const string Id = "Serial:SER-1";

    private readonly ManualScheduler _scheduler = new();
    private readonly DeviceRuntime _runtime;
    private readonly DeviceSessionManager _sessions;
    private readonly SessionLiveDeviceSink _sink;

    public SessionLiveDeviceSinkRunStateTests()
    {
        var candidate = new DeviceCandidate(TransportChoice.Serial, 0x1A86, 0x5722, "SER-1", "addr-a");
        _runtime = new DeviceRuntime(() => new[] { candidate }, _ => new Link(), _scheduler);
        _sessions = new DeviceSessionManager(_runtime,
            _ => new DeviceSessionConfig(new OpenThemeDocument { Name = "T" }, 90, new FrameDeviceSettings(), Brightness: 40),
            (_, _) => new BlankSource(), _scheduler, new Clock());
        _sink = new SessionLiveDeviceSink(_runtime, _sessions, Path.GetTempPath());
    }

    public void Dispose() => _sessions.Dispose();

    private void Connect()
    {
        _runtime.StartDiscovery();
        _scheduler.TickAll();
        _scheduler.TickAll();
    }

    private DeviceDetailViewModel NewPage(string id = Id)
    {
        var info = new DeviceInfo(id, "Panel A", DeviceConnectionState.Connected, 0);
        var store = new FakeDeviceSettingsStore();
        store.Seed(id, new DeviceSettingsDto("Panel A", 50, false, 5, 0, 0, 0, 0, "T", Array.Empty<ScheduleRowDto>(), HideData: false));
        return new DeviceDetailViewModel(info, new FakeDialogService(), store, _sink, new FakeDebounceClock(), new FakeDeviceSource(info));
    }

    [Fact]
    public void ConnectedSession_NewPageShowsRunning()
    {
        Connect();

        Assert.True(NewPage().ThemeRunning);
    }

    [Fact]
    public void StoppedByUser_RebuiltPageStaysStopped()
    {
        Connect();
        Assert.True(NewPage().ThemeRunning);

        _sink.StopRun(Id);

        Assert.False(NewPage().ThemeRunning);
        _scheduler.TickAll();
        Assert.False(NewPage().ThemeRunning);
    }

    [Fact]
    public void UnknownId_NewPageShowsStopped()
    {
        Connect();

        Assert.False(NewPage("Serial:OTHER").ThemeRunning);
    }

    [Fact]
    public void DisposedManager_NewPageShowsStopped()
    {
        Connect();

        _sessions.Dispose();

        Assert.False(NewPage().ThemeRunning);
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

    private sealed class Link : IDeviceLink
    {
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    private sealed class BlankSource : IFrameSource
    {
        public Bgra32Image RenderNext() => new(64, 32, new uint[64 * 32]);
    }
}
