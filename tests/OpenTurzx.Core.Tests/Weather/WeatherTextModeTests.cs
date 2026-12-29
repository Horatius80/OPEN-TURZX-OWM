// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

// S07 sec 2.1: textMode "short" keeps the English short name, "localized" shows the OpenWeather description.
public sealed class WeatherTextModeTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    private static string Body(string weather0) =>
        "{\"main\":{\"temp\":21.4},\"weather\":[" + weather0 + "],\"name\":\"Praha\"}";

    private static readonly string Cloudy = Body("{\"id\":801,\"description\":\"skoro jasno\",\"icon\":\"02n\"}");

    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class Log : IWeatherLog
    {
        public void Write(string line) { }
    }

    private sealed class Handler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Cloudy) });
        }
    }

    private static WeatherSettings Settings(string textMode) =>
        new(Key, "metric", 30, "cs", textMode, 50.08, 14.42, "Praha CZ");

    [Theory]
    [InlineData("skoro jasno", "Skoro jasno")]
    [InlineData("částečně oblačno", "Částečně oblačno")]
    [InlineData("light rain, \\\"heavy\\\" at times", "Light rain heavy at times")]
    [InlineData("\\\"mist\\\"", "Mist")]
    [InlineData("", "")]
    public void Localized_UsesDescription_UpperFirst_NoCommasOrQuotes(string description, string expected)
    {
        string json = Body("{\"id\":500,\"description\":\"" + description + "\",\"icon\":\"10d\"}");

        WeatherReading r = WeatherParser.Parse(json, "metric", "localized");

        Assert.Equal(WeatherState.Ok, r.State);
        Assert.Equal(expected, r.Text);
        Assert.Equal("wx-rain-light", r.Icon);
    }

    [Theory]
    [InlineData("{\"id\":500,\"icon\":\"10d\"}")]
    [InlineData("{\"id\":500,\"description\":7,\"icon\":\"10d\"}")]
    [InlineData("{\"id\":500,\"description\":null,\"icon\":\"10d\"}")]
    public void Localized_MissingOrNonStringDescription_GivesEmptyText(string weather0)
    {
        WeatherReading r = WeatherParser.Parse(Body(weather0), "metric", "localized");

        Assert.Equal(WeatherState.Ok, r.State);
        Assert.Equal("", r.Text);
        Assert.Equal("wx-rain-light", r.Icon);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("Localized")]
    [InlineData("icons")]
    [InlineData("")]
    public void OtherModes_KeepShortEnglishName(string textMode)
    {
        WeatherReading r = WeatherParser.Parse(Cloudy, "metric", textMode);

        Assert.Equal("Partly Cloudy", r.Text);
        Assert.Equal("wx-partly-night", r.Icon);
    }

    [Fact]
    public void Service_LocalizedMode_ShowsDescription()
    {
        var svc = new WeatherService(Settings("localized"), new Handler(), new Clock(), new Log()) { Demand = true };
        svc.RefreshNow();

        WeatherReading r = svc.Current;

        Assert.Equal(WeatherState.Ok, r.State);
        Assert.Equal("Skoro jasno", r.Text);
        Assert.Equal("wx-partly-night", r.Icon);
    }

    [Fact]
    public void Service_ApplySettings_ChangesTextOfCachedBody_WithoutNewRequest()
    {
        var http = new Handler();
        var svc = new WeatherService(Settings("short"), http, new Clock(), new Log()) { Demand = true };
        svc.RefreshNow();
        Assert.Equal("Partly Cloudy", svc.Current.Text);

        svc.ApplySettings(Settings("localized"));
        Assert.Equal("Skoro jasno", svc.Current.Text);

        svc.ApplySettings(Settings("short"));
        Assert.Equal("Partly Cloudy", svc.Current.Text);
        Assert.Equal(1, http.Calls);
    }
}
