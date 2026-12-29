// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using CoreWeather = OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 SCOPE3 / SCOPE11: a Set.Display.Units save through the production settings path reaches running
// device sessions and the weather service without reconnect and without waiting for the 15 s poll.
// RED: no settings-changed hook exists in the App composition (DisplayUnitsLive is a no-op stub), so
//      sessions keep the Fahrenheit=false options from session start and WeatherService keeps metric.
public sealed class S08ScopeUnitsLiveRedTests : IDisposable
{
    private const string Theme = """{"schemaVersion":"1.0","name":"Units","canvas":{"width":640,"height":480},"elements":[]}""";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s08-units-live", Guid.NewGuid().ToString("N"));
    private string SettingsDir => Path.Combine(_dir, "settings");
    private string LibraryRoot => Path.Combine(_dir, "themes");

    public S08ScopeUnitsLiveRedTests()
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

    // S08 SCOPE3 test 1: a running session must pick up a units save without reconnect.
    [Fact]
    public async Task Units_save_reaches_running_sessions_without_reconnect()
    {
        var found = new List<DeviceCandidate>();
        var runtimeSched = new ManualScheduler();
        var sessionSched = new ManualScheduler();
        var runtime = new DeviceRuntime(() => found.ToList(), _ => new FakeLink(), runtimeSched);
        var provider = new DeviceSessionConfigProvider(SettingsDir, LibraryRoot);
        var factoryOptions = new List<FrameRenderOptions>();
        var manager = new DeviceSessionManager(runtime, provider.Get,
            (doc, opts) => { factoryOptions.Add(opts); return new FakeSource { Doc = doc }; },
            sessionSched, new ManualClock(sessionSched));

        runtime.StartDiscovery();
        found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, "SN-1", ""));
        found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, "SN-2", ""));
        runtimeSched.Advance(TimeSpan.FromSeconds(2));
        sessionSched.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(2, manager.ActiveSessionCount);
        Assert.NotEmpty(factoryOptions);
        Assert.All(factoryOptions, o => Assert.False(o.Fahrenheit, "precondition: metric at session start"));

        var store = new SettingsStoreAdapter(new SettingsStore(SettingsDir));
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());
        DisplayUnitsLive.Wire(vm, manager, null);
        int before = factoryOptions.Count;

        Assert.True(vm.TrySet("Set.Display.Units", "imperial").Accepted);
        await vm.FlushAsync();
        sessionSched.Advance(TimeSpan.FromSeconds(2));

        int imperialFrames = factoryOptions.Skip(before).Count(o => o.Fahrenheit);
        Assert.True(imperialFrames >= 2,
            $"both sessions must render Fahrenheit after a units save without reconnect; got {imperialFrames} imperial source(s)");
    }

    // S08 SCOPE3 / SCOPE11 test 2: the weather service gets the new units on the save itself, not on the 15 s tick.
    [Fact]
    public async Task Units_save_sets_weather_display_units_immediately_without_waiting_for_tick()
    {
        var scheduler = new QuietScheduler();
        WeatherLive live = WeatherLiveComposer.Compose(SettingsDir, false, new PlainProtector(), new OfflineHandler(),
            new FixedClock(), scheduler, new NullWeatherLog());
        Assert.NotNull(live.Service);

        var store = new SettingsStoreAdapter(new SettingsStore(SettingsDir));
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());
        DisplayUnitsLive.Wire(vm, null, live.Service);

        Assert.True(vm.TrySet("Set.Display.Units", "imperial").Accepted);
        await vm.FlushAsync();

        Assert.Equal("imperial", live.Service!.DisplayUnits);
    }

    // Registers the periodic job but never runs it: any units change must come from the save path itself.
    private sealed class QuietScheduler : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new NoopHandle();

        private sealed class NoopHandle : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class FixedClock : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class PlainProtector : CoreWeather.ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain;
        public byte[] Unprotect(byte[] cipher) => cipher;
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private sealed class NullWeatherLog : CoreWeather.IWeatherLog
    {
        public void Write(string line) { }
    }
}
