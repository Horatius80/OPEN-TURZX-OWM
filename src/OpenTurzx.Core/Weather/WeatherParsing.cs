// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.Text.Json;

namespace OpenTurzx.Core.Weather;

// S07 sec 1-3. Pure parsing and mapping, no HTTP.

public enum WeatherState
{
    Ok,
    Stale,
    NoKey,
    NoLocation,
    InvalidKey,
    RateLimited,
    Offline,
    BadResponse,
}

// Snapshot of one parsed OpenWeather current-weather response (S07 sec 2). Numbers after unit conversion.
public sealed record WeatherReading(
    WeatherState State,
    double? Temp,
    double? Feels,
    double? Min,
    double? Max,
    int? Humidity,
    double? Wind,
    string? WindDir,
    int? Beaufort,
    int? ConditionId,
    string Text,
    string Icon,
    string City);

// Condition text and own icon id (S07 sec 2.1, 2.2).
public sealed record ConditionDisplay(string Text, string Icon);

// Settings as stored (S07 sec 3). Units is "metric" or "imperial"; Language is "auto" or a code.
public sealed record WeatherSettings(
    string ApiKey,
    string Units,
    int RefreshMinutes,
    string Language,
    string TextMode,
    double Lat,
    double Lon,
    string Label)
{
    private static readonly string[] KnownLanguages =
        { "auto", "en", "cs", "sk", "hu", "it", "pl", "ua", "fr", "de", "ja", "ko", "zh-Hans", "zh-Hant", "zh-CN", "zh-TW" };

    // Normalises raw values: refreshMinutes clamp 10..720, units other than imperial -> metric,
    // unknown language -> auto (S07 sec 1.5, 3).
    public static WeatherSettings Clamp(WeatherSettings raw)
    {
        string units = string.Equals(raw.Units, "imperial", StringComparison.Ordinal) ? "imperial" : "metric";
        string lang = "auto";
        foreach (string k in KnownLanguages)
        {
            if (string.Equals(k, raw.Language, StringComparison.OrdinalIgnoreCase)) { lang = k; break; }
        }
        return raw with { Units = units, RefreshMinutes = Math.Clamp(raw.RefreshMinutes, 10, 720), Language = lang };
    }

    // The key never appears in string output (S07 sec 3).
    private bool PrintMembers(System.Text.StringBuilder sb)
    {
        sb.Append("ApiKey = ").Append(string.IsNullOrEmpty(ApiKey) ? "none" : "set")
          .Append(", Units = ").Append(Units).Append(", RefreshMinutes = ").Append(RefreshMinutes)
          .Append(", Language = ").Append(Language).Append(", TextMode = ").Append(TextMode);
        return true;
    }
}

public static class WeatherParser
{
    private static WeatherReading Bad() =>
        new(WeatherState.BadResponse, null, null, null, null, null, null, null, null, null, "", "wx-unknown", "");

    private static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    private static double OneDecimal(double v) => Math.Round(v, 1, MidpointRounding.AwayFromZero) + 0.0; // + 0.0: no -0.0

    private static bool TryNum(JsonElement parent, string name, out double value)
    {
        value = 0;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement e)
            && e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out value) && double.IsFinite(value);
    }

    // Parses a current-weather JSON body. units "imperial" converts; anything else is metric.
    // textMode "localized" takes the text from weather[0].description; anything else is the short name (S07 sec 2.1).
    // Never throws to callers: malformed input yields State = BadResponse.
    public static WeatherReading Parse(string json, string units = "metric", string textMode = "short")
    {
        try
        {
            bool imperial = string.Equals(units, "imperial", StringComparison.Ordinal);
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("main", out JsonElement main)
                || !TryNum(main, "temp", out double temp))
                return Bad();

            double Conv(double c) => imperial ? c * 9.0 / 5.0 + 32.0 : c;
            double feels = TryNum(main, "feels_like", out double f) ? f : temp;
            double min = TryNum(main, "temp_min", out double mn) ? mn : temp;
            double max = TryNum(main, "temp_max", out double mx) ? mx : temp;
            int? humidity = TryNum(main, "humidity", out double h) ? Round(h) : null;

            double speed = 0;
            string? dir = null;
            if (root.TryGetProperty("wind", out JsonElement wind))
            {
                if (TryNum(wind, "speed", out double sp)) speed = sp;
                if (TryNum(wind, "deg", out double dg)) dir = WeatherMapping.Compass(dg);
            }
            double shownWind = Math.Round(imperial ? speed * 2.23694 : speed, 1, MidpointRounding.AwayFromZero);

            int? id = null;
            string icon = "";
            string description = "";
            if (root.TryGetProperty("weather", out JsonElement w) && w.ValueKind == JsonValueKind.Array && w.GetArrayLength() > 0)
            {
                JsonElement w0 = w[0];
                if (TryNum(w0, "id", out double idv)) id = (int)idv;
                if (w0.ValueKind == JsonValueKind.Object && w0.TryGetProperty("icon", out JsonElement ic)
                    && ic.ValueKind == JsonValueKind.String) icon = ic.GetString() ?? "";
                if (w0.ValueKind == JsonValueKind.Object && w0.TryGetProperty("description", out JsonElement de)
                    && de.ValueKind == JsonValueKind.String) description = de.GetString() ?? "";
            }
            ConditionDisplay cd = id is int cid ? WeatherMapping.TextAndIcon(cid, icon) : new ConditionDisplay("", "wx-unknown");
            string text = cd.Text;
            if (string.Equals(textMode, "localized", StringComparison.Ordinal))
            {
                text = description.Replace(",", "").Replace("\"", "");
                if (text.Length > 0) text = char.ToUpperInvariant(text[0]) + text.Substring(1);
            }

            string city = "";
            if (root.TryGetProperty("name", out JsonElement nm) && nm.ValueKind == JsonValueKind.String) city = nm.GetString() ?? "";
            if (root.TryGetProperty("sys", out JsonElement sys) && sys.ValueKind == JsonValueKind.Object
                && sys.TryGetProperty("country", out JsonElement co) && co.ValueKind == JsonValueKind.String)
            {
                string c = co.GetString() ?? "";
                if (c.Length > 0) city = city.Length > 0 ? city + " " + c : c;
            }

            return new WeatherReading(WeatherState.Ok, OneDecimal(Conv(temp)), OneDecimal(Conv(feels)), OneDecimal(Conv(min)),
                OneDecimal(Conv(max)), humidity, shownWind, dir, WeatherMapping.Beaufort(speed), id, text, cd.Icon, city);
        }
        catch (Exception)
        {
            return Bad();
        }
    }
}

public static class WeatherMapping
{
    private static readonly double[] BeaufortLimits =
        { 0.3, 1.6, 3.4, 5.5, 8.0, 10.8, 13.9, 17.2, 20.8, 24.5, 28.5, 32.7 };

    private static readonly string[] Points = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

    // Condition id + service icon code (ends with 'n' at night) -> text and own icon id (S07 sec 2.1, 2.2).
    public static ConditionDisplay TextAndIcon(int id, string icon)
    {
        bool night = icon is not null && icon.EndsWith('n');
        return id switch
        {
            >= 200 and <= 299 => new("Thundershower", "wx-thunder"),
            >= 300 and <= 399 => new("Drizzle", "wx-drizzle"),
            500 => new("Light Rain", "wx-rain-light"),
            501 => new("Moderate Rain", "wx-rain"),
            >= 502 and <= 504 => new("Heavy Rain", "wx-rain-heavy"),
            511 => new("Freezing Rain", "wx-freezing-rain"),
            >= 520 and <= 599 => new("Shower Rain", "wx-shower"),
            600 => new("Light Snow", "wx-snow-light"),
            601 => new("Snow", "wx-snow"),
            602 => new("Heavy Snow", "wx-snow-heavy"),
            >= 611 and <= 616 => new("Sleet", "wx-sleet"),
            >= 620 and <= 699 => new("Snow Flurry", "wx-snow"),
            701 => new("Mist", "wx-mist"),
            711 or 721 or 762 => new("Haze", "wx-haze"),
            731 or 751 or 761 => new("Dust", "wx-dust"),
            741 => new("Fog", "wx-fog"),
            771 => new("Windy", "wx-wind"),
            781 => new("Tornado", "wx-tornado"),
            800 => night ? new("Clear", "wx-clear-night") : new("Sunny", "wx-clear"),
            801 or 802 => new("Partly Cloudy", night ? "wx-partly-night" : "wx-partly"),
            803 => new("Cloudy", "wx-cloudy"),
            804 => new("Overcast", "wx-overcast"),
            _ => new("Cloudy", "wx-cloudy"),
        };
    }

    // Wind speed m/s -> Beaufort 0..12 (S07 sec 2 thresholds 0.3 .. 32.7).
    public static int Beaufort(double metersPerSecond)
    {
        int n = 0;
        foreach (double limit in BeaufortLimits)
        {
            if (metersPerSecond >= limit) n++;
        }
        return n;
    }

    // Wind direction in degrees -> N NE E SE S SW W NW (S07 sec 2, round half to even of deg/45 mod 8).
    public static string Compass(double degrees)
    {
        long k = (long)Math.Round(degrees / 45.0, MidpointRounding.ToEven);
        return Points[(int)(((k % 8) + 8) % 8)];
    }
}

public static class WeatherRequest
{
    private static string MapLang(string code)
    {
        string tag = code.Trim().ToLowerInvariant().Replace('_', '-');
        while (true)
        {
            string? mapped = MapTag(tag);
            if (mapped != null)
            {
                return mapped;
            }

            int cut = tag.LastIndexOf('-');
            if (cut < 0)
            {
                return "en";
            }

            tag = tag.Substring(0, cut);
        }
    }

    private static string? MapTag(string tag) => tag switch
    {
        "cs" => "cz",
        "sk" => "sk",
        "hu" => "hu",
        "zh" or "zh-cn" or "zh-hans" or "zh-sg" => "zh_cn",
        "zh-tw" or "zh-hant" or "zh-hk" or "zh-mo" => "zh_tw",
        "ja" => "ja",
        "ko" => "kr",
        "fr" => "fr",
        "de" => "de",
        "it" => "it",
        "pl" => "pl",
        "ua" or "uk" => "ua",
        _ => null,
    };

    // GET /data/2.5/weather?lat=&lon=&units=metric&lang=&appid= (S07 sec 1).
    // lang: always mapped from the interface language (S07 sec 1 language map); the stored
    // settings.Language is kept readable but never pins the weather language (T1056, user 2026-12-26).
    public static string BuildUri(WeatherSettings settings, string uiLang)
    {
        string lang = MapLang(uiLang ?? "");
        CultureInfo inv = CultureInfo.InvariantCulture;
        return "https://api.openweathermap.org/data/2.5/weather?lat=" + settings.Lat.ToString("0.####", inv)
            + "&lon=" + settings.Lon.ToString("0.####", inv)
            + "&units=metric&lang=" + lang
            + "&appid=" + Uri.EscapeDataString((settings.ApiKey ?? "").Trim());
    }
}
