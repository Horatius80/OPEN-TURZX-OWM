// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S07 sec 1.5 / 1.7 live wiring.
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using CoreWeather = OpenTurzx.Core.Weather;

namespace OpenTurzx.App.Shell;

// Maps the core WeatherService reading to the VM state; Changed fires when a refresh changes the mapped state.
internal sealed class WeatherServiceStateSource : IWeatherStateSource
{
    private readonly CoreWeather.WeatherService? _service;
    private WeatherState _last;

    public WeatherServiceStateSource(CoreWeather.WeatherService? service)
    {
        _service = service;
        _last = Map();
    }

    public WeatherState State => Map();

    public event EventHandler? Changed;

    // Called after each scheduler pass; raises Changed only on a state change.
    internal void Refresh()
    {
        WeatherState now = Map();
        if (now == _last) return;
        _last = now;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private WeatherState Map()
    {
        if (_service is null) return WeatherState.NoKey;
        return _service.Current.State switch
        {
            CoreWeather.WeatherState.Ok => WeatherState.Ok,
            CoreWeather.WeatherState.Stale => WeatherState.Stale,
            CoreWeather.WeatherState.NoKey => WeatherState.NoKey,
            CoreWeather.WeatherState.NoLocation => WeatherState.NoLocation,
            CoreWeather.WeatherState.InvalidKey => WeatherState.InvalidKey,
            CoreWeather.WeatherState.RateLimited => WeatherState.RateLimited,
            CoreWeather.WeatherState.Offline => WeatherState.Offline,
            _ => WeatherState.BadResponse,
        };
    }
}

// One production WeatherService shared by the WeatherViewModel source and the renderer (EngineRenderData).
internal sealed class WeatherLive : IDisposable
{
    private readonly IDisposable? _job;

    public WeatherLive(CoreWeather.WeatherService? service, IWeatherStateSource source, IDisposable? job = null)
    {
        Service = service;
        Source = source;
        _job = job;
    }

    public CoreWeather.WeatherService? Service { get; }

    public IWeatherStateSource Source { get; }

    public void Dispose() => _job?.Dispose();
}

// Current-user DPAPI adapter for the stored API key (S07 sec 3).
internal sealed class DpapiSecretProtector : CoreWeather.ISecretProtector
{
    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] cipher) => ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
}

// Production sink: WeatherStorage (DPAPI-protected key) + immediate ApplySettings on the live service.
internal sealed class WeatherStorageSettingsSink : IWeatherSettingsSink
{
    private readonly CoreWeather.WeatherStorage _storage;
    private readonly CoreWeather.WeatherService? _service;

    public WeatherStorageSettingsSink(CoreWeather.WeatherStorage storage, CoreWeather.WeatherService? service)
    {
        _storage = storage;
        _service = service;
    }

    public bool HasKey => !string.IsNullOrEmpty(_storage.LoadSettings().ApiKey);

    public string LoadKey() => _storage.LoadSettings().ApiKey;

    public string SavedCityLabel => _storage.LoadSettings().Label;

    public int RefreshMinutes => _storage.LoadSettings().RefreshMinutes;

    public void SaveRefreshMinutes(int minutes) => Persist(_storage.LoadSettings() with { RefreshMinutes = minutes });

    // "localized" or anything else = "short" (WeatherStorage normalises on load).
    public string TextMode => _storage.LoadSettings().TextMode;

    public void SaveTextMode(string mode) =>
        Persist(_storage.LoadSettings() with { TextMode = mode == "localized" ? "localized" : "short" });

    public void SaveKey(string apiKey)
    {
        CoreWeather.WeatherSettings cur = _storage.LoadSettings();
        Persist(cur with { ApiKey = apiKey });
    }

    public void SaveSettings(string apiKey, string units, double lat, double lon, string label)
    {
        CoreWeather.WeatherSettings cur = _storage.LoadSettings();
        Persist(cur with { ApiKey = apiKey, Lat = lat, Lon = lon, Label = label });
    }

    private void Persist(CoreWeather.WeatherSettings next)
    {
        _storage.SaveSettings(next);
        try { _service?.ApplySettings(_storage.LoadSettings()); }
        catch (Exception e) { System.Diagnostics.Trace.TraceWarning("weather settings not applied: " + e.GetType().Name); }
    }
}

// The 15 s job repeats a failing step, so each step and error type is logged once.
internal sealed class WeatherErrorOnce
{
    private readonly CoreWeather.IWeatherLog _log;
    private readonly HashSet<string> _told = new();

    public WeatherErrorOnce(CoreWeather.IWeatherLog log) => _log = log;

    public void Report(string what, Exception e)
    {
        string line = what + ": " + e.GetType().Name;
        lock (_told)
        {
            if (!_told.Add(line)) return;
        }
        _log.Write(line);
    }
}

// City picker search over CitySearch; the stored key is read on every search and never logged.
internal sealed class CitySearchAdapter : ICitySearch
{
    private readonly CoreWeather.WeatherStorage _storage;
    private readonly HttpMessageHandler _handler;

    public CitySearchAdapter(CoreWeather.WeatherStorage storage, HttpMessageHandler handler)
    {
        _storage = storage;
        _handler = handler;
    }

    public async Task<CitySearchOutcome> SearchAsync(string text, string uiLanguage, CancellationToken ct)
    {
        string key = _storage.LoadSettings().ApiKey;
        if (string.IsNullOrEmpty(key)) return Empty(CitySearchStatus.NoApiKey);
        IReadOnlyList<CoreWeather.CityChoice>? found =
            await new CoreWeather.CitySearch(_handler, key).TrySearchAsync(text, uiLanguage, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (found is null) return Empty(CitySearchStatus.Offline);
        if (found.Count == 0) return Empty(CitySearchStatus.NotFound);
        var cities = new List<CityResult>(found.Count);
        foreach (CoreWeather.CityChoice c in found) cities.Add(new CityResult(c.Label, c.Lat, c.Lon));
        return new CitySearchOutcome(CitySearchStatus.Found, cities);
    }

    private static CitySearchOutcome Empty(CitySearchStatus status) => new(status, Array.Empty<CityResult>());
}

internal sealed class RollingWeatherLog : CoreWeather.IWeatherLog
{
    private readonly OpenTurzx.Core.Logging.RollingLog? _log;

    public RollingWeatherLog(OpenTurzx.Core.Logging.RollingLog? log) => _log = log;

    public void Write(string line)
    {
        try { _log?.Write(OpenTurzx.Core.Logging.LogLevel.Info, "weather", line); } catch (Exception) { }
    }
}

// S07 1.6: stores each good reading and shows the stored one after a restart until the first good fetch.
internal sealed class LastGoodWeather
{
    private readonly CoreWeather.WeatherService _service;
    private readonly CoreWeather.WeatherStorage _storage;
    private readonly WeatherErrorOnce _errors;
    private readonly Func<string>? _language;
    private int _saved;
    private string? _savedForm;
    private string? _savedLanguage;
    private DateTimeOffset _savedAt;

    public LastGoodWeather(CoreWeather.WeatherService service, CoreWeather.WeatherStorage storage,
        CoreWeather.IWeatherLog log, Func<string>? language)
    {
        _service = service;
        _storage = storage;
        _errors = new WeatherErrorOnce(log);
        _language = language;
    }

    public void Update()
    {
        try
        {
            CoreWeather.WeatherSettings settings = _storage.LoadSettings();
            int fetches = _service.GoodFetches;
            if (!_service.HasLiveReading)
            {
                _service.Restore(_storage.LoadLastGood(Key(settings), DateTimeOffset.UtcNow, settings.RefreshMinutes), settings);
                return;
            }
            string language = Language();
            string form = CoreWeather.WeatherUnitsScope.Derive(_service.DisplayUnits) + "|" + settings.TextMode;
            bool newFetch = fetches != _saved;
            // Same download: store it again only for other units or text form. A new language brings its own download.
            if (!newFetch && (form == _savedForm || language != _savedLanguage)) return;
            CoreWeather.WeatherReading now = _service.Current;
            if (now.State != CoreWeather.WeatherState.Ok) return;
            DateTimeOffset at = newFetch ? DateTimeOffset.UtcNow : _savedAt; // the age counts from the download
            _storage.SaveLastGood(Key(settings), now, at);
            _saved = fetches;
            _savedForm = form;
            _savedLanguage = language;
            _savedAt = at;
        }
        catch (Exception e)
        {
            _errors.Report("last weather not stored", e);
        }
    }

    private string Language() => _language?.Invoke() ?? System.Globalization.CultureInfo.CurrentUICulture.Name;

    // City, language, units and text form of the stored values; never the API key.
    private string Key(CoreWeather.WeatherSettings s) => string.Join('|',
        FormattableString.Invariant($"{s.Lat:0.####}_{s.Lon:0.####}"),
        Language(),
        CoreWeather.WeatherUnitsScope.Derive(_service.DisplayUnits),
        s.TextMode);
}

// Composer seam: test mode yields no service and no network; production builds one service from the
// weather settings + protected key and registers its periodic Tick on the device scheduler.
internal static class WeatherLiveComposer
{
    // Service.Tick itself honours the refresh interval (S07 1.5); this is only the polling cadence.
    private static readonly TimeSpan TickPeriod = TimeSpan.FromSeconds(15);

    public static WeatherLive Compose(
        string settingsDir,
        bool testMode,
        CoreWeather.ISecretProtector protector,
        HttpMessageHandler handler,
        ITimeSource clock,
        IDeviceScheduler scheduler,
        CoreWeather.IWeatherLog log,
        Func<string>? languageSource = null)
    {
        if (testMode) return new WeatherLive(null, new WeatherServiceStateSource(null));
        bool told = false;
        var storage = new CoreWeather.WeatherStorage(settingsDir, protector)
        {
            ReadFailed = error =>
            {
                if (told) return;
                told = true;
                log.Write("last weather file not readable: " + error);
            },
        };
        var service = new CoreWeather.WeatherService(storage.LoadSettings(), handler, clock, log) { LanguageSource = languageSource };
        var source = new WeatherServiceStateSource(service);
        var errors = new WeatherErrorOnce(log);
        ApplyDisplayUnits(service, settingsDir);
        var lastGood = new LastGoodWeather(service, storage, log, languageSource);
        lastGood.Update();
        source.Refresh();
        IDisposable job = scheduler.Every(TickPeriod, () =>
        {
            // Pick up key/city/units saved to weather-settings.json; ApplySettings only resets on key/location change.
            try { service.ApplySettings(storage.LoadSettings()); }
            catch (Exception e) { errors.Report("weather settings not applied", e); }
            ApplyDisplayUnits(service, settingsDir, errors);
            service.Tick();
            lastGood.Update();
            source.Refresh();
        });
        return new WeatherLive(service, source, job);
    }

    // City picker wiring; without storage (test mode) nothing is attached.
    internal static void AttachCitySearch(SettingsViewModel viewModel, CoreWeather.WeatherStorage? storage,
        CoreWeather.WeatherService? service, Func<string> uiLanguage, HttpMessageHandler? handler = null)
    {
        if (storage is null) return;
        viewModel.AttachCitySearch(new CitySearchAdapter(storage, handler ?? WeatherWiring.SharedTransport),
            new WeatherStorageSettingsSink(storage, service), uiLanguage);
    }

    // S08 SCOPE11: weather units follow the global display.units from the settings store.
    internal static void ApplyDisplayUnits(CoreWeather.WeatherService service, string settingsDir,
        WeatherErrorOnce? errors = null)
    {
        try
        {
            var store = new OpenTurzx.Core.Settings.SettingsStore(settingsDir);
            store.Load();
            service.SetDisplayUnits(OpenTurzx.Core.Settings.SettingsScope.ReadUnits(store.Model.Get("display.units")));
        }
        catch (Exception e) { errors?.Report("weather display units not applied", e); }
    }
}

// T086: single place that wires the key tester (one shared transport) and the launcher into the weather VM.
internal static class WeatherWiring
{
    private static readonly Lazy<HttpMessageHandler> Transport = new(OpenTurzx.Core.Shell.NetworkPolicy.CreateDefaultTransport);

    internal static HttpMessageHandler SharedTransport => Transport.Value;

    public static WeatherViewModel Build(IWeatherStateSource source, IAppSettingsStore store, IDialogService dialogs,
        CoreWeather.WeatherStorage storage, CoreWeather.WeatherService? service, IExternalLauncher launcher) =>
        new(source, store, dialogs, new WeatherStorageSettingsSink(storage, service),
            (key, ct) => CoreWeather.WeatherKeyTester.TestAsync(Transport.Value, key, ct), launcher.OpenUrl);
}
