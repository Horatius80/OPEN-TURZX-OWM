// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Weather;

namespace OpenTurzx.Editor;

// S11 4.1 telemetry source for the editor canvas. STUB (E4 RED): signatures only, behaviour not implemented.
public enum TelemetrySourceMode { Fake, Real, Freeze, Override }

public sealed class TelemetrySampleSource : IRenderData
{
    private readonly Func<string, double?>? _realProvider;
    private readonly Dictionary<string, double> _overrides = new(StringComparer.Ordinal);

    public TelemetrySampleSource(TelemetrySourceMode mode, Func<string, double?>? realProvider = null)
    {
        Mode = mode;
        _realProvider = realProvider;
    }

    public TelemetrySourceMode Mode { get; private set; }

    // Fake generator time t (also the clock used by GetValue).
    private static readonly DateTimeOffset DefaultT = new(2020, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private DateTimeOffset? _t;

    public DateTimeOffset T
    {
        get => _t ?? DefaultT;
        set => _t = value;
    }

    public bool IsFrozen { get; private set; }

    public bool HasRealProvider => _realProvider is not null;

    public int OverrideCount => _overrides.Count;

    private readonly Dictionary<string, string> _textOverrides = new(StringComparer.Ordinal);

    private static readonly Dictionary<string, string> TextDefaults = new(StringComparer.Ordinal)
    {
        ["cpu.model"] = "I9 10900K",
        ["gpu.model"] = "RTX3080TI",
        ["ram.model"] = "DDR4 3600",
        ["fps.mode"] = "flip",
        ["fps.target"] = "game.exe",
        ["weather.city"] = "Sample City",
        ["weather.condition"] = "Sunny",
        ["weather.wind.dir"] = "NE",
        ["weather.sunrise"] = "06:42",
        ["weather.sunset"] = "19:18",
        ["weather.moon.phase"] = "Waxing Gibbous",
    };

    private static readonly Dictionary<string, double> FixedValues = new(StringComparer.Ordinal)
    {
        ["cpu.temp"] = 88, ["cpu.temp.avg"] = 84, ["cpu.temp.max"] = 91, ["gpu.temp"] = 88, ["disk.temp"] = 88,
        ["cpu.fan"] = 1888, ["gpu.fan"] = 1888, ["fan.case1"] = 1888, ["fan.case2"] = 1888,
        ["ram.used"] = 8888, ["gpu.mem.used"] = 8888, ["gpu.clock"] = 8888,
        ["net.up"] = 888, ["net.down"] = 888,
        ["fps"] = 800,
        ["cpu.load"] = 88, ["gpu.load"] = 88,
        ["cpu.clock"] = 4800, ["cpu.clock.ghz"] = 4.80,
        ["cpu.power"] = 200, ["gpu.power"] = 200,
        ["cpu.voltage"] = 1.8, ["gpu.voltage"] = 1.8,
        ["audio.volume"] = 100,
        ["gpu.hotspot"] = 72, ["gpu.mem.temp"] = 68, ["gpu.mem.clock"] = 11500,
        ["gpu.fan.pct"] = 55, ["gpu.video.load"] = 12,
        ["cpu.max.load"] = 85, ["cpu.ccd1.temp"] = 64, ["cpu.ccd2.temp"] = 61,
        ["mb.vrm.temp"] = 48, ["mb.chipset.temp"] = 46,
        ["disk.health"] = 98, ["disk.read"] = 420, ["disk.write"] = 185,
        ["weather.temp"] = 20, ["weather.feels"] = 18, ["weather.min"] = 12, ["weather.max"] = 23,
        ["weather.humidity"] = 70, ["weather.wind"] = 3.5, ["weather.pressure"] = 1015,
        ["weather.clouds"] = 25, ["weather.visibility"] = 10.0, ["weather.gust"] = 6.2,
        ["weather.rain1h"] = 0.0, ["weather.aqi"] = 1, ["weather.pm25"] = 6.2,
        ["weather.moon.age"] = 10.8, ["weather.moon.illum"] = 84,
    };

    private static readonly Dictionary<string, string> FixedClockText = new(StringComparer.Ordinal)
    {
        ["clock.date"] = "2020-12-31",
        ["clock.time"] = "12:00:00",
        ["clock.day"] = "Sat",
    };

    private static string NeutralOf(string key)
    {
        int bar = key.IndexOf('|');
        return TextId(bar >= 0 ? key.Substring(0, bar) : key);
    }

    private static string TextId(string key) => OpenTurzx.Core.Telemetry.TelemetryCatalogue.Resolve(key)?.NeutralId ?? key;

    public void SetTextOverride(string key, string text) => _textOverrides[TextId(key)] = text;

    public void ClearTextOverride(string key) => _textOverrides.Remove(TextId(key));

    private Dictionary<string, string>? _frozenText;

    private sealed class FixedClock : ILocalClock
    {
        public DateTime Now { get; init; }
    }

    // Sample weather: one source of truth for weather.text and the weather element (S15 6.9).
    private static readonly WeatherReading SampleWeather = new(
        WeatherState.Ok, 20, 18, 12, 23, 70, 3.5, "NE", 2, 800, "Sunny", "wx-clear", "Sample City",
        PressureHpa: 1015, CloudsPct: 25, VisibilityKm: 10.0, WindGust: 6.2,
        SunriseUtc: 1735623720, SunsetUtc: 1735669080, Rain1hMm: 0.0,
        Forecast: new WeatherForecastDay[]
        {
            new(DateOnly.FromDateTime(DateTime.Today.AddDays(1)), 13, 24, "wx-clear", "Clear", 10),
            new(DateOnly.FromDateTime(DateTime.Today.AddDays(2)), 11, 21, "wx-partly", "Clouds", 25),
            new(DateOnly.FromDateTime(DateTime.Today.AddDays(3)), 9, 18, "wx-rain", "Rain", 70),
        },
        AirQuality: new WeatherAirQuality(1, 6.2));

    private sealed class SampleWeatherData(TelemetrySampleSource owner) : IWeatherRenderData
    {
        public WeatherReading? Current => owner.CurrentSampleWeather();
    }

    private IWeatherRenderData? _weatherSeam;

    public IWeatherRenderData? Weather => _weatherSeam ??= new SampleWeatherData(this);

    private WeatherReading CurrentSampleWeather()
    {
        string? cond = SampleConditionSource?.Invoke();
        var r = string.IsNullOrWhiteSpace(cond) ? SampleWeather : SampleWeather with { Text = cond };
        if (_overrides.TryGetValue("weather.temp", out var t)) r = r with { Temp = t };
        if (_overrides.TryGetValue("weather.humidity", out var h)) r = r with { Humidity = (int)Math.Round(h) };
        if (_overrides.TryGetValue("weather.pressure", out var p)) r = r with { PressureHpa = (int)Math.Round(p) };
        if (_overrides.TryGetValue("weather.clouds", out var c)) r = r with { CloudsPct = (int)Math.Round(c) };
        if (_overrides.TryGetValue("weather.aqi", out var a)) r = r with { AirQuality = new WeatherAirQuality(Math.Clamp((int)Math.Round(a), 1, 5), r.AirQuality?.Pm25 ?? 6.2) };
        return r;
    }

    public string DefaultWeatherText()
    {
        bool f = FahrenheitSource?.Invoke() ?? false;
        var baseW = CurrentSampleWeather();
        var w = f && baseW.Temp is { } c
            ? baseW with { Temp = Math.Round(OpenTurzx.Core.Telemetry.TelemetryTransforms.Fahrenheit(c), 1, MidpointRounding.AwayFromZero) }
            : baseW;
        return WeatherText.Compose(w, WindNameSource, LevelWordSource, fahrenheit: f);
    }

    public string? GetText(string key)
    {
        int bar = key.IndexOf('|');
        string sub = bar >= 0 ? key.Substring(bar + 1) : string.Empty;
        string id = TextId(bar >= 0 ? key.Substring(0, bar) : key);
        var overrides = _frozenText ?? _textOverrides;
        if (overrides.TryGetValue(id, out string? ov)) return ov;
        if (id.StartsWith("clock.", StringComparison.Ordinal))
        {
            if (_t is null && FixedClockText.TryGetValue(id, out string? fixedText)) return fixedText;
            var provider = new ClockProvider(new FixedClock { Now = (_frozenT ?? T).DateTime });
            provider.BeginTick();
            return provider.Read(id, sub) as string;
        }
        if (id == "weather.text") return DefaultWeatherText();
        return TextDefaults.TryGetValue(id, out string? d) ? d : null;
    }

    // Localises the sample weather wind direction; null = raw compass code.
    public Func<string, string>? WindNameSource { get; set; }

    public Func<string>? LevelWordSource { get; set; }

    public Func<string?>? SampleConditionSource { get; set; }

    // Global units seam (imperial -> Fahrenheit).
    public Func<bool>? FahrenheitSource { get; set; }

    public void SetMode(TelemetrySourceMode mode) => Mode = mode;

    public void Freeze(bool on)
    {
        IsFrozen = on;
        _frozenT = on ? T : null;
        _frozenReal.Clear();
        _frozenText = on ? new Dictionary<string, string>(_textOverrides, StringComparer.Ordinal) : null;
    }

    public void SetOverride(string key, double value) => _overrides[NeutralOf(key)] = value;

    public void ClearOverride(string key) => _overrides.Remove(NeutralOf(key));

    public void SetHistoryOverride(string key, IReadOnlyList<double> samples)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(samples);
        _historyOverrides[key] = samples.ToArray();
    }

    public void ClearHistoryOverride(string key) => _historyOverrides.Remove(key);

    // Deterministic fake value for (key, t): sine 5..95 with a per-key phase and period.
    public double? Sample(string key, DateTimeOffset t)
    {
        uint h = 2166136261;
        foreach (char c in key) h = (h ^ c) * 16777619;
        double phase = (h % 6283) / 1000.0;
        double period = 10 + (h >> 16) % 20;
        double sec = t.ToUnixTimeMilliseconds() / 1000.0;
        return Math.Round(50 + 45 * Math.Sin(2 * Math.PI * sec / period + phase), 3);
    }

    public double? GetValue(string key)
    {
        if (_overrides.TryGetValue(NeutralOf(key), out double ov)) return ov;
        if (Mode == TelemetrySourceMode.Real)
        {
            if (IsFrozen && _frozenReal.TryGetValue(key, out double? held)) return held;
            double? v = _realProvider?.Invoke(key);
            if (IsFrozen) _frozenReal[key] = v;
            return v;
        }
        if (FixedValues.TryGetValue(NeutralOf(key), out double fixedValue)) return fixedValue;
        return Sample(key, _frozenT ?? T);
    }

    public IReadOnlyList<double> GetHistory(string key)
    {
        if (_historyOverrides.TryGetValue(key, out var ho)) return ho;
        if (Mode == TelemetrySourceMode.Real) return Array.Empty<double>();
        DateTimeOffset end = _frozenT ?? T;
        var list = new List<double>(HistoryLength);
        for (int i = HistoryLength - 1; i >= 0; i--)
        {
            list.Add(Sample(key, end.AddSeconds(-i)) ?? 0);
        }
        return list;
    }

    // S03 history max 2..512; the renderer trims to Binding.History.
    private const int HistoryLength = 512;
    private DateTimeOffset? _frozenT;
    private readonly Dictionary<string, IReadOnlyList<double>> _historyOverrides = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double?> _frozenReal = new(StringComparer.Ordinal);
}
