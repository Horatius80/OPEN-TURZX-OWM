// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

// T1243: a slow weather server must not block the window or the panel.
#pragma warning disable xUnit1031 // deliberate blocking: the test proves the API does not block
public sealed class WeatherServiceLockTests
{
    private const int WaitMs = 2_000;
    private const string Sample =
        "{\"main\":{\"temp\":21.4,\"feels_like\":20.9,\"temp_min\":19.8,\"temp_max\":23.1,\"humidity\":55}," +
        "\"weather\":[{\"id\":801,\"description\":\"few clouds\",\"icon\":\"02d\"}]," +
        "\"wind\":{\"speed\":3.6,\"deg\":225},\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";

    private readonly FakeClock _clock = new();
    private readonly SlowHandler _http = new();

    private sealed class FakeClock : ITimeSource
    {
        private long _now;
        public long MonotonicMs => Interlocked.Read(ref _now);
        public void Advance(long ms) => Interlocked.Add(ref _now, ms);
    }

    private sealed class NullLog : IWeatherLog
    {
        public void Write(string line) { }
    }

    // Every request waits until Gate opens.
    private sealed class SlowHandler : HttpMessageHandler
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public ManualResetEventSlim Entered { get; } = new();
        public ManualResetEventSlim Gate { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Entered.Set();
            Gate.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sample) });
        }
    }

    private static WeatherSettings City(double lat) =>
        new("0123456789abcdef0123456789abcdef", "metric", 30, "auto", "short", lat, 14.42, "Prague CZ");

    private WeatherService NewService() => new(City(50.08), _http, _clock, new NullLog()) { Demand = true };

    // Starts the call and waits until its request hangs in the server.
    private Task StartSlow(Action call)
    {
        Task running = Task.Run(call);
        Assert.True(_http.Entered.Wait(10_000), "no request was sent");
        return running;
    }

    private void Release(Task running)
    {
        _http.Gate.Set();
        Assert.True(running.Wait(10_000), "the fetch did not end");
    }

    [Fact]
    public void CurrentAndApplySettings_DoNotWaitForTheServer()
    {
        WeatherService svc = NewService();
        Task fetch = StartSlow(svc.Tick);

        bool read = Task.Run(() => svc.Current).Wait(WaitMs);
        bool applied = Task.Run(() => svc.ApplySettings(City(50.08))).Wait(WaitMs);
        Release(fetch);

        Assert.True(read, "Current waited for the server");
        Assert.True(applied, "ApplySettings waited for the server");
        Assert.Equal(WeatherState.Ok, svc.Current.State);
    }

    [Fact]
    public void SecondTickDuringAFetch_ReturnsAndSendsNothing()
    {
        WeatherService svc = NewService();
        Task fetch = StartSlow(svc.Tick);

        bool returned = Task.Run(svc.Tick).Wait(WaitMs);
        Release(fetch);

        Assert.True(returned, "the second Tick waited");
        Assert.Equal(1, _http.Calls);
    }

    [Fact]
    public void CityChangedDuringAFetch_OldAnswerIsThrownAway()
    {
        WeatherService svc = NewService();
        Task fetch = StartSlow(svc.Tick);

        bool applied = Task.Run(() => svc.ApplySettings(City(48.15))).Wait(WaitMs);
        Release(fetch);

        Assert.True(applied, "ApplySettings waited for the server");
        Assert.NotEqual(WeatherState.Ok, svc.Current.State);
        svc.Tick();
        Assert.Equal(2, _http.Calls);
        Assert.Equal(WeatherState.Ok, svc.Current.State);
    }

    [Fact]
    public void RefreshPressedDuringAFetch_RunsOnceAfterIt()
    {
        WeatherService svc = NewService();
        Task fetch = StartSlow(svc.RefreshNow);
        _clock.Advance(11_000);

        bool returned = Task.Run(svc.RefreshNow).Wait(WaitMs);
        Release(fetch);

        Assert.True(returned, "the second refresh waited");
        Assert.Equal(2, _http.Calls);
    }
}
