// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenTurzx.Core.Weather;

namespace OpenTurzx.Core.Localization;

// S10 sec 1-3, 5.

// Warning sink for missing keys (S10 sec 5 item 2) and pack load errors (sec 2, sec 6 L10).
public interface ILocalizationLog
{
    void Warn(string message);
}

public enum PackLoadErrorKind
{
    InvalidUtf8,
    BomPresent,
    InvalidJson,
    DuplicateKey,
    TagMismatch,
    Oversize,
}

public sealed record PackLoadError(string FileName, PackLoadErrorKind Kind);

public sealed class LocalizationOptions
{
    // Folder with shipped packs (`lang\`).
    public string ShippedDir { get; init; } = "";

    // Optional user data folder `lang\`; a user file of the same tag overrides key by key (sec 2).
    public string? UserDir { get; init; }

    // `auto` or a BCP-47 tag from the sec 1 table. Unknown value = auto (sec 1.1).
    public string Setting { get; init; } = "auto";

    // OS UI language list, first match wins (injected; never read from the OS here).
    public IReadOnlyList<string> OsUiLanguages { get; init; } = Array.Empty<string>();

    public ILocalizationLog? Log { get; init; }

    // S10 sec 4 item 3: honour x-pseudo / x-pseudo-200 only when true (--pseudo flag, tests).
    public bool AllowPseudo { get; init; }
}

public static class PluralRules
{
    // CLDR category ("zero", "one", "two", "few", "many", "other") for an integer count (sec 2).
    public static string Category(string tag, long count)
    {
        var n = Math.Abs(count);
        switch (tag)
        {
            case "ja":
            case "ko":
            case "zh-Hans":
            case "zh-Hant":
                return "other";
            case "fr":
                if (n == 0 || n == 1) return "one";
                return n % 1_000_000 == 0 ? "many" : "other";
            case "cs":
            case "sk":
                if (n == 1) return "one";
                return n >= 2 && n <= 4 ? "few" : "other";
            case "pl":
            {
                var mod10 = n % 10;
                var mod100 = n % 100;
                if (n == 1) return "one";
                return mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14) ? "few" : "many";
            }
            case "ua":
            case "uk":
            {
                var mod10 = n % 10;
                var mod100 = n % 100;
                if (mod10 == 1 && mod100 != 11) return "one";
                return mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14) ? "few" : "many";
            }
            default:
                return n == 1 ? "one" : "other";
        }
    }
}

public sealed class LocalizationService : ILanguagePack
{
    private const long MaxPackBytes = 256 * 1024;
    private static readonly Regex PlaceholderRx = new(@"\{\{|\}\}|\{([a-z][a-zA-Z0-9]*)\}", RegexOptions.Compiled);
    private static readonly string[] WindCodes = { "n", "ne", "e", "se", "s", "sw", "w", "nw" };
    private static readonly string[] ChineseDays = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };

    private readonly Dictionary<string, Dictionary<string, string>> _packs = new(StringComparer.Ordinal);
    private readonly List<PackLoadError> _errors = new();
    private readonly HashSet<string> _logged = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly ILocalizationLog? _log;
    private readonly DateTimeFormatInfo _dtf;

    public LocalizationService(LocalizationOptions options)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        _log = options.Log;
        LoadDir(options.ShippedDir, isUser: false);
        if (!string.IsNullOrEmpty(options.UserDir)) LoadDir(options.UserDir!, isUser: true);
        ResolvedTag = options.AllowPseudo && PseudoLocale.IsPseudoTag((options.Setting ?? "").Trim())
            ? PseudoLocale.Canonical((options.Setting ?? "").Trim())
            : Resolve(options);
        _dtf = CultureFor(PseudoLocale.IsPseudoTag(ResolvedTag) ? "en" : ResolvedTag).DateTimeFormat;
    }

    // Tag chosen by sec 1.1 (selected setting or auto match; en when no pack matches).
    public string ResolvedTag { get; }

    public IReadOnlyList<string> LoadedTags => _packs.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

    public IReadOnlyList<PackLoadError> LoadErrors => _errors;

    private static CultureInfo CultureFor(string tag)
    {
        var name = tag switch { "zh-Hans" => "zh-CN", "zh-Hant" => "zh-TW", "ua" => "uk-UA", _ => tag };
        try { return CultureInfo.GetCultureInfo(name); }
        catch (CultureNotFoundException) { return CultureInfo.GetCultureInfo("en-US"); }
    }

    private void LoadDir(string dir, bool isUser)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            var tag = Path.GetFileNameWithoutExtension(file);
            var kind = TryParse(file, tag, out var map);
            if (kind != null)
            {
                _errors.Add(new PackLoadError(name, kind.Value));
                _log?.Warn($"Language pack '{name}' skipped: {kind.Value}");
                continue;
            }
            if (isUser && _packs.TryGetValue(tag, out var existing))
            {
                foreach (var kv in map!) existing[kv.Key] = kv.Value;
            }
            else
            {
                _packs[tag] = map!;
            }
        }
    }

    private static PackLoadErrorKind? TryParse(string file, string tag, out Dictionary<string, string>? map)
    {
        map = null;
        byte[] bytes;
        try
        {
            if (new FileInfo(file).Length > MaxPackBytes) return PackLoadErrorKind.Oversize;
            bytes = File.ReadAllBytes(file);
        }
        catch (IOException) { return PackLoadErrorKind.InvalidJson; }
        catch (UnauthorizedAccessException) { return PackLoadErrorKind.InvalidJson; }
        if (bytes.Length > MaxPackBytes) return PackLoadErrorKind.Oversize;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return PackLoadErrorKind.BomPresent;
        try { _ = new UTF8Encoding(false, true).GetString(bytes); }
        catch (ArgumentException) { return PackLoadErrorKind.InvalidUtf8; }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var reader = new Utf8JsonReader(bytes);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return PackLoadErrorKind.InvalidJson;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var key = reader.GetString()!;
                if (!reader.Read()) return PackLoadErrorKind.InvalidJson;
                if (result.ContainsKey(key)) return PackLoadErrorKind.DuplicateKey;
                switch (reader.TokenType)
                {
                    case JsonTokenType.String:
                        result[key] = reader.GetString()!;
                        break;
                    case JsonTokenType.Number:
                    case JsonTokenType.True:
                    case JsonTokenType.False:
                        if (!key.StartsWith("_meta.", StringComparison.Ordinal)) return PackLoadErrorKind.InvalidJson;
                        result[key] = Encoding.UTF8.GetString(reader.ValueSpan);
                        break;
                    default:
                        return PackLoadErrorKind.InvalidJson;
                }
            }
            if (reader.TokenType != JsonTokenType.EndObject) return PackLoadErrorKind.InvalidJson;
            if (reader.Read()) return PackLoadErrorKind.InvalidJson;
        }
        catch (JsonException) { return PackLoadErrorKind.InvalidJson; }

        if (!result.TryGetValue("_meta.tag", out var metaTag) || !string.Equals(metaTag, tag, StringComparison.Ordinal))
            return PackLoadErrorKind.TagMismatch;
        map = result;
        return null;
    }

    private string Resolve(LocalizationOptions o)
    {
        var setting = (o.Setting ?? "auto").Trim();
        if (!string.Equals(setting, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var normalized = string.Equals(setting, "uk", StringComparison.OrdinalIgnoreCase) && _packs.ContainsKey("ua") ? "ua" : setting;
            var exact = _packs.Keys.FirstOrDefault(k => string.Equals(k, normalized, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
        }
        foreach (var cand in o.OsUiLanguages ?? Array.Empty<string>())
        {
            var m = MatchCandidate(cand);
            if (m != null) return m;
        }
        return "en";
    }

    private string? MatchCandidate(string cand)
    {
        if (string.IsNullOrWhiteSpace(cand)) return null;
        cand = cand.Trim().Replace('_', '-');
        var exact = _packs.Keys.FirstOrDefault(k => string.Equals(k, cand, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        var parts = cand.Split('-');
        var primary = parts[0].ToLowerInvariant();
        if (primary == "zh")
        {
            var hant = parts.Skip(1).Any(p => p.Equals("tw", StringComparison.OrdinalIgnoreCase)
                || p.Equals("hk", StringComparison.OrdinalIgnoreCase)
                || p.Equals("mo", StringComparison.OrdinalIgnoreCase)
                || p.Equals("hant", StringComparison.OrdinalIgnoreCase));
            var tag = hant ? "zh-Hant" : "zh-Hans";
            return _packs.ContainsKey(tag) ? tag : null;
        }
        if (primary == "uk" && _packs.ContainsKey("ua")) return "ua";
        return _packs.Keys.FirstOrDefault(k => string.Equals(k, primary, StringComparison.OrdinalIgnoreCase));
    }

    private bool TryGet(string tag, string key, out string value)
    {
        value = "";
        if (PseudoLocale.IsPseudoTag(tag))
        {
            if (!TryGet("en", key, out var src)) return false;
            value = PseudoLocale.Transform(tag, src);
            return true;
        }
        return _packs.TryGetValue(tag, out var p) && p.TryGetValue(key, out value!);
    }

    private void WarnOnce(string key, string tag)
    {
        lock (_gate)
        {
            if (!_logged.Add(tag + "|" + key)) return;
        }
        _log?.Warn($"Missing localization key '{key}' in language '{tag}'");
    }

    // Chain: selected pack -> en -> "[!key]".
    public string Get(string key)
    {
        if (TryGet(ResolvedTag, key, out var v)) return v;
        WarnOnce(key, ResolvedTag);
        if (ResolvedTag != "en" && TryGet("en", key, out v)) return v;
        return "[!" + key + "]";
    }

    // Plural lookup: `<key>.<category>` for the count, falls back to `<key>.other`.
    public string Get(string key, long count)
    {
        var full = key + "." + PluralRules.Category(ResolvedTag, count);
        if (TryGet(ResolvedTag, full, out var v)) return v;
        return Get(key + ".other");
    }

    // Sorted multiset of `{name}` placeholders of a value; escaped `{{` `}}` ignored.
    public IReadOnlyList<string> Placeholders(string tag, string key)
    {
        if (!TryGet(tag, key, out var v)) return Array.Empty<string>();
        return PlaceholderRx.Matches(v).Where(m => m.Groups[1].Success)
            .Select(m => m.Groups[1].Value).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    // Flat keys of a loaded pack, `_meta.*` excluded, plural suffixes kept.
    public IReadOnlyCollection<string> Keys(string tag) =>
        _packs.TryGetValue(tag, out var p)
            ? p.Keys.Where(k => !k.StartsWith("_meta.", StringComparison.Ordinal)).ToList()
            : Array.Empty<string>();

    // Culture data from CultureInfo for the resolved tag (sec 3). dayOfWeek 0..6, Sunday = 0.
    public string DayName(int dayOfWeek) => _dtf.DayNames[dayOfWeek];

    // month 1..12.
    public string MonthName(int month) => _dtf.MonthNames[month - 1];

    public string MonthName(int month, bool abbreviated) =>
        abbreviated ? _dtf.AbbreviatedMonthNames[month - 1] : _dtf.MonthNames[month - 1];

    // Sec 3 exception (a): invariant English, independent of UI language.
    public string FixedEnglishDayName(int dayOfWeek) =>
        CultureInfo.GetCultureInfo("en-US").DateTimeFormat.DayNames[dayOfWeek];

    // Sec 3 exception (b): fixed zh-Hans weekday table, independent of UI language.
    public string FixedChineseDayName(int dayOfWeek) => ChineseDays[dayOfWeek];

    // Wind code n..nw: `common.wind.<code>` with fallback to English letters `N`..`NW` (sec 3).
    public string WindName(string code)
    {
        var c = (code ?? "").Trim().ToLowerInvariant();
        var key = "common.wind." + c;
        if (TryGet(ResolvedTag, key, out var v)) return v;
        if (TryGet("en", key, out v)) return v;
        return Array.IndexOf(WindCodes, c) >= 0 ? c.ToUpperInvariant() : (code ?? "");
    }
}
