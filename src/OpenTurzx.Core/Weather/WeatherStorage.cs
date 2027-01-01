// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S07 sec 1.4 (city search), 1.6 (last-good persistence), 3 (key storage, validation, corrupt file).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenTurzx.Core.Shell;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTurzx.Core.Weather;

// DPAPI seam (S07 sec 3). The real CurrentUser DPAPI adapter comes later in the app layer.
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);

    // Throws CryptographicException when the blob cannot be decrypted (other user or machine).
    byte[] Unprotect(byte[] cipher);
}

public enum KeyTestResult
{
    Valid,
    Invalid,
    CouldNotVerify,
}

public sealed record KeyCheck(bool Accepted, string Normalized, string? Message);

public static class WeatherKeyRules
{
    // Trim; empty accepted (disables weather); non-empty must be 16..64 printable ASCII without whitespace.
    public static KeyCheck Validate(string raw)
    {
        string key = (raw ?? string.Empty).Trim();
        if (key.Length == 0) return new KeyCheck(true, string.Empty, null);
        if (key.Length < 16 || key.Length > 64)
            return new KeyCheck(false, key, "API key must be 16 to 64 characters.");
        foreach (char c in key)
        {
            if (c < 0x21 || c > 0x7E)
                return new KeyCheck(false, key, "API key may contain only printable ASCII characters without spaces.");
        }
        return new KeyCheck(true, key, null);
    }
}

public static class WeatherKeyTester
{
    // "Test key" call (S07 sec 3): 200 = Valid, 401 = Invalid, other status or timeout = CouldNotVerify.
    public static async Task<KeyTestResult> TestAsync(HttpMessageHandler handler, string apiKey, CancellationToken ct)
    {
        try
        {
            using var client = NetworkPolicy.CreateClient(handler, NetworkPolicy.CurrentVersion(), updateChecksEnabled: false, disposeTransport: false);
            string url = "https://api.openweathermap.org/data/2.5/weather?lat=50.08&lon=14.42&units=metric&appid="
                + Uri.EscapeDataString((apiKey ?? string.Empty).Trim());
            using HttpResponseMessage resp = await client.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.StatusCode == System.Net.HttpStatusCode.OK) return KeyTestResult.Valid;
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized) return KeyTestResult.Invalid;
            return KeyTestResult.CouldNotVerify;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return KeyTestResult.CouldNotVerify;
        }
    }
}

// Per-user config file (settings) and last-good cache (S07 sec 1.6, 3). Key is stored only as a protected blob.
public sealed class WeatherStorage
{
    private const string SettingsFile = "weather-settings.json";
    private const string LastGoodFile = "weather-lastgood.json";

    private readonly string _folder;
    private readonly ISecretProtector _protector;

    public WeatherStorage(string dataFolder, ISecretProtector protector)
    {
        _folder = dataFolder ?? throw new ArgumentNullException(nameof(dataFolder));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
    }

    // Told the exception name when the stored reading cannot be read.
    public Action<string>? ReadFailed { get; init; }

    public string SettingsPath => Path.Combine(_folder, SettingsFile);

    private string LastGoodPath => Path.Combine(_folder, LastGoodFile);

    private static WeatherSettings Defaults() => new(string.Empty, "metric", 30, "auto", "short", 0, 0, string.Empty);

    // Temp file in the same folder, then move over the target.
    private void AtomicWrite(string path, byte[] bytes)
    {
        Directory.CreateDirectory(_folder);
        string tmp = Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    // Atomic save (temp + replace). Writes the key only through the protector.
    public void SaveSettings(WeatherSettings settings)
    {
        WeatherSettings s = WeatherSettings.Clamp(settings);
        string blob = s.ApiKey.Length == 0
            ? string.Empty
            : Convert.ToBase64String(_protector.Protect(Encoding.UTF8.GetBytes(s.ApiKey)));
        var dto = new SettingsDto
        {
            ApiKey = blob, KeyProtected = blob.Length > 0, RefreshMinutes = s.RefreshMinutes, Language = s.Language,
            TextMode = s.TextMode, Lat = s.Lat, Lon = s.Lon, Label = s.Label,
        };
        AtomicWrite(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(dto));
    }

    // Missing file = defaults. Corrupt file = defaults and the bad copy kept as *.bad. Undecryptable key = ApiKey empty, file kept.
    public WeatherSettings LoadSettings()
    {
        if (!File.Exists(SettingsPath)) return Defaults();
        SettingsDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(SettingsPath, Encoding.UTF8), ReadOptions);
            if (dto is null) throw new JsonException("null");
        }
        catch (JsonException)
        {
            try { File.Move(SettingsPath, SettingsPath + ".bad", overwrite: true); }
            catch (IOException) { }
            return Defaults();
        }
        string key = string.Empty;
        bool legacy = false;
        if (!string.IsNullOrEmpty(dto.ApiKey))
        {
            if (!dto.KeyProtected)
            {
                // Legacy plaintext key (no protected marker): import once, re-save encrypted.
                key = dto.ApiKey.Trim();
                legacy = true;
            }
            else
            {
                try { key = Encoding.UTF8.GetString(_protector.Unprotect(Convert.FromBase64String(dto.ApiKey))); }
                catch (Exception e) when (e is CryptographicException or FormatException) { key = string.Empty; }
            }
        }
        WeatherSettings result = WeatherSettings.Clamp(new WeatherSettings(
            key, "metric", dto.RefreshMinutes, dto.Language ?? "auto",
            string.Equals(dto.TextMode, "localized", StringComparison.Ordinal) ? "localized" : "short",
            dto.Lat, dto.Lon, dto.Label ?? string.Empty));
        if (legacy) SaveSettings(result);
        return result;
    }

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };


    // Persists the last good reading for a cache key (lat_lon|lang). No key inside.
    public void SaveLastGood(string cacheKey, WeatherReading reading, DateTimeOffset fetchedAt)
    {
        Dictionary<string, LastGoodEntry> all = ReadLastGood();
        all[cacheKey] = new LastGoodEntry { FetchedAt = fetchedAt, Reading = reading };
        AtomicWrite(LastGoodPath, JsonSerializer.SerializeToUtf8Bytes(all));
    }

    // Returns null when older than max(3 x refreshMinutes, 180 min) (S07 sec 1.6).
    public WeatherReading? LoadLastGood(string cacheKey, DateTimeOffset now, int refreshMinutes)
    {
        if (!ReadLastGood().TryGetValue(cacheKey, out LastGoodEntry? e) || e.Reading is null) return null;
        double limit = Math.Max(3.0 * refreshMinutes, 180.0);
        return (now - e.FetchedAt).TotalMinutes <= limit ? e.Reading : null;
    }

    private Dictionary<string, LastGoodEntry> ReadLastGood()
    {
        try
        {
            if (File.Exists(LastGoodPath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, LastGoodEntry>>(File.ReadAllBytes(LastGoodPath));
                if (d is not null) return d;
            }
        }
        catch (Exception e) when (e is JsonException or IOException) { ReadFailed?.Invoke(e.GetType().Name); }
        return new Dictionary<string, LastGoodEntry>(StringComparer.Ordinal);
    }

    private sealed class SettingsDto
    {
        public string? ApiKey { get; set; }
        public bool KeyProtected { get; set; }
        public int RefreshMinutes { get; set; } = 30;
        public string? Language { get; set; }
        public string? TextMode { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public string? Label { get; set; }
    }

    private sealed class LastGoodEntry
    {
        public DateTimeOffset FetchedAt { get; set; }
        public WeatherReading? Reading { get; set; }
    }
}

public sealed record CityChoice(string Label, double Lat, double Lon, string LocationId);

// City search (S07 sec 1.1 geocoding): typed name -> /geo/1.0/direct; typed "lat lon" -> /geo/1.0/reverse for the name only.
public sealed class CitySearch
{
    private static readonly Regex CoordPattern = new(
        @"^\s*(-?\d+(?:\.\d+)?)\s*[ ;_,]\s*(-?\d+(?:\.\d+)?)\s*$", RegexOptions.CultureInvariant);

    private readonly HttpMessageHandler _handler;
    private readonly string _apiKey;

    public CitySearch(HttpMessageHandler handler, string apiKey)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _apiKey = (apiKey ?? string.Empty).Trim();
    }

    public async Task<IReadOnlyList<CityChoice>> SearchAsync(string query, string uiLang, CancellationToken ct) =>
        await TrySearchAsync(query, uiLang, ct).ConfigureAwait(false) ?? Array.Empty<CityChoice>();

    // Null means the name lookup itself failed; an empty list means no match.
    public async Task<IReadOnlyList<CityChoice>?> TrySearchAsync(string query, string uiLang, CancellationToken ct)
    {
        query = (query ?? string.Empty).Trim();
        if (query.Length == 0) return Array.Empty<CityChoice>();
        string lang = LocalNamesKey(uiLang);
        string appid = "&appid=" + Uri.EscapeDataString(_apiKey);
        Match m = CoordPattern.Match(query);
        if (m.Success
            && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
            && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
            && lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180)
        {
            string ls = lat.ToString("R", CultureInfo.InvariantCulture);
            string os = lon.ToString("R", CultureInfo.InvariantCulture);
            JsonElement? rev = await GetArrayAsync(
                "https://api.openweathermap.org/geo/1.0/reverse?lat=" + ls + "&lon=" + os + "&limit=1" + appid, ct).ConfigureAwait(false);
            string label = ls + " " + os;
            if (rev is { } a && a.GetArrayLength() > 0)
            {
                string l = BuildLabel(a[0], lang);
                if (l.Length > 0) label = l;
            }
            return new[] { new CityChoice(label, lat, lon, LocationId(lat, lon)) };
        }

        JsonElement? res = await GetArrayAsync(
            "https://api.openweathermap.org/geo/1.0/direct?q=" + Uri.EscapeDataString(query) + "&limit=5" + appid, ct).ConfigureAwait(false);
        if (res is not { } arr) return null;
        var list = new List<CityChoice>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("lat", out JsonElement la) || la.ValueKind != JsonValueKind.Number
                || !item.TryGetProperty("lon", out JsonElement lo) || lo.ValueKind != JsonValueKind.Number) continue;
            double flat = la.GetDouble(), flon = lo.GetDouble();
            string label = BuildLabel(item, lang);
            if (label.Length == 0)
                label = flat.ToString("R", CultureInfo.InvariantCulture) + " " + flon.ToString("R", CultureInfo.InvariantCulture);
            seen.TryGetValue(label, out int n);
            seen[label] = ++n;
            if (n > 1) label += " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
            list.Add(new CityChoice(label, flat, flon, LocationId(flat, flon)));
        }
        return list;
    }

    private static string LocationId(double lat, double lon) =>
        lat.ToString("F4", CultureInfo.InvariantCulture) + "_" + lon.ToString("F4", CultureInfo.InvariantCulture);

    // ISO 639-1 key used in local_names (zh-* -> zh).
    private static string LocalNamesKey(string? uiLang)
    {
        string l = (uiLang ?? string.Empty).Trim().ToLowerInvariant();
        int cut = l.IndexOfAny(new[] { '-', '_' });
        return cut > 0 ? l[..cut] : l;
    }

    private async Task<JsonElement?> GetArrayAsync(string url, CancellationToken ct)
    {
        try
        {
            using var client = NetworkPolicy.CreateClient(_handler, NetworkPolicy.CurrentVersion(), updateChecksEnabled: false, disposeTransport: false);
            using HttpResponseMessage resp = await client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.Clone() : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    // Local name (UI language) else name, then state, then country; de-duplicated; commas/quotes/backslashes removed.
    // Tests require a plain space as the joiner (labels may not contain commas).
    private static string BuildLabel(JsonElement item, string lang)
    {
        string? name = null;
        if (lang.Length > 0 && item.TryGetProperty("local_names", out JsonElement ln) && ln.ValueKind == JsonValueKind.Object
            && ln.TryGetProperty(lang, out JsonElement loc) && loc.ValueKind == JsonValueKind.String)
            name = loc.GetString();
        if (string.IsNullOrWhiteSpace(name)) name = Str(item, "name");
        var parts = new List<string>();
        foreach (string? raw in new[] { name, Str(item, "state"), Str(item, "country") })
        {
            string c = Clean(raw);
            if (c.Length > 0 && !parts.Contains(c, StringComparer.OrdinalIgnoreCase)) parts.Add(c);
        }
        return string.Join(" ", parts);
    }

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Clean(string? s) =>
        s is null ? string.Empty
            : Regex.Replace(s.Replace(",", " ").Replace("\"", " ").Replace("\\", " "), @"\s+", " ").Trim();
}
