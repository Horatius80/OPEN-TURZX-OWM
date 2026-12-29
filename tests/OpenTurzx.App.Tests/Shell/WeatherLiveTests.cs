// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using Vm = OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S07 sec 1.5 (refresh interval, demand), 1.7 (states), 3 (key storage); S03 weather seam.
// Production composition: ONE WeatherService from the settings dir, shared by WeatherViewModel source and renderer.
// Fake HTTP handler, fake clock, manual scheduler, reversible fake DPAPI. No network, no window.
// RED: WeatherLiveComposer.Compose / WeatherServiceStateSource are stubs (service null, state NoKey).
public sealed class WeatherLiveTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const long MinMs = 60_000;
    private const string Payload =
        "{\"main\":{\"temp\":21.4,\"feels_like\":20.9,\"temp_min\":19.8,\"temp_max\":23.1,\"humidity\":55}," +
        "\"weather\":[{\"id\":801,\"description\":\"few clouds\",\"icon\":\"02d\"}]," +
        "\"wind\":{\"speed\":3.6,\"deg\":225},\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ares-s07-live-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly CountingHandler _http = new();
    private readonly ManualScheduler _scheduler = new();

    public WeatherLiveTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Production_composer_builds_one_service_and_one_refresh_job()
    {
        SaveSettings(Key, refreshMinutes: 30);

        using WeatherLive live = Compose(testMode: false);

        Assert.NotNull(live.Service);
        Assert.IsType<WeatherServiceStateSource>(live.Source);
        Assert.Equal(1, _scheduler.Registered);
    }

    [Fact]
    public void Stored_key_and_valid_payload_after_refresh_sets_vm_ok_and_renderer_city_temperature()
    {
        SaveSettings(Key, refreshMinutes: 30);
        using WeatherLive live = Compose(testMode: false);
        Assert.NotNull(live.Service);
        live.Service!.Demand = true;

        _scheduler.Tick();

        Assert.Equal(1, _http.Calls);
        Assert.Equal(Vm.WeatherState.Ok, live.Source.State);
        using TelemetryEngine engine = NewEngine();
        WeatherReading? reading = new EngineRenderData(engine, live.Service).Weather?.Current;
        Assert.NotNull(reading);
        Assert.Equal("Prague CZ", reading!.City);
        Assert.Equal(21.4, reading.Temp);
    }

    [Fact]
    public void No_key_maps_to_NoKey_without_network_and_renderer_reads_no_values()
    {
        SaveSettings(string.Empty, refreshMinutes: 30);
        using WeatherLive live = Compose(testMode: false);
        Assert.NotNull(live.Service);
        live.Service!.Demand = true;

        _scheduler.Tick();

        Assert.Equal(0, _http.Calls);
        Assert.Equal(Vm.WeatherState.NoKey, live.Source.State);
        using TelemetryEngine engine = NewEngine();
        WeatherReading? reading = new EngineRenderData(engine, live.Service).Weather?.Current;
        Assert.NotNull(reading);
        Assert.Equal(WeatherState.NoKey, reading!.State);
        Assert.Null(reading.Temp);
        Assert.Equal(string.Empty, reading.Text);
    }

    [Fact]
    public void Refresh_is_periodic_at_the_settings_interval_via_the_scheduler()
    {
        SaveSettings(Key, refreshMinutes: 30);
        using WeatherLive live = Compose(testMode: false);
        Assert.NotNull(live.Service);
        live.Service!.Demand = true;

        _scheduler.Tick();
        Assert.Equal(1, _http.Calls);

        _clock.Advance(29 * MinMs);
        _scheduler.Tick();
        Assert.Equal(1, _http.Calls);

        _clock.Advance(1 * MinMs);
        _scheduler.Tick();
        Assert.Equal(2, _http.Calls);
    }

    [Fact]
    public void Test_mode_creates_no_service_no_refresh_job_and_no_network()
    {
        SaveSettings(Key, refreshMinutes: 30);
        using WeatherLive live = Compose(testMode: true);

        Assert.Null(live.Service);
        Assert.Equal(0, _scheduler.Registered);
        Assert.Equal(Vm.WeatherState.NoKey, live.Source.State);

        _clock.Advance(120 * MinMs);
        _scheduler.Tick();
        Assert.Equal(0, _http.Calls);
    }

    [Fact]
    public void Dispose_stops_periodic_refresh()
    {
        SaveSettings(Key, refreshMinutes: 30);
        WeatherLive live = Compose(testMode: false);
        Assert.NotNull(live.Service);
        live.Service!.Demand = true;
        _scheduler.Tick();
        Assert.Equal(1, _http.Calls);

        live.Dispose();
        _clock.Advance(60 * MinMs);
        _scheduler.Tick();

        Assert.Equal(0, _scheduler.Registered);
        Assert.Equal(1, _http.Calls);
    }

    private WeatherLive Compose(bool testMode) =>
        WeatherLiveComposer.Compose(_dir, testMode, new ReversingProtector(), _http, _clock, _scheduler, new NullLog());

    private void SaveSettings(string apiKey, int refreshMinutes) =>
        new WeatherStorage(_dir, new ReversingProtector()).SaveSettings(
            new WeatherSettings(apiKey, "metric", refreshMinutes, "auto", "short", 50.08, 14.42, "Prague CZ"));

    private TelemetryEngine NewEngine() =>
        new(_clock, new NoReadScheduler(), Array.Empty<ITelemetryProvider>());

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Payload, Encoding.UTF8, "application/json"),
            });
        }
    }

    // Manual scheduler: Tick() runs every live registration once; Dispose of a registration removes it.
    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();

        public int Registered => _ticks.Count;

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add(tick);
            return new Registration(this, tick);
        }

        public void Tick()
        {
            foreach (Action a in _ticks.ToArray()) a();
        }

        private void Remove(Action a) => _ticks.Remove(a);

        private sealed class Registration : IDisposable
        {
            private readonly ManualScheduler _owner;
            private readonly Action _tick;
            public Registration(ManualScheduler owner, Action tick) { _owner = owner; _tick = tick; }
            public void Dispose() => _owner.Remove(_tick);
        }
    }

    private sealed class NoReadScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub) =>
            throw new NotSupportedException("S07 weather tests register no telemetry providers.");
    }

    private sealed class NullLog : IWeatherLog
    {
        public void Write(string line) { }
    }

    // Reversible fake DPAPI (test only; the real CurrentUser adapter is app layer).
    private sealed class ReversingProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Reverse().ToArray();
        public byte[] Unprotect(byte[] cipher) => cipher.Reverse().ToArray();
    }
}
