// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections;
using System.Linq;
using System.Reflection;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// Regression (cb41c06): DeviceSessionManager wraps every link in CountingLink. Before the fix CountingLink did not
// forward IDeviceIdentity, so production sessions never saw PanelName and skipped S02 2.2a orientation.
// Guard: a session on a link with PanelName "88inch" must send the panel-buffer frame, i.e. FrameOrientation.Apply
// of the unrotated theme render, for a landscape theme whose canvas differs from the 480x1920 panel buffer.
public class SessionOrientationIdentityTests
{
    private const string Serial = "SN-ROT";
    private const string Id = "Wch:SN-ROT";

    private sealed class FakeScheduler : IDeviceScheduler
    {
        private sealed class Job
        {
            public TimeSpan Period;
            public TimeSpan Due;
            public Action Tick = () => { };
            public bool Cancelled;
        }

        private readonly List<Job> _jobs = new();
        public TimeSpan Now { get; private set; } = TimeSpan.Zero;

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var job = new Job { Period = period, Due = Now + period, Tick = tick };
            _jobs.Add(job);
            return new Handle(() => job.Cancelled = true);
        }

        public void Advance(TimeSpan by)
        {
            TimeSpan end = Now + by;
            while (true)
            {
                Job? next = _jobs.Where(j => !j.Cancelled && j.Due <= end).OrderBy(j => j.Due).FirstOrDefault();
                if (next is null) break;
                Now = next.Due;
                next.Due += next.Period;
                next.Tick();
            }
            Now = end;
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _cancel;
            public Handle(Action cancel) => _cancel = cancel;
            public void Dispose() => _cancel();
        }
    }

    private sealed class SchedulerClock : ITimeSource
    {
        private readonly FakeScheduler _s;
        public SchedulerClock(FakeScheduler s) => _s = s;
        public long MonotonicMs => (long)_s.Now.TotalMilliseconds;
    }

    // Plain link that also exposes identity (the seam production SerialTransport/WCH links use).
    private sealed class IdentLink : IDeviceLink, IDeviceIdentity
    {
        public string? PanelName { get; init; }
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public List<(FrameDecisionKind Kind, byte[] Payload)> Frames { get; } = new();

        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;

        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            if (kind != FrameDecisionKind.Nothing && payload.Length > 0) Frames.Add((kind, payload));
            return true;
        }
    }

    private sealed class ConstSource : IFrameSource
    {
        private readonly Bgra32Image _img;
        public ConstSource(Bgra32Image img) => _img = img;
        public Bgra32Image RenderNext() => _img;
    }

    private static Bgra32Image Canvas(int w, int h)
    {
        var px = new uint[w * h];
        for (int i = 0; i < px.Length; i++) px[i] = 0xFF000000u | (uint)(i + 1);
        return new Bgra32Image(w, h, px);
    }

    private static byte[] Le(Bgra32Image img)
    {
        var b = new byte[img.Pixels.Length * 4];
        for (int i = 0; i < img.Pixels.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 4), img.Pixels[i]);
        return b;
    }

    // Session on a 88inch link with a landscape 1920x480 theme canvas; returns the unrotated render and the link.
    private static (Bgra32Image Canvas, IdentLink Link) RunSession(string panel)
    {
        Bgra32Image canvas = Canvas(1920, 480);
        var link = new IdentLink { PanelName = panel };
        var found = new List<DeviceCandidate>();
        var runtimeScheduler = new FakeScheduler();
        var sessionScheduler = new FakeScheduler();
        var theme = new OpenThemeDocument { Name = "Landscape theme" };
        var cfg = new DeviceSessionConfig(
            Theme: theme,
            RotationDegrees: 0,
            Settings: new FrameDeviceSettings(),
            Brightness: 100,
            RenderOptions: new FrameRenderOptions(BurnPrevent: false));
        var runtime = new DeviceRuntime(() => found.ToList(), c => link, runtimeScheduler);
        var manager = new DeviceSessionManager(
            runtime,
            id => id == Id ? cfg : null,
            (doc, options) => new ConstSource(canvas),
            sessionScheduler,
            new SchedulerClock(sessionScheduler));
        try
        {
            runtime.StartDiscovery();
            found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, Serial, ""));
            runtimeScheduler.Advance(TimeSpan.FromSeconds(2));
            sessionScheduler.Advance(TimeSpan.FromSeconds(2));
        }
        finally
        {
            manager.Dispose();
        }
        return (canvas, link);
    }

    [Fact]
    public void Session_on_88inch_link_sends_orientation_applied_frame_with_panel_buffer_dimensions()
    {
        (Bgra32Image canvas, IdentLink link) = RunSession("88inch");

        // Guard: the theme canvas really differs from the panel buffer, otherwise the test proves nothing.
        Bgra32Image expected = FrameOrientation.Apply(canvas, "88inch", 0, false);
        Assert.Equal(480, expected.Width);
        Assert.Equal(1920, expected.Height);
        Assert.NotEqual(canvas.Width, expected.Width);

        Assert.NotEmpty(link.Frames);
        byte[] sent = link.Frames[^1].Payload;
        Assert.Equal(480 * 1920 * 4, sent.Length);
        Assert.Equal(Le(expected), sent);
    }

    // Serial-style link exposing the optional seams: op 207 status poll and save-config/shut-screen exit sequence.
    private sealed class SeamLink : IDeviceLink, IDeviceIdentity, IDeviceStatusPollLink, IExitSequenceLink
    {
        public string? PanelName => null;
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public int PollCalls { get; private set; }
        public int SaveConfigCalls { get; private set; }
        public int ShutScreenCalls { get; private set; }
        public List<(FrameDecisionKind Kind, byte[] Payload)> Frames { get; } = new();

        public DevicePollResult? PollDeviceStatus() { PollCalls++; return new DevicePollResult(false, 0); }
        public bool SaveConfigForExit() { SaveConfigCalls++; return true; }
        public bool ShutScreen() { ShutScreenCalls++; return true; }

        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            if (kind != FrameDecisionKind.Nothing && payload.Length > 0) Frames.Add((kind, payload));
            return true;
        }
    }

    // Starts a session for Id on the given link through DeviceSessionManager (same rig as RunSession, no teardown).
    private static DeviceSessionManager ConnectSession(IDeviceLink link, FakeScheduler sessionScheduler)
    {
        Bgra32Image canvas = Canvas(1920, 480);
        var found = new List<DeviceCandidate>();
        var runtimeScheduler = new FakeScheduler();
        var theme = new OpenThemeDocument { Name = "Landscape theme" };
        var cfg = new DeviceSessionConfig(
            Theme: theme,
            RotationDegrees: 0,
            Settings: new FrameDeviceSettings(),
            Brightness: 100,
            RenderOptions: new FrameRenderOptions(BurnPrevent: false));
        var runtime = new DeviceRuntime(() => found.ToList(), c => link, runtimeScheduler);
        var manager = new DeviceSessionManager(
            runtime,
            id => id == Id ? cfg : null,
            (doc, options) => new ConstSource(canvas),
            sessionScheduler,
            new SchedulerClock(sessionScheduler));
        runtime.StartDiscovery();
        found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, Serial, ""));
        runtimeScheduler.Advance(TimeSpan.FromSeconds(2));
        sessionScheduler.Advance(TimeSpan.FromSeconds(2));
        return manager;
    }

    // The session's FramePipelineController is private to DeviceSessionManager; reach it the way production wiring holds it.
    private static FramePipelineController ControllerOf(DeviceSessionManager manager, string id)
    {
        FieldInfo? field = typeof(DeviceSessionManager).GetField("_sessions", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        var sessions = (IDictionary)field!.GetValue(manager)!;
        Assert.True(sessions.Contains(id), "session not started for " + id);
        object session = sessions[id]!;
        PropertyInfo? prop = session.GetType().GetProperty("Controller");
        Assert.NotNull(prop);
        return (FramePipelineController)prop!.GetValue(session)!;
    }

    [Fact]
    public void Session_over_status_poll_link_polls_device_status_on_delta_ticks()
    {
        var link = new SeamLink();
        var sessionScheduler = new FakeScheduler();
        DeviceSessionManager manager = ConnectSession(link, sessionScheduler);
        try
        {
            sessionScheduler.Advance(TimeSpan.FromSeconds(10));

            // Guard: frames really flow through the session, so the poll seam is exercised on live ticks.
            Assert.NotEmpty(link.Frames);
            Assert.True(link.PollCalls > 0, "IDeviceStatusPollLink.PollDeviceStatus never called by the session");
        }
        finally
        {
            manager.Dispose();
        }
    }

    [Fact]
    public void Session_over_exit_sequence_link_saves_config_and_shuts_screen_on_exit_and_turn_off()
    {
        var link = new SeamLink();
        var sessionScheduler = new FakeScheduler();
        DeviceSessionManager manager = ConnectSession(link, sessionScheduler);
        try
        {
            FramePipelineController controller = ControllerOf(manager, Id);

            // Guard: Exit is a no-op on a disconnected pipeline, so the session must be running first.
            Assert.NotEqual(PipelineState.Disconnected, controller.State);

            controller.Exit(turnOffScreen: true);

            Assert.Equal(1, link.SaveConfigCalls);
            Assert.Equal(1, link.ShutScreenCalls);
        }
        finally
        {
            manager.Dispose();
        }
    }
}
