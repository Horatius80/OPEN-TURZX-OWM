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
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using OpenTurzx.Core.Weather;
using Xunit;
using Vm = OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Tests.Shell;

// T1244, S07 sec 1.6: the last good weather survives a restart.
public sealed class WeatherLastGoodTests : IDisposable
{
    private const string Payload =
        "{\"main\":{\"temp\":21.4,\"feels_like\":20.9,\"temp_min\":19.8,\"temp_max\":23.1,\"humidity\":55}," +
        "\"weather\":[{\"id\":801,\"description\":\"few clouds\",\"icon\":\"02d\"}]," +
        "\"wind\":{\"speed\":3.6,\"deg\":225},\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-lastgood-" + Guid.NewGuid().ToString("N"));
    private readonly Handler _http = new();
    private readonly Scheduler _scheduler = new();
    private readonly ListLog _log = new();

    public WeatherLastGoodTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void RestartWithoutNetwork_ShowsTheLastWeatherAsStale()
    {
        SaveCity(50.08);
        FetchOnce();
        _http.Offline = true;

        using WeatherLive live = Compose();
        Assert.Equal(WeatherState.Stale, live.Service!.Current.State);
        _scheduler.Tick();

        Assert.Equal(WeatherState.Stale, live.Service.Current.State);
        Assert.Equal(21.4, live.Service.Current.Temp);
        Assert.Equal(Vm.WeatherState.Stale, live.Source.State);
    }

    [Fact]
    public void RestartWithAnotherCity_DoesNotShowTheOldCity()
    {
        SaveCity(50.08);
        FetchOnce();
        SaveCity(48.15);
        _http.Offline = true;

        using WeatherLive live = Compose();
        _scheduler.Tick();

        Assert.Equal(WeatherState.Offline, live.Service!.Current.State);
        Assert.Null(live.Service.Current.Temp);
    }

    [Fact]
    public void BrokenFile_IsLoggedOnceAndWeatherIsFetched()
    {
        SaveCity(50.08);
        File.WriteAllText(Path.Combine(_dir, "weather-lastgood.json"), "{ broken");

        using WeatherLive live = Compose();
        live.Service!.Demand = true;
        _scheduler.Tick();

        Assert.Equal(WeatherState.Ok, live.Service.Current.State);
        Assert.Equal(1, _log.Lines.Count(l => l.StartsWith("last weather file not readable", StringComparison.Ordinal)));
    }

    // The stored values follow a text form change without a new download.
    [Fact]
    public void T1339_TextFormChange_IsStoredWithoutANewDownload()
    {
        SaveCity(50.08);
        var changed = new WeatherSettings("0123456789abcdef0123456789abcdef", "metric", 30, "auto", "localized", 50.08, 14.42, "Prague CZ");
        using (WeatherLive first = Compose())
        {
            _scheduler.Tick();
            new WeatherStorage(_dir, new Protector()).SaveSettings(changed);
            first.Service!.ApplySettings(changed);
            _scheduler.Tick();
        }
        _http.Offline = true;

        using WeatherLive live = Compose();
        _scheduler.Tick();

        Assert.Equal(WeatherState.Stale, live.Service!.Current.State);
        Assert.Equal(21.4, live.Service.Current.Temp);
    }

    [Fact]
    public void T1339_FailedStore_IsLoggedOnce()
    {
        SaveCity(50.08);
        Directory.CreateDirectory(Path.Combine(_dir, "weather-lastgood.json"));

        using WeatherLive live = Compose();
        for (int i = 0; i < 3; i++) _scheduler.Tick();

        Assert.Equal(1, _log.Lines.Count(l => l.StartsWith("last weather not stored", StringComparison.Ordinal)));
    }

    private void FetchOnce()
    {
        using WeatherLive live = Compose();
        _scheduler.Tick();
        Assert.Equal(WeatherState.Ok, live.Service!.Current.State);
    }

    private WeatherLive Compose()
    {
        WeatherLive live = WeatherLiveComposer.Compose(_dir, false, new Protector(), _http, new Clock(), _scheduler, _log, () => "en");
        live.Service!.Demand = true;
        return live;
    }

    private void SaveCity(double lat) =>
        new WeatherStorage(_dir, new Protector()).SaveSettings(
            new WeatherSettings("0123456789abcdef0123456789abcdef", "metric", 30, "auto", "short", lat, 14.42, "Prague CZ"));

    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class ListLog : IWeatherLog
    {
        public List<string> Lines { get; } = new();
        public void Write(string line) => Lines.Add(line);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public bool Offline { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Offline
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("offline"))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Payload) });
    }

    private sealed class Scheduler : IDeviceScheduler
    {
        private readonly List<Action> _jobs = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _jobs.Add(tick);
            return new Job(() => _jobs.Remove(tick));
        }

        public void Tick()
        {
            foreach (Action a in _jobs.ToArray()) a();
        }

        private sealed class Job : IDisposable
        {
            private readonly Action _end;
            public Job(Action end) => _end = end;
            public void Dispose() => _end();
        }
    }

    private sealed class Protector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Reverse().ToArray();
        public byte[] Unprotect(byte[] cipher) => cipher.Reverse().ToArray();
    }
}
