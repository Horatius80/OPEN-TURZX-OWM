// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenTurzx.Core.Telemetry;

// S06 sec 3-5 mode seams. RED stubs only: signature-only, behaviour not implemented yet.
// Providers below return null from Read; TelemetryDisplay throws NotImplementedException.

// S06 smoothing option. Null in TelemetryEngineOptions = raw values (T42).
public enum TelemetrySmoothingKind
{
    None,
    Ema,
}

public sealed record TelemetrySmoothing(TelemetrySmoothingKind Kind, double Alpha)
{
    public static TelemetrySmoothing Ema(double alpha) => new(TelemetrySmoothingKind.Ema, alpha);
}

// Device-change notification (S06 sec 3 hardware change). Engine subscribes when options supply one.
public interface IHardwareChangeSource
{
    event EventHandler? HardwareChanged;
}

// Providers that cache OS inventory (drives, NICs, GPUs) re-enumerate here.
public interface IHardwareAwareProvider
{
    void OnHardwareChanged();
}

// S13 fps source (ETW present events). EtwAvailable false = ETW unavailable (access denied, S13 4.4).
// Fps 0 with SessionRunning = session running, no game target. Null values = not available.
public sealed record FpsSample(
    bool EtwAvailable,
    bool SessionRunning,
    string? Mode,
    string? Target,
    double? Fps,
    double? Low1,
    double? FrametimeMs);

public interface IFpsSource
{
    FpsSample Current { get; }
}

// fps, fps.low1, fps.frametime, fps.mode, fps.target (S06 sec 2.1). RED stub: Read returns null.
public sealed class FpsProvider : ITelemetryProvider
{
    private static readonly string[] KeyIds = { "fps", "fps.low1", "fps.frametime", "fps.mode", "fps.target" };
    private readonly IFpsSource _source;

    public FpsProvider(IFpsSource source) => _source = source;

    public string Id => "fps";
    public IReadOnlyList<ProviderKey> Keys { get; } = KeyIds.Select(k => new ProviderKey(k, 0)).ToList();
    public bool NeedsAdmin => false;
    public bool IsRing0 => false;
    public ProbeResult Probe() => new(true, string.Empty);
    public void Init() { }
    public object? Read(string key, string sub)
    {
        var s = _source.Current;
        if (!s.EtwAvailable) return TelemetryReadSignal.NeedsAdmin;
        return key switch
        {
            "fps" => s.Fps,
            "fps.low1" => s.Low1,
            "fps.frametime" => s.FrametimeMs,
            "fps.mode" => s.Mode,
            "fps.target" => s.Target ?? string.Empty,
            _ => null,
        };
    }

    public void Dispose() { }
}

// S07 weather source state. NoKey = no API key configured; Stale = last values kept.
public enum WeatherSourceState
{
    Ok,
    NoKey,
    Stale,
}

public interface IWeatherSource
{
    WeatherSourceState State { get; }
    object? Read(string key);
}

// weather.* rows (S06 sec 2.1, S07 sec 2): 13 keys. RED stub: Read returns null.
public sealed class WeatherProvider : ITelemetryProvider
{
    private static readonly string[] KeyIds =
    {
        "weather.text", "weather.temp", "weather.feels", "weather.min", "weather.max",
        "weather.humidity", "weather.wind", "weather.windDir", "weather.beaufort", "weather.cond",
        "weather.icon", "weather.city", "weather.updated",
        "weather.pressure", "weather.clouds", "weather.visibility", "weather.gust",
        "weather.sunrise", "weather.sunset", "weather.rain1h", "weather.aqi", "weather.pm25",
        "weather.moon.phase", "weather.moon.illum", "weather.moon.age",
    };
    private readonly IWeatherSource _source;

    public WeatherProvider(IWeatherSource source) => _source = source;

    public string Id => "weather";
    public IReadOnlyList<ProviderKey> Keys { get; } = KeyIds.Select(k => new ProviderKey(k, 0)).ToList();
    public bool NeedsAdmin => false;
    public bool IsRing0 => false;
    public ProbeResult Probe() => new(true, string.Empty);
    public void Init() { }
    public object? Read(string key, string sub)
    {
        if (key == "weather.moon.phase") return OpenTurzx.Core.Weather.MoonPhaseCalculator.FromUtc(DateTimeOffset.UtcNow).DefaultName;
        if (key == "weather.moon.illum") return (double)OpenTurzx.Core.Weather.MoonPhaseCalculator.FromUtc(DateTimeOffset.UtcNow).IlluminationPct;
        if (key == "weather.moon.age") return OpenTurzx.Core.Weather.MoonPhaseCalculator.FromUtc(DateTimeOffset.UtcNow).AgeDays;
        if (_source.State == WeatherSourceState.NoKey)
            return key == "weather.text" ? string.Empty : null;
        return _source.Read(key);
    }

    public void Dispose() { }
}

// S06 sec 5 T31 consumer-side display rules. RED stub: not implemented.
public static class TelemetryDisplay
{
    // Ring/bar rate for a null value is 0.
    public static double BarRate(double? value) => value ?? 0.0;

    // Text for a null model string is the placeholder "--".
    public static string Text(string? value) => value ?? "--";
}
