// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S08 4.3.1 RO8/RO9 at session level (injected clock, no real sleep): burnPrevent orbit shift on 6.8 in,
// no shift for burnPrevent false or other families, shift after orientation, reset on session start.
// Canvases are panel-native size (no letterbox). The fake link keeps only the last frame.
public class BurnPreventSessionTests
{
    private const string Serial = "SN-BURN";
    private const string Id = "Wch:SN-BURN";
    private const int TickMs = 10_000; // session tick period: coarse, so hours of fake time stay cheap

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

    // Keeps only the last non-empty send plus counters. Full payload = little-endian BGRA per pixel.
    private sealed class FakeLink : IDeviceLink, IDeviceIdentity
    {
        public string? PanelName { get; init; }
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public FrameDecisionKind LastKind { get; private set; }
        public byte[]? LastPayload { get; private set; }
        public int Sends { get; private set; }

        // When set, every send must be a Full frame equal to these bytes; anything else is a violation.
        public byte[]? Expected { get; set; }
        public int Violations { get; private set; }

        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;

        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            if (kind == FrameDecisionKind.Nothing || payload.Length == 0) return true;
            Sends++;
            LastKind = kind;
            LastPayload = payload;
            if (Expected is not null && (kind != FrameDecisionKind.Full || !payload.AsSpan().SequenceEqual(Expected)))
                Violations++;
            return true;
        }
    }

    private sealed class ConstSource : IFrameSource
    {
        private readonly Bgra32Image _img;
        public ConstSource(Bgra32Image img) => _img = img;
        public Bgra32Image RenderNext() => _img;
    }

    private sealed class Rig
    {
        private readonly List<DeviceCandidate> _found = new();
        private readonly FakeScheduler _runtimeScheduler = new();
        private readonly Bgra32Image _canvas;
        private readonly DeviceSessionConfig _cfg;
        public readonly FakeScheduler SessionScheduler = new();
        public readonly List<OpenThemeDocument> FactoryThemes = new();
        public readonly OpenThemeDocument Theme = new() { Name = "Burn theme", RefreshMs = TickMs };
        public readonly FakeLink Link;
        public readonly DeviceRuntime Runtime;
        public DeviceSessionManager? Manager;

        public Rig(string panel, Bgra32Image canvas, bool burnPrevent)
        {
            _canvas = canvas;
            Link = new FakeLink { PanelName = panel };
            _cfg = new DeviceSessionConfig(
                Theme: Theme,
                RotationDegrees: 0,
                Settings: new FrameDeviceSettings(),
                Brightness: 100,
                RenderOptions: new FrameRenderOptions(BurnPrevent: burnPrevent));
            Runtime = new DeviceRuntime(() => _found.ToList(), c => Link, _runtimeScheduler);
        }

        private void NewManager() =>
            Manager = new DeviceSessionManager(
                Runtime,
                id => id == Id ? _cfg : null,
                (doc, options) =>
                {
                    FactoryThemes.Add(doc);
                    return new ConstSource(_canvas);
                },
                SessionScheduler,
                new SchedulerClock(SessionScheduler));

        public void Start()
        {
            NewManager();
            Runtime.StartDiscovery();
            _found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, Serial, ""));
            _runtimeScheduler.Advance(TimeSpan.FromSeconds(2));
        }

        public void Restart()
        {
            Manager!.Dispose();
            NewManager();
        }

        public void Run(TimeSpan by) => SessionScheduler.Advance(by);
    }

    // Independent reference oracle (not BurnShift): out(x,y) = src(clamp(x-dx), clamp(y-dy)), edge repeated.
    private static Bgra32Image RefShift(Bgra32Image s, int dx, int dy)
    {
        int w = s.Width, h = s.Height;
        var px = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sx = Math.Clamp(x - dx, 0, w - 1);
                int sy = Math.Clamp(y - dy, 0, h - 1);
                px[y * w + x] = s.Pixels[sy * w + sx];
            }
        return new Bgra32Image(w, h, px);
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

    private static Bgra32Image Native(string panel)
    {
        DisplayModel model = DisplayModelTable.ByName(panel)!;
        return Canvas(model.Width, model.Height);
    }

    // The last sent frame is a Full frame showing exactly this image.
    private static void AssertShows(Rig rig, Bgra32Image expected)
    {
        Assert.NotNull(rig.Link.LastPayload);
        Assert.Equal(FrameDecisionKind.Full, rig.Link.LastKind);
        Assert.True(rig.Link.LastPayload.AsSpan().SequenceEqual(Le(expected)), "last frame differs from the expected image");
    }

    // 3 h in orbit-step slices: every send is compared with the canvas, and the shown frame is checked at every step.
    private static void AssertNeverShifts(string panel, bool burnPrevent)
    {
        Bgra32Image canvas = Native(panel);
        byte[] expected = Le(canvas);
        var rig = new Rig(panel, canvas, burnPrevent);
        rig.Link.Expected = expected;
        rig.Start();

        int checks = 0;
        for (int minute = 0; minute <= 180; minute += BurnShift.StepMinutes)
        {
            rig.Run(minute == 0 ? TimeSpan.FromMilliseconds(TickMs) : TimeSpan.FromMinutes(BurnShift.StepMinutes));
            Assert.True(rig.Link.Sends > 0, "no frame sent");
            Assert.Equal(0, rig.Link.Violations);
            Assert.True(rig.Link.LastPayload.AsSpan().SequenceEqual(expected), $"shifted at minute {minute}");
            checks++;
        }
        Assert.True(checks > 60, $"only {checks} orbit-step checks");
    }

    // Panel-native portrait canvas: orientation is identity, so the sent frame is the canvas itself.
    [Fact]
    public void Burn_prevent_6_8_sends_frame_shifted_by_1_0_at_3_minutes()
    {
        Bgra32Image canvas = Native("68inch");
        var rig = new Rig("68inch", canvas, burnPrevent: true);
        rig.Start();

        rig.Run(TimeSpan.FromMinutes(2));
        AssertShows(rig, canvas);

        rig.Run(TimeSpan.FromMinutes(1));
        AssertShows(rig, RefShift(canvas, 1, 0));
    }

    // Orbit step 16 (48 min) is (2,-2); step 17 (51 min) is back to (0,0).
    [Fact]
    public void Burn_prevent_6_8_is_back_at_origin_at_51_minutes()
    {
        Bgra32Image canvas = Native("68inch");
        var rig = new Rig("68inch", canvas, burnPrevent: true);
        rig.Start();

        rig.Run(TimeSpan.FromMinutes(48));
        AssertShows(rig, RefShift(canvas, 2, -2));

        rig.Run(TimeSpan.FromMinutes(3));
        AssertShows(rig, canvas);
    }

    // RO8: the shown theme never changes; the source factory is called once, with the same theme document.
    [Fact]
    public void Burn_prevent_6_8_shifts_without_loading_another_theme()
    {
        Bgra32Image canvas = Native("68inch");
        var rig = new Rig("68inch", canvas, burnPrevent: true);
        rig.Start();

        rig.Run(TimeSpan.FromMinutes(6));
        AssertShows(rig, RefShift(canvas, 1, 1));
        Assert.Single(rig.FactoryThemes);
        Assert.True(ReferenceEquals(rig.Theme, rig.FactoryThemes[0]), "factory received a different theme document");
    }

    // RO8/RO9: burnPrevent false on 6.8 never shifts; every sent frame stays unshifted over 3 h.
    [Fact]
    public void Burn_prevent_off_on_6_8_never_shifts_over_3_hours()
    {
        AssertNeverShifts("68inch", burnPrevent: false);
    }

    // RO9: other families (88 inch) have no burn-prevent shift even with burnPrevent true.
    [Fact]
    public void Burn_prevent_on_other_family_88inch_never_shifts_over_3_hours()
    {
        AssertNeverShifts("88inch", burnPrevent: true);
    }

    // Session restart resets the orbit to (0,0): the first frame after restart is unshifted.
    [Fact]
    public void Session_restart_resets_orbit_to_origin()
    {
        Bgra32Image canvas = Native("68inch");
        var rig = new Rig("68inch", canvas, burnPrevent: true);
        rig.Start();

        rig.Run(TimeSpan.FromMinutes(4));
        AssertShows(rig, RefShift(canvas, 1, 0));

        rig.Restart();
        rig.Run(TimeSpan.FromSeconds(10));
        AssertShows(rig, canvas);
    }

    // RO8 "applied after orientation": native landscape canvas on a portrait 6.8 in panel rotates to portrait,
    // and the (1,0) shift moves content by one panel pixel of that rotated buffer.
    [Fact]
    public void Burn_shift_is_applied_after_orientation_in_panel_pixels()
    {
        Bgra32Image canvas = Canvas(2320, 1080);
        Bgra32Image oriented = FrameOrientation.Apply(canvas, "68inch", 0, false);
        Assert.Equal(1080, oriented.Width);
        Assert.Equal(2320, oriented.Height);

        var rig = new Rig("68inch", canvas, burnPrevent: true);
        rig.Start();

        rig.Run(TimeSpan.FromMinutes(2));
        AssertShows(rig, oriented);

        rig.Run(TimeSpan.FromMinutes(1));
        AssertShows(rig, RefShift(oriented, 1, 0));
    }
}
