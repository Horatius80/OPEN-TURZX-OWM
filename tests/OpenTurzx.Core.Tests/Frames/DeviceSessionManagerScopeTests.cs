// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S08 4.5 SCOPE8 / A43: two concurrent sessions (88inch + 480x480) keep their own rotation, brightness,
// theme and render options; link ops and frame-source factory calls never leak across sessions.
// RED: DeviceSessionManager does not apply DeviceSessionConfig.Brightness to the link, and the factory
// receives the stub default FrameRenderOptions instead of the per-session RenderOptions.
public class DeviceSessionManagerScopeTests
{
    private const string Serial88 = "SN-88";
    private const string Serial480 = "SN-480";
    private const string Id88 = "Wch:SN-88";
    private const string Id480 = "Wch:SN-480";

    // Fake scheduler: Advance runs due ticks in due-time order.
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

    // Per-transport fake: records its own control ops and counts its own frame sends.
    private sealed class FakeLink : IDeviceLink, IDeviceIdentity
    {
        public string? PanelName { get; init; }
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public List<string> Log { get; } = new();
        public int SendCount { get; private set; }

        public bool Open() { Log.Add("open"); return true; }
        public void Close() => Log.Add("close");
        public bool SetBrightness(int percent) { Log.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { Log.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() { Log.Add("poweroff"); return true; }
        public bool Wake() { Log.Add("wake"); return true; }

        public bool Send(FrameDecisionKind kind, byte[] payload)
        {
            SendCount++;
            return true;
        }
    }

    private sealed class FakeSource : IFrameSource
    {
        public FakeSource(OpenThemeDocument doc) => Doc = doc;
        public OpenThemeDocument Doc { get; }
        public int Renders { get; private set; }

        public Bgra32Image RenderNext()
        {
            Renders++;
            var px = new uint[64 * 32];
            Array.Fill(px, 0xFF000000u | (uint)Renders);
            return new Bgra32Image(64, 32, px);
        }
    }

    private sealed class Rig
    {
        public readonly List<DeviceCandidate> Found = new();
        public readonly FakeScheduler RuntimeScheduler = new();
        public readonly FakeScheduler SessionScheduler = new();
        public readonly Dictionary<string, FakeLink> Links = new();
        public readonly List<(OpenThemeDocument Doc, FrameRenderOptions Options)> FactoryCalls = new();
        public readonly List<FakeSource> Sources = new();
        public readonly Dictionary<string, string> PanelBySerial = new()
        {
            [Serial88] = "88inch",
            [Serial480] = "480x480",
        };
        public readonly DeviceRuntime Runtime;
        public Func<string, DeviceSessionConfig?> Config = _ => null;
        public DeviceSessionManager? Manager;

        public Rig()
        {
            Runtime = new DeviceRuntime(
                () => Found.ToList(),
                c =>
                {
                    var link = new FakeLink { PanelName = PanelBySerial[c.Serial] };
                    Links[$"Wch:{c.Serial}"] = link;
                    return link;
                },
                RuntimeScheduler);
        }

        public void Start()
        {
            Manager = new DeviceSessionManager(
                Runtime,
                id => Config(id),
                (doc, options) =>
                {
                    FactoryCalls.Add((doc, options));
                    var src = new FakeSource(doc);
                    Sources.Add(src);
                    return src;
                },
                SessionScheduler,
                new SchedulerClock(SessionScheduler));
            Runtime.StartDiscovery();
        }

        public void Add(string serial) =>
            Found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, serial, ""));

        public void Discover() => RuntimeScheduler.Advance(TimeSpan.FromSeconds(2));

        public void Run(TimeSpan by) => SessionScheduler.Advance(by);
    }

    private static Rig TwoDeviceRig(out OpenThemeDocument themeA, out OpenThemeDocument themeB,
        out FrameRenderOptions optsA, out FrameRenderOptions optsB)
    {
        themeA = new OpenThemeDocument { Name = "Theme 88" };
        themeB = new OpenThemeDocument { Name = "Theme 480" };
        optsA = new FrameRenderOptions(HideData: true, Fahrenheit: true, OfflineClock: false, BurnPrevent: false);
        // SCOPE11: Fahrenheit is the global display.fahrenheit (true here) for every session; no per-device unit.
        optsB = new FrameRenderOptions(HideData: false, Fahrenheit: true, OfflineClock: true, BurnPrevent: true);
        var cfgs = new Dictionary<string, DeviceSessionConfig>
        {
            [Id88] = new DeviceSessionConfig(themeA, 90, new FrameDeviceSettings(), Brightness: 40, RenderOptions: optsA),
            [Id480] = new DeviceSessionConfig(themeB, 270, new FrameDeviceSettings(), Brightness: 75, RenderOptions: optsB),
        };
        var rig = new Rig { Config = id => cfgs.TryGetValue(id, out DeviceSessionConfig? c) ? c : null };
        rig.Start();
        rig.Add(Serial88);
        rig.Add(Serial480);
        rig.Discover();
        return rig;
    }

    // A43: each device's link gets only its own rotation and brightness; panel identity stays per serial.
    [Fact]
    public void Two_concurrent_sessions_keep_their_own_panel_rotation_and_brightness_ops()
    {
        Rig rig = TwoDeviceRig(out _, out _, out _, out _);
        rig.Run(TimeSpan.FromSeconds(5));

        Assert.Equal(2, rig.Manager!.ActiveSessionCount);
        FakeLink a = rig.Links[Id88];
        FakeLink b = rig.Links[Id480];
        Assert.Equal("88inch", a.PanelName);
        Assert.Equal("480x480", b.PanelName);

        Assert.Contains("rotation:90", a.Log);
        Assert.Contains("rotation:270", b.Log);
        Assert.DoesNotContain("rotation:270", a.Log);
        Assert.DoesNotContain("rotation:90", b.Log);

        Assert.Contains("brightness:40", a.Log);
        Assert.Contains("brightness:75", b.Log);
        Assert.DoesNotContain("brightness:75", a.Log);
        Assert.DoesNotContain("brightness:40", b.Log);

        Assert.True(a.SendCount >= 2, $"88inch session sent {a.SendCount} frames");
        Assert.True(b.SendCount >= 2, $"480x480 session sent {b.SendCount} frames");
    }

    // A43: each frame-source factory call receives the theme doc and that session's own render options.
    [Fact]
    public void Each_session_factory_call_gets_its_own_theme_and_render_options()
    {
        Rig rig = TwoDeviceRig(out OpenThemeDocument themeA, out OpenThemeDocument themeB,
            out FrameRenderOptions optsA, out FrameRenderOptions optsB);
        rig.Run(TimeSpan.FromSeconds(3));

        Assert.Equal(2, rig.FactoryCalls.Count);
        (OpenThemeDocument Doc, FrameRenderOptions Options) callA = rig.FactoryCalls.Single(c => ReferenceEquals(c.Doc, themeA));
        (OpenThemeDocument Doc, FrameRenderOptions Options) callB = rig.FactoryCalls.Single(c => ReferenceEquals(c.Doc, themeB));
        Assert.Equal(optsA, callA.Options);
        Assert.Equal(optsB, callB.Options);
        Assert.True(callA.Options.Fahrenheit && callB.Options.Fahrenheit, "SCOPE11: every session uses the global display.fahrenheit");

        Assert.True(rig.Sources.Single(s => ReferenceEquals(s.Doc, themeA)).Renders >= 1, "88inch source never rendered");
        Assert.True(rig.Sources.Single(s => ReferenceEquals(s.Doc, themeB)).Renders >= 1, "480x480 source never rendered");
    }

    // A43: changing device 1 (theme swap) issues no link op on device 2 and rebuilds only device 1's source.
    [Fact]
    public void Changing_device_1_theme_leaves_device_2_link_ops_untouched_and_keeps_its_options()
    {
        Rig rig = TwoDeviceRig(out _, out OpenThemeDocument themeB, out FrameRenderOptions optsA, out _);
        rig.Run(TimeSpan.FromSeconds(3));
        FakeLink b = rig.Links[Id480];
        List<string> bLogBefore = b.Log.ToList();
        var themeA2 = new OpenThemeDocument { Name = "Theme 88 v2" };

        rig.Manager!.SetActiveTheme(Id88, themeA2);

        Assert.Equal(bLogBefore, b.Log);
        (OpenThemeDocument Doc, FrameRenderOptions Options) swapped = rig.FactoryCalls.Single(c => ReferenceEquals(c.Doc, themeA2));
        Assert.Equal(optsA, swapped.Options);
        Assert.Equal(2, rig.FactoryCalls.Count(c => ReferenceEquals(c.Doc, themeB) || ReferenceEquals(c.Doc, themeA2)));
    }
}
