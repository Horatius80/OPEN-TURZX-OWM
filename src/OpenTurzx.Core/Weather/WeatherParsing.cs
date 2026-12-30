// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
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

public sealed record WeatherForecastDay(
    DateOnly Date,
    double Min,
    double Max,
    string Icon,
    string Condition,
    int PopPct);

public sealed record WeatherAirQuality(int Aqi, double? Pm25);

// Snapshot of one parsed OpenWeather current-weather response (S07 sec 2) + optional A1/A2 extensions.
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
    string City,
    int? PressureHpa = null,
    int? CloudsPct = null,
    double? VisibilityKm = null,
    double? WindGust = null,
    long? SunriseUtc = null,
    long? SunsetUtc = null,
    double? Rain1hMm = null,
    IReadOnlyList<WeatherForecastDay>? Forecast = null,
    WeatherAirQuality? AirQuality = null);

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

            int? pressure = TryNum(main, "pressure", out double pr) ? Round(pr) : null;
            int? clouds = root.TryGetProperty("clouds", out JsonElement cl) && TryNum(cl, "all", out double cla) ? Math.Clamp(Round(cla), 0, 100) : null;
            double? vis = TryNum(root, "visibility", out double vm)
                ? OneDecimal(imperial ? vm / 1609.344 : vm / 1000.0)
                : null;
            double? gust = root.TryGetProperty("wind", out JsonElement w2) && TryNum(w2, "gust", out double gu)
                ? OneDecimal(imperial ? gu * 2.23694 : gu)
                : null;
            long? sunrise = root.TryGetProperty("sys", out JsonElement sys2) && TryNum(sys2, "sunrise", out double sr) ? (long)sr : null;
            long? sunset = root.TryGetProperty("sys", out JsonElement sys3) && TryNum(sys3, "sunset", out double ss) ? (long)ss : null;
            double? rain1h = null;
            if (root.TryGetProperty("rain", out JsonElement rn) && TryNum(rn, "1h", out double r1)) rain1h = OneDecimal(r1);
            else if (root.TryGetProperty("snow", out JsonElement sn) && TryNum(sn, "1h", out double s1h)) rain1h = OneDecimal(s1h);

            return new WeatherReading(WeatherState.Ok, OneDecimal(Conv(temp)), OneDecimal(Conv(feels)), OneDecimal(Conv(min)),
                OneDecimal(Conv(max)), humidity, shownWind, dir, WeatherMapping.Beaufort(speed), id, text, cd.Icon, city,
                pressure, clouds, vis, gust, sunrise, sunset, rain1h);
        }
        catch (Exception)
        {
            return Bad();
        }
    }

    // Parses /data/2.5/forecast (3-hour steps) into up to 3 upcoming daily summaries (skipping today).
    public static IReadOnlyList<WeatherForecastDay> ParseForecast(string? json, string units = "metric", string textMode = "short")
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<WeatherForecastDay>();
        try
        {
            bool imperial = string.Equals(units, "imperial", StringComparison.Ordinal);
            double Conv(double c) => imperial ? c * 9.0 / 5.0 + 32.0 : c;
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("list", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
                return Array.Empty<WeatherForecastDay>();

            int tzOffset = 0;
            if (root.TryGetProperty("city", out JsonElement cityEl) && TryNum(cityEl, "timezone", out double tz))
                tzOffset = (int)tz;

            DateOnly today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.AddSeconds(tzOffset).DateTime);
            var buckets = new SortedDictionary<DateOnly, (double Min, double Max, int BestNoonDist, string Icon, string Cond, int Pop)>();

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (!TryNum(item, "dt", out double dtv)) continue;
                if (!item.TryGetProperty("main", out JsonElement m) || !TryNum(m, "temp", out double temp)) continue;
                double tMin = TryNum(m, "temp_min", out double mn) ? mn : temp;
                double tMax = TryNum(m, "temp_max", out double mx) ? mx : temp;
                int pop = TryNum(item, "pop", out double p) ? Math.Clamp(Round(p * 100.0), 0, 100) : 0;

                DateTime localDt = DateTimeOffset.FromUnixTimeSeconds((long)dtv).AddSeconds(tzOffset).DateTime;
                DateOnly day = DateOnly.FromDateTime(localDt);
                if (day <= today) continue;

                int dist = Math.Abs(localDt.Hour - 12);
                string icon = "wx-cloudy";
                string cond = "";
                if (item.TryGetProperty("weather", out JsonElement wa) && wa.ValueKind == JsonValueKind.Array && wa.GetArrayLength() > 0)
                {
                    JsonElement w0 = wa[0];
                    int? cid = TryNum(w0, "id", out double idv) ? (int)idv : null;
                    string ic = w0.TryGetProperty("icon", out JsonElement icEl) && icEl.ValueKind == JsonValueKind.String ? icEl.GetString() ?? "" : "";
                    string desc = w0.TryGetProperty("description", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() ?? "" : "";
                    // Daily forecast icons should always be daytime icons.
                    if (ic.EndsWith("n", StringComparison.Ordinal)) ic = ic[..^1] + "d";
                    ConditionDisplay cd = cid is int c ? WeatherMapping.TextAndIcon(c, ic) : new ConditionDisplay("", "wx-cloudy");
                    icon = cd.Icon;
                    cond = string.Equals(textMode, "localized", StringComparison.Ordinal) && desc.Length > 0
                        ? char.ToUpperInvariant(desc[0]) + desc[1..]
                        : cd.Text;
                }

                if (!buckets.TryGetValue(day, out var cur))
                {
                    buckets[day] = (tMin, tMax, dist, icon, cond, pop);
                }
                else
                {
                    double nMin = Math.Min(cur.Min, tMin);
                    double nMax = Math.Max(cur.Max, tMax);
                    int nPop = Math.Max(cur.Pop, pop);
                    if (dist < cur.BestNoonDist)
                        buckets[day] = (nMin, nMax, dist, icon, cond, nPop);
                    else
                        buckets[day] = (nMin, nMax, cur.BestNoonDist, cur.Icon, cur.Cond, nPop);
                }
            }

            var result = new List<WeatherForecastDay>(3);
            foreach (var (day, b) in buckets)
            {
                result.Add(new WeatherForecastDay(day, OneDecimal(Conv(b.Min)), OneDecimal(Conv(b.Max)), b.Icon, b.Cond, b.Pop));
                if (result.Count == 3) break;
            }
            return result;
        }
        catch (Exception)
        {
            return Array.Empty<WeatherForecastDay>();
        }
    }

    // Parses /data/2.5/air_pollution into AQI (1..5) and PM2.5 (ug/m3).
    public static WeatherAirQuality? ParseAirQuality(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("list", out JsonElement list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
                return null;
            JsonElement first = list[0];
            if (!first.TryGetProperty("main", out JsonElement m) || !TryNum(m, "aqi", out double aqi))
                return null;
            double? pm25 = first.TryGetProperty("components", out JsonElement comp) && TryNum(comp, "pm2_5", out double pm)
                ? OneDecimal(pm)
                : null;
            return new WeatherAirQuality(Math.Clamp(Round(aqi), 1, 5), pm25);
        }
        catch (Exception)
        {
            return null;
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

    public static string BuildForecastUri(WeatherSettings settings, string uiLang)
    {
        string lang = MapLang(uiLang ?? "");
        CultureInfo inv = CultureInfo.InvariantCulture;
        return "https://api.openweathermap.org/data/2.5/forecast?lat=" + settings.Lat.ToString("0.####", inv)
            + "&lon=" + settings.Lon.ToString("0.####", inv)
            + "&units=metric&lang=" + lang
            + "&appid=" + Uri.EscapeDataString((settings.ApiKey ?? "").Trim());
    }

    public static string BuildAirQualityUri(WeatherSettings settings)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        return "https://api.openweathermap.org/data/2.5/air_pollution?lat=" + settings.Lat.ToString("0.####", inv)
            + "&lon=" + settings.Lon.ToString("0.####", inv)
            + "&appid=" + Uri.EscapeDataString((settings.ApiKey ?? "").Trim());
    }
}
