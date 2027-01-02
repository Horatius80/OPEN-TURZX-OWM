// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T698: production composition publishes weather.* telemetry from the composed WeatherService.
public sealed class T698WeatherTelemetryTests : IDisposable
{
    private const string Payload =
        "{\"main\":{\"temp\":21.4,\"feels_like\":20.9,\"temp_min\":19.8,\"temp_max\":23.1,\"humidity\":55}," +
        "\"weather\":[{\"id\":801,\"description\":\"few clouds\",\"icon\":\"02d\"}]," +
        "\"wind\":{\"speed\":3.6,\"deg\":225},\"name\":\"Prague\",\"sys\":{\"country\":\"CZ\"}}";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t698-" + Guid.NewGuid().ToString("N"));

    public T698WeatherTelemetryTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private ComposedDevices ComposeWith(WeatherService? weather, UiLanguage? language = null) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            WeatherService = weather,
            ElevatedLauncher = null,
            UiLanguage = language, // null: untranslated wind name and level word, whatever the machine language
            GpuVendorDevices = ComposeTestSeams.Gpu(),
        }));

    private static WeatherService Service(string apiKey) =>
        new(new WeatherSettings(apiKey, "metric", 30, "auto", "short", 50.08, 14.42, "Prague CZ"),
            new PayloadHandler(), new FixedClock(), new NullLog());

    // Each key is published on its own. Without an API key weather.temp never gets a value: pass temp: false then.
    private static void WaitForText(TelemetryEngine engine, bool temp = true)
    {
        engine.SetDemand(new[] { new TelemetryBinding("weather.text"), new TelemetryBinding("weather.temp") });
        var deadline = DateTime.UtcNow.AddSeconds(10);
        do
        {
            engine.Tick();
            if (engine.Get("weather.text").Status == TelemetryStatus.Ok
                && (!temp || engine.Get("weather.temp").Status == TelemetryStatus.Ok)) return;
            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);
    }

    [Fact]
    public void Label_bound_to_weather_text_renders_composed_text_from_WeatherService()
    {
        WeatherService service = Service("k");
        service.Demand = true;
        service.Tick();
        using ComposedDevices devices = ComposeWith(service);
        WaitForText(devices.Engine!);

        var data = new EngineRenderData(devices.Engine!);
        var label = new OpenLabelElement
        {
            Kind = "label",
            Id = "w1",
            Binding = new OpenBinding { Key = "weather.text", Sub = string.Empty },
            Text = string.Empty,
        };
        string? text = data.GetText("weather.text");

        Assert.Equal(WeatherState.Ok, service.Current.State);
        Assert.Contains("21.4\u00B0C", text);
        Assert.Contains(service.Current.Text, text);
        Assert.Equal(WeatherText.Compose(service.Current), text);
        Assert.Equal(text, RenderGeometry.TextOf(label, new RenderGeometryContext(null, data, DateTime.Now)));
        Assert.Equal(21.4, data.GetValue("weather.temp"));
    }

    [Fact]
    public void Weather_text_is_empty_without_api_key()
    {
        using ComposedDevices devices = ComposeWith(Service(""));
        WaitForText(devices.Engine!, temp: false);

        TelemetryReading reading = devices.Engine!.Get("weather.text");
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal(string.Empty, reading.Value);
    }

    [Fact]
    public void Weather_provider_is_not_registered_without_WeatherService()
    {
        using ComposedDevices devices = ComposeWith(null);
        devices.Engine!.SetDemand(new[] { new TelemetryBinding("weather.text") });
        devices.Engine!.Tick();

        Assert.Equal(TelemetryStatus.NullNoSensor, devices.Engine!.Get("weather.text").Status);
    }

    // T372: the weather.windDir binding shows the localized direction name (deg 225 = SW = JZ in Czech).
    [Fact]
    public void WeatherText_windDir_binding_uses_localized_name()
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{\"language\":\"cs\"}");
        WeatherService service = Service("k");
        service.Demand = true;
        service.Tick();
        using ComposedDevices devices = ComposeWith(service, new UiLanguage(_dir));
        WaitForText(devices.Engine!);
        devices.Engine!.SetDemand(new[] { new TelemetryBinding("weather.windDir") });
        var deadline = DateTime.UtcNow.AddSeconds(10);
        do
        {
            devices.Engine!.Tick();
            if (devices.Engine!.Get("weather.windDir").Status == TelemetryStatus.Ok) break;
            Thread.Sleep(100);
        }
        while (DateTime.UtcNow < deadline);

        Assert.Equal("SW", service.Current.WindDir);
        Assert.Equal("JZ", new EngineRenderData(devices.Engine!).GetText("weather.windDir"));
    }

    private sealed class PayloadHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Payload, Encoding.UTF8, "application/json"),
            });
    }

    private sealed class FixedClock : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class NullLog : IWeatherLog
    {
        public void Write(string line) { }
    }
}
