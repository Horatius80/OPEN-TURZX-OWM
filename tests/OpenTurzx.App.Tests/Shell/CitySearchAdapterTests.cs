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
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T775: ICitySearch adapter over CitySearch and its composition. Fake HTTP, fake DPAPI, no network.
public sealed class CitySearchAdapterTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";
    private const string Geo =
        "[{\"name\":\"Brno\",\"local_names\":{\"cs\":\"Brno-mesto\"},\"country\":\"CZ\",\"lat\":49.1951,\"lon\":16.6068}]";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t775-city-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHandler _http = new();

    public CitySearchAdapterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public async Task Match_returns_found_with_label_and_coordinates()
    {
        SaveKey(Key);
        _http.Body = Geo;

        Vm.CitySearchOutcome got = await Adapter().SearchAsync("Brno", "cs", CancellationToken.None);

        Assert.Equal(Vm.CitySearchStatus.Found, got.Status);
        Assert.Equal(new Vm.CityResult("Brno-mesto CZ", 49.1951, 16.6068), Assert.Single(got.Cities));
    }

    [Fact]
    public async Task Empty_array_is_not_found()
    {
        SaveKey(Key);
        _http.Body = "[]";

        Vm.CitySearchOutcome got = await Adapter().SearchAsync("Nowhere", "en", CancellationToken.None);

        Assert.Equal(Vm.CitySearchStatus.NotFound, got.Status);
        Assert.Empty(got.Cities);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "[]")]
    [InlineData(HttpStatusCode.InternalServerError, "[]")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "nonsense")]
    public async Task Bad_response_is_offline(HttpStatusCode status, string body)
    {
        SaveKey(Key);
        _http.Status = status;
        _http.Body = body;

        Vm.CitySearchOutcome got = await Adapter().SearchAsync("Brno", "en", CancellationToken.None);

        Assert.Equal(Vm.CitySearchStatus.Offline, got.Status);
        Assert.Empty(got.Cities);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transport_failure_is_offline(bool timeout)
    {
        SaveKey(Key);
        _http.Failure = timeout ? new TaskCanceledException() : new HttpRequestException("down");

        Vm.CitySearchOutcome got = await Adapter().SearchAsync("Brno", "en", CancellationToken.None);

        Assert.Equal(Vm.CitySearchStatus.Offline, got.Status);
        Assert.Empty(got.Cities);
    }

    [Fact]
    public async Task Empty_key_sends_no_request_and_a_later_key_is_used()
    {
        Vm.ICitySearch search = Adapter();

        Vm.CitySearchOutcome got = await search.SearchAsync("Brno", "en", CancellationToken.None);

        Assert.Equal(Vm.CitySearchStatus.NoApiKey, got.Status);
        Assert.Empty(got.Cities);
        Assert.Empty(_http.Urls);

        SaveKey(Key);
        _http.Body = Geo;
        await search.SearchAsync("Brno", "en", CancellationToken.None);

        Assert.Contains("appid=" + Key, Assert.Single(_http.Urls));
    }

    [Fact]
    public async Task Typed_coordinates_stay_found_when_reverse_lookup_fails()
    {
        SaveKey(Key);
        _http.Status = HttpStatusCode.InternalServerError;

        Vm.CitySearchOutcome got = await Adapter().SearchAsync("50.08 14.42", "en", CancellationToken.None);

        Assert.Equal(Vm.CitySearchStatus.Found, got.Status);
        Assert.Equal(new Vm.CityResult("50.08 14.42", 50.08, 14.42), Assert.Single(got.Cities));
    }

    [Fact]
    public async Task Cancelled_search_throws()
    {
        SaveKey(Key);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Adapter().SearchAsync("Brno", "en", cts.Token));
    }

    [Fact]
    public void Saved_city_survives_restart_and_weather_source_uses_its_coordinates()
    {
        new WeatherStorageSettingsSink(Storage(), null).SaveSettings(Key, "metric", 49.1951, 16.6068, "Brno CZ");

        WeatherSettings read = Storage().LoadSettings();
        Assert.Equal(49.1951, read.Lat);
        Assert.Equal(16.6068, read.Lon);
        Assert.Equal("Brno CZ", read.Label);
        Vm.IWeatherSettingsSink sink = new WeatherStorageSettingsSink(Storage(), null);
        Assert.Equal("Brno CZ", sink.SavedCityLabel);

        var scheduler = new ManualScheduler();
        using WeatherLive live = WeatherLiveComposer.Compose(
            _dir, false, new ReversingProtector(), _http, new FakeClock(), scheduler, new NullLog());
        live.Service!.Demand = true;
        scheduler.Tick();

        Assert.Contains("lat=49.1951&lon=16.6068", Assert.Single(_http.Urls));
    }

    [Fact]
    public void Attach_gives_the_view_model_the_stored_key_and_city()
    {
        new WeatherStorageSettingsSink(Storage(), null).SaveSettings(Key, "metric", 49.1951, 16.6068, "Brno CZ");
        Vm.SettingsViewModel vm = NewViewModel();

        WeatherLiveComposer.AttachCitySearch(vm, Storage(), null, () => "en", _http);

        Assert.True(vm.HasApiKey);
        Assert.Equal("Brno CZ", vm.CurrentCityLabel);
    }

    [Fact]
    public void Attach_without_storage_leaves_the_view_model_without_a_key()
    {
        Vm.SettingsViewModel vm = NewViewModel();

        WeatherLiveComposer.AttachCitySearch(vm, null, null, () => "en", _http);

        Assert.False(vm.HasApiKey);
    }

    private static Vm.SettingsViewModel NewViewModel() =>
        new(new FakeAppSettingsStore(), new FakeFpsStatusSource(Vm.FpsState.Off), new FakeDialogService());

    private WeatherStorage Storage() => new(_dir, new ReversingProtector());

    private void SaveKey(string apiKey) =>
        Storage().SaveSettings(new WeatherSettings(apiKey, "metric", 30, "auto", "short", 50.08, 14.42, "Prague CZ"));

    private Vm.ICitySearch Adapter() => new CitySearchAdapter(Storage(), _http);

    private sealed class FakeHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = "[]";
        public Exception? Failure { get; set; }
        public List<string> Urls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            if (Failure is not null) return Task.FromException<HttpResponseMessage>(Failure);
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class ManualScheduler : OpenTurzx.Core.Transports.IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add(tick);
            return new Registration();
        }

        public void Tick()
        {
            foreach (Action a in _ticks.ToArray()) a();
        }

        private sealed class Registration : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class NullLog : IWeatherLog
    {
        public void Write(string line) { }
    }

    private sealed class ReversingProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Reverse().ToArray();
        public byte[] Unprotect(byte[] cipher) => cipher.Reverse().ToArray();
    }
}
