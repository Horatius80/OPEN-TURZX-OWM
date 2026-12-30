// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;

namespace OpenTurzx.Core.Render;

// S03 sec 3.8 / WR1: text shown by a weather element. Shared by the renderer and RenderGeometry.
public static class WeatherText
{
    public const string Missing = "--";

    public static string For(OpenWeatherElement e, IRenderData? data, Func<string, string>? windName = null, bool fahrenheit = false, Func<string>? levelWord = null, Func<string, string>? moonName = null, Func<string>? feelsWord = null)
    {
        var moon = ResolveMoon(data);
        string MoonLabel() => moonName?.Invoke(moon.PhaseKey) is { Length: > 0 } ml ? ml : moon.DefaultName;

        var r = data?.Weather?.Current;
        bool useF = fahrenheit || e.Fahrenheit;
        double ConvT(double t) => (e.Fahrenheit && !fahrenheit) ? TelemetryTransforms.Fahrenheit(t) : t;

        if (!string.IsNullOrWhiteSpace(e.Format))
            return FormatTemplate(e.Format, r, moon, MoonLabel(), windName, fahrenheit, ConvT, feelsWord);

        string u = e.Unit ?? string.Empty;
        switch (e.Field)
        {
            case "moonPhase":
                return MoonLabel();
            case "moonIllum":
                return Number(moon.IlluminationPct, u.Length > 0 ? u : "%");
            case "moonAge":
                return OneDec(moon.AgeDays, u.Length > 0 ? u : " d");
        }
        if (e.DisplayMode is "moonText" or "moonBoth")
            return $"{MoonLabel()} · {moon.IlluminationPct}%";
        if (r is null) return Missing;

        switch (e.Field)
        {
            case "temperature":
                return r.Temp is { } t ? Temperature(ConvT(t), u) : Missing;
            case "feels":
                return r.Feels is { } fl ? Temperature(ConvT(fl), u) : Missing;
            case "min":
                return r.Min is { } mn ? Temperature(ConvT(mn), u) : Missing;
            case "max":
                return r.Max is { } mx ? Temperature(ConvT(mx), u) : Missing;
            case "condition":
                return string.IsNullOrEmpty(r.Text) ? Missing : r.Text;
            case "humidity":
                return r.Humidity is { } h ? Number(h, u) : Missing;
            case "pressure":
                if (r.PressureHpa is not { } pr) return Missing;
                return fahrenheit
                    ? (Math.Round(pr * 0.02953, 2, MidpointRounding.AwayFromZero)).ToString("0.00", CultureInfo.InvariantCulture) + (u.Length > 0 ? u : " inHg")
                    : Number(pr, u.Length > 0 ? u : " hPa");
            case "clouds":
                return r.CloudsPct is { } cl ? Number(cl, u.Length > 0 ? u : "%") : Missing;
            case "visibility":
                return r.VisibilityKm is { } vis ? OneDec(vis, u.Length > 0 ? u : (fahrenheit ? " mi" : " km")) : Missing;
            case "windSpeed":
                return r.Wind is { } w ? Number(w, u) : Missing;
            case "gust":
                return r.WindGust is { } gu ? OneDec(gu, u.Length > 0 ? u : (fahrenheit ? " mph" : " m/s")) : Missing;
            case "windDir":
                return r.WindDir is { } wd ? (windName?.Invoke(wd) ?? wd) : Missing;
            case "beaufort":
                return r.Beaufort is { } bf ? Number(bf, u) : Missing;
            case "sunrise":
                return r.SunriseUtc is { } sr ? FormatSunTime(sr, fahrenheit) : Missing;
            case "sunset":
                return r.SunsetUtc is { } ss ? FormatSunTime(ss, fahrenheit) : Missing;
            case "rain1h":
                return r.Rain1hMm is { } rn ? OneDec(rn, u.Length > 0 ? u : " mm") : "0.0" + (u.Length > 0 ? u : " mm");
            case "aqi":
                return r.AirQuality is { } aq ? Number(aq.Aqi, u) : Missing;
            case "pm25":
                return r.AirQuality?.Pm25 is { } pm ? OneDec(pm, u.Length > 0 ? u : " µg/m³") : Missing;
            case "city":
                return string.IsNullOrEmpty(r.City) ? Missing : r.City;
            default:
                return Compose(r, windName, levelWord, fahrenheit);
        }
    }

    public static MoonPhaseInfo ResolveMoon(IRenderData? data)
    {
        if (data?.GetValue("weather.moon.age") is { } ageOv && double.IsFinite(ageOv))
            return MoonPhaseCalculator.FromAgeDays(ageOv);
        return MoonPhaseCalculator.FromUtc(DateTimeOffset.UtcNow);
    }

    private static string FormatTemplate(string tpl, WeatherReading? r, MoonPhaseInfo moon, string moonLabel, Func<string, string>? windName, bool fahrenheit, Func<double, double> convT, Func<string>? feelsWord = null)
    {
        string deg = fahrenheit ? "°F" : "°C";
        string s = tpl;
        string feelsLbl = feelsWord?.Invoke() is { Length: > 0 } fw ? fw : "Feels";
        s = s.Replace("{feelsLabel}", feelsLbl, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{moon}", moonLabel, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{moonIllum}", moon.IlluminationPct + "%", StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{moonAge}", OneDec(moon.AgeDays, " d"), StringComparison.OrdinalIgnoreCase);
        if (r is null) return s;
        s = s.Replace("{temp}", r.Temp is { } t ? Temperature(convT(t), deg) : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{feels}", r.Feels is { } fl ? Temperature(convT(fl), deg) : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{min}", r.Min is { } mn ? Temperature(convT(mn), deg) : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{max}", r.Max is { } mx ? Temperature(convT(mx), deg) : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{cond}", string.IsNullOrEmpty(r.Text) ? Missing : r.Text, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{city}", string.IsNullOrEmpty(r.City) ? Missing : r.City, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{humidity}", r.Humidity is { } h ? Number(h, "%") : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{pressure}", r.PressureHpa is { } pr ? (fahrenheit ? Math.Round(pr * 0.02953, 2).ToString("0.00", CultureInfo.InvariantCulture) + " inHg" : pr + " hPa") : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{clouds}", r.CloudsPct is { } cl ? cl + "%" : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{visibility}", r.VisibilityKm is { } vis ? OneDec(vis, fahrenheit ? " mi" : " km") : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{wind}", r.Wind is { } w ? OneDec(w, fahrenheit ? " mph" : " m/s") : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{gust}", r.WindGust is { } gu ? OneDec(gu, fahrenheit ? " mph" : " m/s") : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{windDir}", r.WindDir is { } wd ? (windName?.Invoke(wd) ?? wd) : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{sunrise}", r.SunriseUtc is { } sr ? FormatSunTime(sr, fahrenheit) : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{sunset}", r.SunsetUtc is { } ss ? FormatSunTime(ss, fahrenheit) : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{rain1h}", r.Rain1hMm is { } rn ? OneDec(rn, " mm") : "0.0 mm", StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{aqi}", r.AirQuality is { } aq ? aq.Aqi.ToString(CultureInfo.InvariantCulture) : Missing, StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{pm25}", r.AirQuality?.Pm25 is { } pm ? OneDec(pm, " µg/m³") : Missing, StringComparison.OrdinalIgnoreCase);
        return s;
    }

    private static string FormatSunTime(long unixSec, bool twelveHour) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSec).ToLocalTime().ToString(twelveHour ? "h:mm tt" : "HH:mm", CultureInfo.InvariantCulture);

    public static string Compose(WeatherReading r, Func<string, string>? windName = null, Func<string>? levelWord = null, bool fahrenheit = false)
    {
        if (r.Temp is not { } temp) return Missing;
        string code = r.WindDir ?? "N";
        string dir = windName?.Invoke(code) ?? code;
        string level = levelWord?.Invoke() is { Length: > 0 } lw ? lw : "Level";
        string wind = (dir + (r.Beaufort ?? 0).ToString(CultureInfo.InvariantCulture) + level).PadLeft(6, ' ');
        return (r.Text ?? string.Empty).PadLeft(3, ' ') + " " + wind + "  " + Temperature(temp, null) + "\u00B0" + (fahrenheit ? "F" : "C");
    }

    private static string Temperature(double v, string? unit) =>
        (Math.Round(v, 1, MidpointRounding.AwayFromZero) + 0.0).ToString("0.0", CultureInfo.InvariantCulture) + (unit ?? string.Empty);

    private static string OneDec(double v, string? unit) =>
        (Math.Round(v, 1, MidpointRounding.AwayFromZero) + 0.0).ToString("0.0", CultureInfo.InvariantCulture) + (unit ?? string.Empty);

    private static string Number(double v, string? unit) =>
        Math.Round(v, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + (unit ?? string.Empty);
}
