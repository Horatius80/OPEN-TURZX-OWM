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
    private bool _forecastDemand;
    private bool _aqiDemand;
    private long _nextAttemptMs = long.MinValue;
    private int _failures;
    private bool _invalidKey;
    private WeatherState _lastFailure = WeatherState.Offline;
    private string? _lastBody;
    private WeatherReading? _restored;
    private int _goodFetches;
    private string? _lastForecastBody;
    private string? _lastAqiBody;
    private long _lastGoodMs;
    private long? _lastPressMs;
    private bool _fetching;
    private bool _again;
    // Changes with the key or city; an answer for an older value is thrown away.
    private int _epoch;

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

    public bool ForecastDemand
    {
        get { lock (_gate) { return _forecastDemand; } }
        set
        {
            bool trigger = false;
            lock (_gate)
            {
                if (value && !_forecastDemand && _lastForecastBody is null)
                    trigger = true;
                _forecastDemand = value;
            }
            if (trigger) TriggerOptionalExtrasAsync();
        }
    }

    public bool AirQualityDemand
    {
        get { lock (_gate) { return _aqiDemand; } }
        set
        {
            bool trigger = false;
            lock (_gate)
            {
                if (value && !_aqiDemand && _lastAqiBody is null)
                    trigger = true;
                _aqiDemand = value;
            }
            if (trigger) TriggerOptionalExtrasAsync();
        }
    }

    private void TriggerOptionalExtrasAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.ApiKey)) return;
        System.Threading.Tasks.Task.Run(() =>
        {
            try { FetchOptionalExtras(); }
            catch (Exception e) { _log.Write("weather extras failed: " + e.GetType().Name); }
        });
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
                if (_lastBody == null)
                {
                    if (_restored is not null) return _restored with { State = WeatherState.Stale };
                    return _failures > 0 ? Empty(_lastFailure) : Empty(WeatherState.Offline);
                }
                string effUnits = WeatherUnitsScope.Derive(_displayUnits);
                WeatherReading r = WeatherParser.Parse(_lastBody, effUnits, _settings.TextMode);
                var fc = _lastForecastBody is not null ? WeatherParser.ParseForecast(_lastForecastBody, effUnits, _settings.TextMode) : null;
                var aq = _lastAqiBody is not null ? WeatherParser.ParseAirQuality(_lastAqiBody) : null;
                if (fc is { Count: > 0 } || aq is not null)
                    r = r with { Forecast = fc is { Count: > 0 } ? fc : null, AirQuality = aq };
                if (_failures == 0) return r;
                long age = _time.MonotonicMs - _lastGoodMs;
                long limit = Math.Max(3L * _settings.RefreshMinutes, 180) * MinMs;
                return age <= limit ? r with { State = WeatherState.Stale } : Empty(_lastFailure);
            }
        }
    }

    // Number of good fetches so far; a change means there is a new reading to store.
    public int GoodFetches { get { lock (_gate) { return _goodFetches; } } }

    // False until the first good fetch for the current key and city.
    public bool HasLiveReading { get { lock (_gate) { return _lastBody is not null; } } }

    // S07 1.6: stored reading shown as stale until the first good fetch; ignored when the city changed meanwhile.
    public void Restore(WeatherReading? reading, WeatherSettings settings)
    {
        WeatherSettings s = WeatherSettings.Clamp(settings);
        lock (_gate)
        {
            if (s.Lat.CompareTo(_settings.Lat) != 0 || s.Lon.CompareTo(_settings.Lon) != 0) return;
            _restored = reading;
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
                _epoch++;
                _invalidKey = false;
                _failures = 0;
                _nextAttemptMs = long.MinValue;
                _lastBody = null;
                _restored = null;
                _lastForecastBody = null;
                _lastAqiBody = null;
            }
        }
    }

    // One scheduler pass on the injected clock. Never throws to callers; returns at once while a fetch runs.
    public void Tick()
    {
        lock (_gate)
        {
            if (!_demand || Precondition() != WeatherState.Ok || _invalidKey) return;
            if (_time.MonotonicMs < _nextAttemptMs) return;
            if (_fetching) return;
            _fetching = true;
        }
        RunFetch();
    }

    // Manual refresh (S07 1.5, T22): bypasses cache, debounced to once per 10 s.
    public void RefreshNow()
    {
        lock (_gate)
        {
            long now = _time.MonotonicMs;
            if (_lastPressMs.HasValue && now - _lastPressMs.Value < DebounceMs) return;
            if (!BeginRefresh(now)) return;
        }
        RunFetch();
    }

    // T1074: language-switch refetch; same as RefreshNow but without the debounce window.
    public void RefreshForLanguage()
    {
        lock (_gate)
        {
            if (!BeginRefresh(_time.MonotonicMs)) return;
        }
        RunFetch();
    }

    // Under the lock. False = nothing to do now; a refresh asked during a fetch runs once after it.
    private bool BeginRefresh(long now)
    {
        _lastPressMs = now;
        _invalidKey = false;
        if (Precondition() != WeatherState.Ok) return false;
        if (_fetching)
        {
            _again = true;
            return false;
        }
        _fetching = true;
        return true;
    }

    // Only the caller that set _fetching runs this, without the lock: a slow server must not block Current.
    private void RunFetch()
    {
        try
        {
            bool more = true;
            while (more)
            {
                Fetch();
                lock (_gate)
                {
                    more = _again && Precondition() == WeatherState.Ok;
                    _again = false;
                    if (!more) _fetching = false;
                }
            }
        }
        catch
        {
            lock (_gate) { _again = false; _fetching = false; }
            throw;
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
        WeatherSettings settings;
        int epoch;
        lock (_gate)
        {
            settings = _settings;
            epoch = _epoch;
        }
        try
        {
            string uri = WeatherRequest.BuildUri(settings, LanguageSource?.Invoke() ?? CultureInfo.CurrentUICulture.Name);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using HttpResponseMessage resp = _client.SendAsync(req).GetAwaiter().GetResult();
            int code = (int)resp.StatusCode;
            _log.Write("weather GET api.openweathermap.org/data/2.5/weather status " + code);
            if (resp.StatusCode == HttpStatusCode.OK)
            {
                string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (WeatherParser.Parse(body, "metric").State != WeatherState.BadResponse)
                {
                    lock (_gate)
                    {
                        // Key or city changed meanwhile: this answer is not for the current settings.
                        if (epoch != _epoch) return;
                        _lastBody = body;
                        _goodFetches++;
                        _lastGoodMs = now;
                        _failures = 0;
                        _invalidKey = false; // a good answer proves the key
                        _nextAttemptMs = now + _settings.RefreshMinutes * MinMs;
                    }
                    FetchOptionalExtras();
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

        long wait;
        lock (_gate)
        {
            if (epoch != _epoch) return;
            _failures++;
            _lastFailure = failure;
            if (failure == WeatherState.InvalidKey) _invalidKey = true;
            int shift = Math.Min(_failures - 1, 20);
            long backoff = Math.Min(_settings.RefreshMinutes * MinMs, MinMs << shift);
            wait = Math.Max(backoff, Math.Min(Math.Max(retryAfterMs, 0), MaxRetryAfterMs));
            _nextAttemptMs = now + wait;
        }
        _log.Write("weather state " + failure + " next in ms " + wait);
    }

    private void FetchOptionalExtras()
    {
        string uiLang = LanguageSource?.Invoke() ?? CultureInfo.CurrentUICulture.Name;
        WeatherSettings settings;
        int epoch;
        bool forecast, aqi;
        lock (_gate)
        {
            settings = _settings;
            epoch = _epoch;
            forecast = _forecastDemand;
            aqi = _aqiDemand;
        }
        if (forecast && GetBody("forecast", WeatherRequest.BuildForecastUri(settings, uiLang)) is string forecastBody)
        {
            lock (_gate) { if (epoch == _epoch) _lastForecastBody = forecastBody; }
        }
        if (aqi && GetBody("air quality", WeatherRequest.BuildAirQualityUri(settings)) is string aqiBody)
        {
            lock (_gate) { if (epoch == _epoch) _lastAqiBody = aqiBody; }
        }
    }

    // Null = no answer; forecast and air quality are optional.
    // A failure is logged with the status or the exception type only: the address holds the key.
    private string? GetBody(string what, string uri)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var resp = _client.SendAsync(req).GetAwaiter().GetResult();
            if (resp.StatusCode == HttpStatusCode.OK) return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            _log.Write("weather " + what + " failed: status " + (int)resp.StatusCode);
        }
        catch (Exception e) { _log.Write("weather " + what + " failed: " + e.GetType().Name); }
        return null;
    }
}
