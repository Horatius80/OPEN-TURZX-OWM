// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

// S07 sec 5 service RED: T08 T10 T11 T12 T13 T15 T16 T17 T20 T22.
// Fake HTTP handler, fake clock (ITimeSource), capturing logger. No timers, no network.
public sealed class WeatherServiceTests
{
    private const string GoodKey = "0123456789abcdef0123456789abcdef";
    private const string OtherKey = "fedcba9876543210fedcba9876543210";
    private const string Sentinel = "SentinelKeyZZ9f3a7c1e5b2d8a4c6e0f";
    private const long SecMs = 1_000;
    private const long MinMs = 60_000;
    private const string Sample =
        "{\"main\":{\"temp\":21.4,\"feels_like\":20.9,\"temp_min\":19.8,\"temp_max\":23.1,\"humidity\":55}," +
        "\"weather\":[{\"id\":801,\"description\":\"few clouds\",\"icon\":\"02d\"}]," +
        "\"wind\":{\"speed\":3.6,\"deg\":225},\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class FakeLog : IWeatherLog
    {
        public List<string> Lines { get; } = new();
        public void Write(string line) => Lines.Add(line);
    }

    // Call n (1-based) is answered by Respond(n). Exceptions from Respond surface as transport errors.
    private sealed class FakeHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public Func<int, HttpResponseMessage> Respond { get; set; } = _ => Reply(HttpStatusCode.OK, Sample);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            try
            {
                return Task.FromResult(Respond(Calls));
            }
            catch (Exception e)
            {
                return Task.FromException<HttpResponseMessage>(e);
            }
        }
    }

    // S08 SCOPE11 / S07 sec 2 RED: live weather parses with the global display.units (imperial) even when the
    // stored weather-settings Units say metric. Expected values come from the imperial parse of the same body.
    [Fact]
    public void SCOPE11_LiveWeather_DisplayUnitsImperial_ShowsFahrenheitAndMph_OverStoredMetric()
    {
        var svc = new WeatherService(Settings(), new UnitsSampleHandler(), new FakeClock(), new FakeLog()) { Demand = true };
        svc.SetDisplayUnits("imperial");
        svc.RefreshNow();

        WeatherReading reading = svc.Current;
        WeatherReading imperial = WeatherParser.Parse(Sample, "imperial");
        WeatherReading metric = WeatherParser.Parse(Sample, "metric");

        Assert.Equal(WeatherState.Ok, reading.State);
        Assert.NotEqual(metric.Temp, imperial.Temp);
        Assert.Equal(imperial.Temp, reading.Temp);
        Assert.Equal(imperial.Feels, reading.Feels);
        Assert.Equal(imperial.Wind, reading.Wind);
    }

    private sealed class UnitsSampleHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sample) });
    }

    // T297: language source (app UI language) wins over CurrentUICulture; null keeps CurrentUICulture.
    [Theory]
    [InlineData(true, "lang=en")]
    [InlineData(false, "lang=cz")]
    public void T297_LanguageSource_DrivesLangParam(bool withSource, string expected)
    {
        var prev = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("cs");
            string? uri = null;
            var http = new FakeHandler();
            http.Respond = _ => Reply(HttpStatusCode.OK, Sample);
            var capture = new UriCapture(http, u => uri = u);
            var svc = new WeatherService(Settings(), capture, new FakeClock(), new FakeLog()) { Demand = true, LanguageSource = withSource ? () => "en" : null };
            svc.RefreshNow();
            Assert.NotNull(uri);
            Assert.Contains(expected, uri);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = prev;
        }
    }

    private sealed class UriCapture : DelegatingHandler
    {
        private readonly Action<string> _on;
        public UriCapture(HttpMessageHandler inner, Action<string> on) : base(inner) { _on = on; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _on(request.RequestUri!.ToString());
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record Ctx(WeatherService Svc, FakeClock Clock, FakeHandler Http, FakeLog Log);

    private static HttpResponseMessage Reply(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body) };

    private static HttpResponseMessage RetryAfter(int seconds)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return response;
    }

    private static WeatherSettings Settings(string key = GoodKey, int refresh = 30, double lat = 50.08, double lon = 14.42) =>
        new(key, "metric", refresh, "auto", "short", lat, lon, "Prague CZ");

    private static Ctx Make(WeatherSettings settings, bool demand = true)
    {
        var clock = new FakeClock();
        var http = new FakeHandler();
        var log = new FakeLog();
        var svc = new WeatherService(settings, http, clock, log) { Demand = demand };
        return new Ctx(svc, clock, http, log);
    }

    // Advance the fake clock by ms, then run one scheduler pass.
    private static void Step(Ctx t, long ms)
    {
        t.Clock.Advance(ms);
        t.Svc.Tick();
    }

    // Run passes every minute until the fake clock reaches targetMs (exact multiple of one minute).
    private static void RunTo(Ctx t, long targetMs)
    {
        while (t.Clock.MonotonicMs < targetMs)
        {
            Step(t, MinMs);
        }
    }

    [Fact]
    public void T08_CacheServesReadsUntilRefreshIntervalElapses()
    {
        var t = Make(Settings(refresh: 30));
        t.Svc.Tick();
        Assert.Equal(1, t.Http.Calls);

        Step(t, 29 * MinMs);
        Assert.Equal(1, t.Http.Calls);
        Assert.Equal(WeatherState.Ok, t.Svc.Current.State);

        Step(t, MinMs);
        Assert.Equal(2, t.Http.Calls);
    }

    [Fact]
    public void T10_FailureBackoffDoublesFromOneMinuteAndSticksAtOneMinuteSteps()
    {
        var t = Make(Settings(refresh: 30));
        t.Http.Respond = _ => Reply(HttpStatusCode.InternalServerError, "{}");

        t.Svc.Tick();                                   // failure 1 at +0 -> wait 1 min
        Assert.Equal(1, t.Http.Calls);
        Assert.Equal(WeatherState.BadResponse, t.Svc.Current.State);

        Step(t, MinMs - SecMs);
        Assert.Equal(1, t.Http.Calls);
        Step(t, SecMs);                                 // +1 min -> failure 2, wait 2 min
        Assert.Equal(2, t.Http.Calls);

        Step(t, 2 * MinMs - SecMs);
        Assert.Equal(2, t.Http.Calls);
        Step(t, SecMs);                                 // +3 min -> failure 3, wait 4 min
        Assert.Equal(3, t.Http.Calls);

        Step(t, 4 * MinMs - SecMs);
        Assert.Equal(3, t.Http.Calls);
        Step(t, SecMs);                                 // +7 min -> failure 4, wait 8 min
        Assert.Equal(4, t.Http.Calls);

        Step(t, 8 * MinMs - SecMs);
        Assert.Equal(4, t.Http.Calls);
        Step(t, SecMs);                                 // +15 min
        Assert.Equal(5, t.Http.Calls);
    }

    [Fact]
    public void T10_BackoffIsCappedAtRefreshInterval()
    {
        var t = Make(Settings(refresh: 10));
        t.Http.Respond = _ => Reply(HttpStatusCode.InternalServerError, "{}");

        t.Svc.Tick();                                   // +0  fail 1, wait 1
        Step(t, MinMs);                                 // +1  fail 2, wait 2
        Step(t, 2 * MinMs);                             // +3  fail 3, wait 4
        Step(t, 4 * MinMs);                             // +7  fail 4, wait min(10, 8) = 8
        Step(t, 8 * MinMs);                             // +15 fail 5, wait min(10, 16) = 10
        Assert.Equal(5, t.Http.Calls);

        Step(t, 10 * MinMs - SecMs);
        Assert.Equal(5, t.Http.Calls);
        Step(t, SecMs);                                 // +25 min
        Assert.Equal(6, t.Http.Calls);
    }

    [Fact]
    public void T10_SuccessResetsBackoffToOneMinute()
    {
        var t = Make(Settings(refresh: 30));
        t.Http.Respond = n => n == 2 ? Reply(HttpStatusCode.OK, Sample) : Reply(HttpStatusCode.InternalServerError, "{}");

        t.Svc.Tick();                                   // +0  fail 1
        Step(t, MinMs);                                 // +1  success, cache until +31
        Assert.Equal(2, t.Http.Calls);
        Assert.Equal(WeatherState.Ok, t.Svc.Current.State);

        Step(t, 30 * MinMs - SecMs);                    // +31 - 1 s: still cached
        Assert.Equal(2, t.Http.Calls);
        Step(t, SecMs);                                 // +31 min: refresh fails (fail 1 after reset)
        Assert.Equal(3, t.Http.Calls);

        Step(t, MinMs - SecMs);
        Assert.Equal(3, t.Http.Calls);
        Step(t, SecMs);                                 // +32 min: wait was 1 min, not 2
        Assert.Equal(4, t.Http.Calls);
    }

    [Fact]
    public void T11_Http429HonoursRetryAfterSeconds()
    {
        var t = Make(Settings());
        t.Http.Respond = n => n == 1 ? RetryAfter(120) : Reply(HttpStatusCode.OK, Sample);

        t.Svc.Tick();
        Assert.Equal(1, t.Http.Calls);
        Assert.Equal(WeatherState.RateLimited, t.Svc.Current.State);

        Step(t, 119 * SecMs);
        Assert.Equal(1, t.Http.Calls);
        Step(t, SecMs);                                 // +120 s
        Assert.Equal(2, t.Http.Calls);
        Assert.Equal(WeatherState.Ok, t.Svc.Current.State);
    }

    [Fact]
    public void T11_Http429RetryAfterIsCappedAtSixtyMinutes()
    {
        var t = Make(Settings());
        t.Http.Respond = n => n == 1 ? RetryAfter(99999) : Reply(HttpStatusCode.OK, Sample);

        t.Svc.Tick();
        Assert.Equal(WeatherState.RateLimited, t.Svc.Current.State);

        Step(t, 60 * MinMs - SecMs);
        Assert.Equal(1, t.Http.Calls);
        Step(t, SecMs);                                 // +60 min cap
        Assert.Equal(2, t.Http.Calls);
    }

    [Fact]
    public void T12_Http401StopsPollingUntilKeyChanges()
    {
        var t = Make(Settings());
        t.Http.Respond = n => n == 1 ? Reply(HttpStatusCode.Unauthorized, "{}") : Reply(HttpStatusCode.OK, Sample);

        t.Svc.Tick();
        Assert.Equal(WeatherState.InvalidKey, t.Svc.Current.State);

        RunTo(t, 10 * 60 * MinMs);                      // 10 fake hours
        Assert.Equal(1, t.Http.Calls);

        t.Svc.ApplySettings(Settings(key: OtherKey));
        t.Svc.Tick();
        Assert.Equal(2, t.Http.Calls);
        Assert.Equal(WeatherState.Ok, t.Svc.Current.State);
    }

    [Fact]
    public void T13_StaleServedAfterFailuresThenNullAtThreeHundredPercentOfRefreshAgeLimit()
    {
        var t = Make(Settings(refresh: 30));
        t.Http.Respond = n => n == 1 ? Reply(HttpStatusCode.OK, Sample) : throw new HttpRequestException("network down");

        t.Svc.Tick();
        Assert.Equal(21.4, t.Svc.Current.Temp);

        RunTo(t, 170 * MinMs);
        Assert.Equal(WeatherState.Stale, t.Svc.Current.State);
        Assert.Equal(21.4, t.Svc.Current.Temp);

        RunTo(t, 181 * MinMs);                          // age 181 min > max(3 x 30, 180) = 180
        Assert.Null(t.Svc.Current.Temp);
        Assert.Equal(WeatherState.Offline, t.Svc.Current.State);
    }

    [Fact]
    public void T13_StaleLimitWithRefreshOneHundredIsThreeHundredMinutes()
    {
        var t = Make(Settings(refresh: 100));
        t.Http.Respond = n => n == 1 ? Reply(HttpStatusCode.OK, Sample) : throw new HttpRequestException("network down");

        t.Svc.Tick();
        RunTo(t, 299 * MinMs);
        Assert.Equal(WeatherState.Stale, t.Svc.Current.State);
        Assert.Equal(21.4, t.Svc.Current.Temp);

        RunTo(t, 301 * MinMs);                          // age 301 min > 300
        Assert.Null(t.Svc.Current.Temp);
        Assert.Equal(WeatherState.Offline, t.Svc.Current.State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<your-api-key>")]
    public void T15_NoKeyOrPlaceholderMakesZeroCallsAndReportsNoKey(string key)
    {
        var t = Make(Settings(key: key));
        t.Svc.Tick();
        RunTo(t, 120 * MinMs);

        Assert.Equal(0, t.Http.Calls);
        Assert.Equal(WeatherState.NoKey, t.Svc.Current.State);
        Assert.Equal(string.Empty, t.Svc.Current.Text);
        Assert.Null(t.Svc.Current.Temp);
    }

    [Fact]
    public void T16_NoLocationMakesZeroCallsAndReportsNoLocation()
    {
        var t = Make(Settings(lat: double.NaN, lon: double.NaN));
        t.Svc.Tick();
        RunTo(t, 60 * MinMs);

        Assert.Equal(0, t.Http.Calls);
        Assert.Equal(WeatherState.NoLocation, t.Svc.Current.State);
    }

    // T388: default settings (0,0, no label) mean "no city saved", not a place to query.
    [Fact]
    public void Tick_DoesNotFetch_WhenLocationIsZeroZero()
    {
        var t = Make(Settings(lat: 0, lon: 0) with { Label = "" });
        t.Svc.Tick();
        t.Svc.RefreshNow();

        Assert.Equal(0, t.Http.Calls);
        Assert.Equal(WeatherState.NoLocation, t.Svc.Current.State);
    }

    [Fact]
    public void Tick_Fetches_WhenZeroZeroHasLabel()
    {
        var t = Make(Settings(lat: 0, lon: 0));
        t.Svc.Tick();

        Assert.Equal(1, t.Http.Calls);
    }

    [Fact]
    public void T17_NoDemandMakesZeroCallsInTwoHours()
    {
        var t = Make(Settings(), demand: false);
        t.Svc.Tick();
        RunTo(t, 120 * MinMs);

        Assert.Equal(0, t.Http.Calls);
    }

    [Theory]
    [InlineData(0)]   // T04 missing main.temp -> bad-response
    [InlineData(1)]   // T11 HTTP 429 -> rate-limited
    [InlineData(2)]   // T12 HTTP 401 -> invalid-key
    [InlineData(3)]   // T13 failures past age limit -> offline
    public void T20_NoLogLineOrStateTextContainsSentinelKeyOrAppid(int scenario)
    {
        var t = Make(Settings(key: Sentinel));
        WeatherState expected;
        switch (scenario)
        {
            case 0:
                t.Http.Respond = _ => Reply(HttpStatusCode.OK, "{\"main\":{},\"weather\":[]}");
                expected = WeatherState.BadResponse;
                break;
            case 1:
                t.Http.Respond = _ => RetryAfter(120);
                expected = WeatherState.RateLimited;
                break;
            case 2:
                t.Http.Respond = _ => Reply(HttpStatusCode.Unauthorized, "{}");
                expected = WeatherState.InvalidKey;
                break;
            default:
                t.Http.Respond = n => n == 1 ? Reply(HttpStatusCode.OK, Sample) : throw new HttpRequestException("network down");
                expected = WeatherState.Offline;
                break;
        }

        t.Svc.Tick();
        RunTo(t, 181 * MinMs);

        Assert.Equal(expected, t.Svc.Current.State);
        string dump = string.Join("\n", t.Log.Lines) + "\n" + t.Svc.Current.ToString();
        Assert.DoesNotContain(Sentinel, dump);
        Assert.DoesNotContain("appid=", dump);
    }

    // A refused key is forgotten as soon as a later answer for the same settings is good.
    [Fact]
    public void T1338_GoodAnswerAfterRefusedKey_ClearsTheKeyError()
    {
        Ctx t = Make(Settings());
        t.Http.Respond = n =>
        {
            if (n != 1) return Reply(HttpStatusCode.OK, Sample);
            t.Svc.RefreshForLanguage();
            return Reply(HttpStatusCode.Unauthorized, "");
        };

        t.Svc.Tick();

        Assert.Equal(2, t.Http.Calls);
        Assert.Equal(WeatherState.Ok, t.Svc.Current.State);
    }

    [Fact]
    public void T22_ManualRefreshBypassesCacheAndDebouncesTenSeconds()
    {
        var t = Make(Settings());
        t.Svc.Tick();
        Assert.Equal(1, t.Http.Calls);

        Step(t, 5 * MinMs);
        t.Svc.RefreshNow();                             // bypasses valid cache
        Assert.Equal(2, t.Http.Calls);

        Step(t, 5 * SecMs);
        t.Svc.RefreshNow();                             // +5 s after accepted press: debounced
        Assert.Equal(2, t.Http.Calls);

        Step(t, 5 * SecMs);
        t.Svc.RefreshNow();                             // +10 s after accepted press: allowed
        Assert.Equal(3, t.Http.Calls);
    }
}
