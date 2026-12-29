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

    public static string For(OpenWeatherElement e, IRenderData? data, Func<string, string>? windName = null, bool fahrenheit = false, Func<string>? levelWord = null)
    {
        var r = data?.Weather?.Current;
        if (r is null) return Missing;
        switch (e.Field)
        {
            case "temperature":
                if (r.Temp is not { } t) return Missing;
                return Temperature(e.Fahrenheit && !fahrenheit ? TelemetryTransforms.Fahrenheit(t) : t, e.Unit);
            case "humidity":
                return r.Humidity is { } h ? Number(h, e.Unit) : Missing;
            case "windSpeed":
                return r.Wind is { } w ? Number(w, e.Unit) : Missing;
            case "city":
                return string.IsNullOrEmpty(r.City) ? Missing : r.City;
            default:
                return Compose(r, windName, levelWord, fahrenheit);
        }
    }

    public static string Compose(WeatherReading r, Func<string, string>? windName = null, Func<string>? levelWord = null, bool fahrenheit = false)
    {
        if (r.Temp is not { } temp) return Missing;
        string code = r.WindDir ?? "N";
        string dir = windName?.Invoke(code) ?? code;
        string level = levelWord?.Invoke() is { Length: > 0 } lw ? lw : "Level";
        string wind = (dir + (r.Beaufort ?? 0).ToString(CultureInfo.InvariantCulture) + level).PadLeft(6, ' ');
        return (r.Text ?? string.Empty).PadLeft(3, ' ') + " " + wind + "  " + Temperature(temp, null) + "\u00B0" + (fahrenheit ? "F" : "C");
    }

    // One decimal; + 0.0 turns a rounded -0.0 into 0.0.
    private static string Temperature(double v, string? unit) =>
        (Math.Round(v, 1, MidpointRounding.AwayFromZero) + 0.0).ToString("0.0", CultureInfo.InvariantCulture) + (unit ?? string.Empty);

    private static string Number(double v, string? unit) =>
        Math.Round(v, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + (unit ?? string.Empty);
}
