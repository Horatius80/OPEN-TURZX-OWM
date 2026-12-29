// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 SCOPE3 RED: DisplayUnitsLive.Wire must apply units only when display.units actually changes.
// RED: Wire() calls sessions.ApplyGlobalUnits and weather.SetDisplayUnits on EVERY SettingsViewModel
//      PropertyChanged (TrySet raises Item[] even for unrelated or same-value saves), so every running
//      session's frame source is rebuilt on unrelated setting changes.
// Proxy for ApplyGlobalUnits calls: the session source factory runs once per running session per call.
public sealed class S08ScopeUnitsOnChangeRedTests : IDisposable
{
    private const string Theme = """{"schemaVersion":"1.0","name":"Units","canvas":{"width":640,"height":480},"elements":[]}""";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s08-units-onchange", Guid.NewGuid().ToString("N"));
    private string SettingsDir => Path.Combine(_dir, "settings");
    private string LibraryRoot => Path.Combine(_dir, "themes");

    public S08ScopeUnitsOnChangeRedTests()
    {
        Directory.CreateDirectory(SettingsDir);
        Directory.CreateDirectory(Path.Combine(LibraryRoot, "t1"));
        File.WriteAllText(Path.Combine(LibraryRoot, "t1", "theme.json"), Theme);
        File.WriteAllText(Path.Combine(SettingsDir, "settings.json"), """{"schemaVersion":1,"display":{"units":"metric"}}""");
        File.WriteAllText(Path.Combine(SettingsDir, "devices.json"),
            """{"devices":{"Wch:SN-1":{"name":"A","brightness":100,"activeThemeId":"t1"},"Wch:SN-2":{"name":"B","brightness":100,"activeThemeId":"t1"}}}""");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private sealed class Rig
    {
        public DeviceSessionManager Manager { get; set; } = null!;
        public List<FrameRenderOptions> Options { get; } = new();
    }

    private Rig StartTwoSessions()
    {
        var found = new List<DeviceCandidate>();
        var runtimeSched = new ManualScheduler();
        var sessionSched = new ManualScheduler();
        var runtime = new DeviceRuntime(() => found.ToList(), _ => new FakeLink(), runtimeSched);
        var provider = new DeviceSessionConfigProvider(SettingsDir, LibraryRoot);
        var rig = new Rig();
        rig.Manager = new DeviceSessionManager(runtime, provider.Get,
            (doc, opts) => { rig.Options.Add(opts); return new FakeSource { Doc = doc }; },
            sessionSched, new ManualClock(sessionSched));

        runtime.StartDiscovery();
        found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, "SN-1", ""));
        found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, "SN-2", ""));
        runtimeSched.Advance(TimeSpan.FromSeconds(2));
        sessionSched.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(2, rig.Manager.ActiveSessionCount);
        Assert.All(rig.Options, o => Assert.False(o.Fahrenheit, "precondition: metric at session start"));
        return rig;
    }

    private SettingsViewModel NewVm() =>
        new(new SettingsStoreAdapter(new SettingsStore(SettingsDir)), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

    // S08 SCOPE3 RED test 1: an unrelated setting save must not rebuild any running session's source.
    [Fact]
    public void Unrelated_setting_change_causes_no_units_apply_and_no_source_swap()
    {
        Rig rig = StartTwoSessions();
        SettingsViewModel vm = NewVm();
        int propertyChanges = 0;
        vm.PropertyChanged += (_, _) => propertyChanges++;
        DisplayUnitsLive.Wire(vm, rig.Manager, null);
        int before = rig.Options.Count;

        Assert.True(vm.TrySet("Set.General.Theme", "dark").Accepted);

        Assert.True(propertyChanges > 0, "precondition: the unrelated save must raise PropertyChanged");
        Assert.Equal(before, rig.Options.Count);
    }

    // S08 SCOPE3 RED test 2: saving the units value that is already active must not rebuild sources.
    [Fact]
    public void Same_units_value_again_causes_no_units_apply()
    {
        Rig rig = StartTwoSessions();
        SettingsViewModel vm = NewVm();
        DisplayUnitsLive.Wire(vm, rig.Manager, null);
        Assert.Equal("metric", vm.GetValue("Set.Display.Units"));
        int before = rig.Options.Count;

        Assert.True(vm.TrySet("Set.Display.Units", "metric").Accepted);

        Assert.Equal(before, rig.Options.Count);
    }

    // S08 SCOPE3 guard (passes today): a real metric -> imperial change applies exactly once per session.
    [Fact]
    public void Metric_to_imperial_applies_exactly_once_per_session()
    {
        Rig rig = StartTwoSessions();
        SettingsViewModel vm = NewVm();
        DisplayUnitsLive.Wire(vm, rig.Manager, null);
        int before = rig.Options.Count;

        Assert.True(vm.TrySet("Set.Display.Units", "imperial").Accepted);

        int sessions = rig.Manager.ActiveSessionCount;
        Assert.Equal(before + sessions, rig.Options.Count);
        Assert.Equal(sessions, rig.Options.Skip(before).Count(o => o.Fahrenheit));
    }

    // Manual scheduler: Advance runs due ticks in due-time order; nothing runs on wall-clock time.
    private sealed class ManualScheduler : IDeviceScheduler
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

    private sealed class ManualClock : ITimeSource
    {
        private readonly ManualScheduler _s;
        public ManualClock(ManualScheduler s) => _s = s;
        public long MonotonicMs => (long)_s.Now.TotalMilliseconds;
    }

    private sealed class FakeLink : IDeviceLink, IDeviceIdentity
    {
        public string? PanelName => "88inch";
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    private sealed class FakeSource : IFrameSource
    {
        public OpenThemeDocument Doc { get; init; } = new();
        public Bgra32Image RenderNext() => new(64, 32, new uint[64 * 32]);
    }
}
