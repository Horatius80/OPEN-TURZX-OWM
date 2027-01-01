// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

public sealed class WeatherExtrasLogT1306Tests
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Sample =
        "{\"main\":{\"temp\":21.4,\"feels_like\":20.9,\"temp_min\":19.8,\"temp_max\":23.1,\"humidity\":55}," +
        "\"weather\":[{\"id\":801,\"description\":\"few clouds\",\"icon\":\"02d\"}]," +
        "\"wind\":{\"speed\":3.6,\"deg\":225},\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";

    private sealed class ZeroClock : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class ListLog : IWeatherLog
    {
        private readonly List<string> _lines = new();
        public ManualResetEventSlim ExtrasFailed { get; } = new();

        public string[] Lines
        {
            get { lock (_lines) { return _lines.ToArray(); } }
        }

        public void Write(string line)
        {
            lock (_lines) { _lines.Add(line); }
            if (line.StartsWith("weather extras failed", StringComparison.Ordinal)) ExtrasFailed.Set();
        }
    }

    // Weather answers, the forecast answers 500, air quality has no connection.
    private sealed class ExtrasFailHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/air_pollution", StringComparison.Ordinal))
                return Task.FromException<HttpResponseMessage>(new HttpRequestException("secret detail"));
            HttpStatusCode code = path.EndsWith("/forecast", StringComparison.Ordinal)
                ? HttpStatusCode.InternalServerError : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(Sample) });
        }
    }

    private static WeatherSettings Prague() => new(Key, "metric", 30, "auto", "short", 50.08, 14.42, "Prague CZ");

    [Fact]
    public void ForecastAndAirQualityFailures_AreLogged_WithoutUrlOrKey()
    {
        var log = new ListLog();
        var svc = new WeatherService(Prague(), new ExtrasFailHandler(), new ZeroClock(), log) { Demand = true };
        svc.ForecastDemand = true;
        svc.AirQualityDemand = true;

        svc.RefreshNow();

        string[] lines = log.Lines;
        Assert.Contains("weather forecast failed: status 500", lines);
        Assert.Contains("weather air quality failed: HttpRequestException", lines);
        foreach (string line in lines)
        {
            Assert.DoesNotContain(Key, line);
            Assert.DoesNotContain("appid", line);
            Assert.DoesNotContain("secret detail", line);
        }
    }

    [Fact]
    public void BackgroundExtrasFailure_IsLogged_WithExceptionTypeOnly()
    {
        var log = new ListLog();
        var svc = new WeatherService(Prague(), new ExtrasFailHandler(), new ZeroClock(), log)
        {
            LanguageSource = () => throw new InvalidOperationException("secret detail"),
        };

        svc.ForecastDemand = true;
        log.ExtrasFailed.Wait(10_000);

        Assert.Contains("weather extras failed: InvalidOperationException", log.Lines);
    }
}
