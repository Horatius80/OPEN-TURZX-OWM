// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S08 SCOPE11 / S07 sec 2 Units: weather units equal the global display.units (metric | imperial); no separate
// weather unit setting. Pure functions, no network, no clock.

using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

public sealed class WeatherUnitsScopeTests
{
    [Fact]
    public void SCOPE11_DisplayUnitsImperial_DerivesImperialWeatherUnits()
    {
        Assert.Equal("imperial", WeatherUnitsScope.Derive("imperial"));
    }

    [Fact]
    public void SCOPE11_DisplayUnitsMetric_DerivesMetricWeatherUnits()
    {
        Assert.Equal("metric", WeatherUnitsScope.Derive("metric"));
    }

    [Fact]
    public void SCOPE11_StoredLegacyMetricUnits_AreIgnored_DisplayImperialWins() => AssertStoredUnitsIgnored("metric", "imperial");

    [Fact]
    public void SCOPE11_StoredLegacyImperialUnits_AreIgnored_DisplayMetricWins() => AssertStoredUnitsIgnored("imperial", "metric");

    private const string Body =
        "{\"main\":{\"temp\":21.4,\"feels_like\":20.9,\"temp_min\":19.8,\"temp_max\":23.1,\"humidity\":55}," +
        "\"weather\":[{\"id\":801,\"description\":\"few clouds\",\"icon\":\"02d\"}]," +
        "\"wind\":{\"speed\":3.6,\"deg\":225},\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";

    private static void AssertStoredUnitsIgnored(string stored, string display)
    {
        var settings = new WeatherSettings("0123456789abcdef0123456789abcdef", stored, 30, "auto", "short", 50.08, 14.42, "Prague CZ");
        var svc = new WeatherService(settings, new BodyHandler(), new ZeroClock(), new NullLog()) { Demand = true };
        svc.SetDisplayUnits(display);
        svc.RefreshNow();

        Assert.Equal(WeatherState.Ok, svc.Current.State);
        Assert.NotEqual(WeatherParser.Parse(Body, stored).Temp, svc.Current.Temp);
        Assert.Equal(WeatherParser.Parse(Body, display).Temp, svc.Current.Temp);
    }

    private sealed class ZeroClock : OpenTurzx.Core.Telemetry.ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class NullLog : IWeatherLog
    {
        public void Write(string line) { }
    }

    private sealed class BodyHandler : System.Net.Http.HttpMessageHandler
    {
        protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancellationToken) =>
            System.Threading.Tasks.Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(Body),
            });
    }

    [Theory]
    [InlineData("metric")]
    [InlineData("imperial")]
    public void SCOPE11_WeatherUnitsEqualDisplayUnits_ForEveryValue(string displayUnits)
    {
        Assert.Equal(displayUnits, WeatherUnitsScope.Derive(displayUnits));
    }
}
