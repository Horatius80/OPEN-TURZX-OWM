// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Core.Telemetry;

// S03 render data over the S06 engine (RED stub).
// Key convention: "name" for sub "", "name|sub" otherwise. GetHistory reads up to 512 newest samples.
public sealed class EngineRenderData : IRenderData
{
    private readonly TelemetryEngine _engine;

    public EngineRenderData(TelemetryEngine engine, OpenTurzx.Core.Weather.WeatherService? weather = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        Weather = weather is null ? null : new ServiceWeather(weather);
    }

    private sealed class ServiceWeather : IWeatherRenderData
    {
        private readonly OpenTurzx.Core.Weather.WeatherService _service;
        public ServiceWeather(OpenTurzx.Core.Weather.WeatherService service) => _service = service;
        public OpenTurzx.Core.Weather.WeatherReading? Current => _service.Current;
    }

    // S03 weather seam: live WeatherService.Current (null without a service).
    public IWeatherRenderData? Weather { get; }

    private static (string Key, string Sub) Split(string key)
    {
        int i = key.IndexOf('|');
        return i < 0 ? (key, string.Empty) : (key[..i], key[(i + 1)..]);
    }

    // Ok + numeric -> value; unavailable, non-numeric or error status -> null.
    public double? GetValue(string key)
    {
        (string k, string sub) = Split(key);
        TelemetryReading r = _engine.Get(k, sub);
        return r.Status == TelemetryStatus.Ok && r.Value is double d ? d : null;
    }

    // S15 6.9: Ok string reading for Text-type catalogue keys (legacy aliases resolve via TelemetryCatalogue); else null.
    public string? GetText(string key)
    {
        (string k, string sub) = Split(key);
        TelemetryRow? row = TelemetryCatalogue.Resolve(k);
        if (row is null || row.Type != TelemetryValueType.Text) return null;
        foreach (string candidate in new[] { k, row.NeutralId, row.LegacyKey ?? k })
        {
            TelemetryReading r = _engine.Get(candidate, sub);
            if (r.Status == TelemetryStatus.Ok && r.Value is string s) return s;
        }
        return null;
    }

    // Numeric samples only, oldest first (last item = newest).
    public IReadOnlyList<double> GetHistory(string key)
    {
        (string k, string sub) = Split(key);
        var list = new List<double>();
        foreach (object? o in _engine.GetHistory(k, sub, 512))
            if (o is double d) list.Add(d);
        return list;
    }
}
