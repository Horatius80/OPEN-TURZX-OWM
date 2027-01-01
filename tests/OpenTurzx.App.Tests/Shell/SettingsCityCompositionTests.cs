// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T787: MainWindowHost attaches the city search to the composed settings view model.
[Collection("Views")]
public sealed class SettingsCityCompositionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t787-city-" + Guid.NewGuid().ToString("N"));

    public SettingsCityCompositionTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"schemaVersion":1}""");
        new WeatherStorage(_dir, new DpapiSecretProtector()).SaveSettings(
            new WeatherSettings("0123456789abcdef0123456789abcdef", "metric", 30, "auto", "short", 49.1951, 16.6068, "Brno CZ"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { /* temp cleanup only */ }
    }

    private (bool HasKey, string City) Composed(WeatherService? service)
    {
        using var ui = UiSession.OnApplicationThread(); // Show() posts when called from another thread
        var host = new MainWindowHost(_dir, "en", noActivate: true, weatherService: service);
        return ui.Invoke(() =>
        {
            host.Show();
            var vm = (SettingsViewModel)typeof(MainWindowHost)
                .GetField("_settingsVm", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            return (vm.HasApiKey, vm.CurrentCityLabel);
        });
    }

    [Fact]
    public void Composed_settings_view_model_has_city_search_attached()
    {
        var service = new WeatherService(new WeatherStorage(_dir, new DpapiSecretProtector()).LoadSettings(),
            new NoNetwork(), new ZeroClock(), new SilentLog());

        var got = Composed(service);

        Assert.True(got.HasKey);
        Assert.Equal("Brno CZ", got.City);
    }

    [Fact]
    public void Without_WeatherService_nothing_is_attached()
    {
        var got = Composed(null);

        Assert.False(got.HasKey);
        Assert.Equal("", got.City);
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("no network in tests"));
    }

    private sealed class ZeroClock : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class SilentLog : IWeatherLog
    {
        public void Write(string line) { }
    }
}
