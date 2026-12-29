// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Weather;

// S07 sec 1.5-1.7, 3. Tests drive Tick()/RefreshNow() with an injected HttpMessageHandler and ITimeSource.

// Capturing sink for service log lines (S07 sec 3: never key, URL query or key fragments).
public interface IWeatherLog
{
    void Write(string line);
}

public sealed class WeatherService
{
    private const long MinMs = 60_000;
    private const long MaxRetryAfterMs = 60 * MinMs;
    private const long DebounceMs = 10_000;

    private readonly object _gate = new();
    private readonly HttpClient _client;
    private readonly ITimeSource _time;
    private readonly IWeatherLog _log;
    private WeatherSettings _settings;
    private string _displayUnits = "";
    private bool _demand;
    private long _nextAttemptMs = long.MinValue;
    private int _failures;
    private bool _invalidKey;
    private WeatherState _lastFailure = WeatherState.Offline;
    private string? _lastBody;
    private long _lastGoodMs;
    private long? _lastPressMs;

    public WeatherService(WeatherSettings settings, HttpMessageHandler handler, ITimeSource time, IWeatherLog log)
    {
        _settings = WeatherSettings.Clamp(settings);
        _client = NetworkPolicy.CreateClient(handler, NetworkPolicy.CurrentVersion(), updateChecksEnabled: false, disposeTransport: false);
        _time = time;
        _log = log;
    }

    // Demand flag: true when the active theme has a weather element or a bound weather.text key (S07 1.5).
    public bool Demand
    {
        get { lock (_gate) { return _demand; } }
        set { lock (_gate) { _demand = value; } }
    }

    public WeatherReading Current
    {
        get
        {
            lock (_gate)
            {
                WeatherState pre = Precondition();
                if (pre != WeatherState.Ok) return Empty(pre);
                if (_invalidKey) return Empty(WeatherState.InvalidKey);
                if (_lastBody == null) return _failures > 0 ? Empty(_lastFailure) : Empty(WeatherState.Offline);
                WeatherReading r = WeatherParser.Parse(_lastBody, WeatherUnitsScope.Resolve(_settings.Units, _displayUnits), _settings.TextMode);
                if (_failures == 0) return r;
                long age = _time.MonotonicMs - _lastGoodMs;
                long limit = Math.Max(3L * _settings.RefreshMinutes, 180) * MinMs;
                return age <= limit ? r with { State = WeatherState.Stale } : Empty(_lastFailure);
            }
        }
    }

    // S08 SCOPE11: global display.units drives the shown units; cached body is re-parsed on read.
    public void SetDisplayUnits(string displayUnits)
    {
        lock (_gate) { _displayUnits = displayUnits ?? ""; }
    }
    // Read-back of the applied display units.
    public string DisplayUnits { get { lock (_gate) { return _displayUnits; } } }

    public void ApplySettings(WeatherSettings settings)
    {
        lock (_gate)
        {
            WeatherSettings n = WeatherSettings.Clamp(settings);
            bool reset = n.ApiKey != _settings.ApiKey || n.Lat.CompareTo(_settings.Lat) != 0
                || n.Lon.CompareTo(_settings.Lon) != 0;
            _settings = n;
            if (reset)
            {
                _invalidKey = false;
                _failures = 0;
                _nextAttemptMs = long.MinValue;
                _lastBody = null;
            }
        }
    }

    // One scheduler pass on the injected clock. Never blocks, never throws to callers.
    public void Tick()
    {
        lock (_gate)
        {
            if (!_demand || Precondition() != WeatherState.Ok || _invalidKey) return;
            if (_time.MonotonicMs < _nextAttemptMs) return;
            Fetch();
        }
    }

    // Manual refresh (S07 1.5, T22): bypasses cache, debounced to once per 10 s.
    public void RefreshNow()
    {
        lock (_gate)
        {
            long now = _time.MonotonicMs;
            if (_lastPressMs.HasValue && now - _lastPressMs.Value < DebounceMs) return;
            _lastPressMs = now;
            _invalidKey = false;
            if (Precondition() != WeatherState.Ok) return;
            Fetch();
        }
    }

    // T1074: language-switch refetch; same as RefreshNow but without the debounce window.
    public void RefreshForLanguage()
    {
        lock (_gate)
        {
            _lastPressMs = _time.MonotonicMs;
            _invalidKey = false;
            if (Precondition() != WeatherState.Ok) return;
            Fetch();
        }
    }

    public Func<string>? LanguageSource { get; init; }

    private WeatherState Precondition()
    {
        string key = (_settings.ApiKey ?? "").Trim();
        if (key.Length == 0 || key[0] == '<') return WeatherState.NoKey;
        if (double.IsNaN(_settings.Lat) || double.IsNaN(_settings.Lon)) return WeatherState.NoLocation;
        // 0,0 without a label is the unsaved default, not a city.
        if (_settings.Lat == 0 && _settings.Lon == 0 && string.IsNullOrWhiteSpace(_settings.Label)) return WeatherState.NoLocation;
        return WeatherState.Ok;
    }

    private static WeatherReading Empty(WeatherState s) =>
        new(s, null, null, null, null, null, null, null, null, null, "", "wx-unknown", "");

    private void Fetch()
    {
        long now = _time.MonotonicMs;
        long retryAfterMs = 0;
        WeatherState failure;
        try
        {
            string uri = WeatherRequest.BuildUri(_settings, LanguageSource?.Invoke() ?? CultureInfo.CurrentUICulture.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using HttpResponseMessage resp = _client.SendAsync(req).GetAwaiter().GetResult();
            int code = (int)resp.StatusCode;
            _log.Write("weather GET api.openweathermap.org/data/2.5/weather status " + code);
            if (resp.StatusCode == HttpStatusCode.OK)
            {
                string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (WeatherParser.Parse(body, "metric").State != WeatherState.BadResponse)
                {
                    _lastBody = body;
                    _lastGoodMs = now;
                    _failures = 0;
                    _nextAttemptMs = now + _settings.RefreshMinutes * MinMs;
                    return;
                }
                failure = WeatherState.BadResponse;
            }
            else if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                failure = WeatherState.InvalidKey;
            }
            else if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                failure = WeatherState.RateLimited;
                var ra = resp.Headers.RetryAfter;
                if (ra?.Delta is TimeSpan d) retryAfterMs = (long)d.TotalMilliseconds;
                else if (ra?.Date is DateTimeOffset dt) retryAfterMs = (long)(dt - DateTimeOffset.UtcNow).TotalMilliseconds;
            }
            else
            {
                failure = WeatherState.BadResponse;
            }
        }
        catch (Exception e)
        {
            _log.Write("weather request failed: " + e.GetType().Name);
            failure = WeatherState.Offline;
        }

        _failures++;
        _lastFailure = failure;
        if (failure == WeatherState.InvalidKey) _invalidKey = true;
        int shift = Math.Min(_failures - 1, 20);
        long backoff = Math.Min(_settings.RefreshMinutes * MinMs, MinMs << shift);
        long wait = Math.Max(backoff, Math.Min(Math.Max(retryAfterMs, 0), MaxRetryAfterMs));
        _nextAttemptMs = now + wait;
        _log.Write("weather state " + failure + " next in ms " + wait);
    }
}
