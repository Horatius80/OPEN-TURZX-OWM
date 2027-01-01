// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.Core.Tests.Localization;

// S10 sec 6 acceptance tests L01-L03, L08-L12. Headless: temp dirs only, no UI, no input.
public sealed class LocalizationTests : IDisposable
{
    private static readonly string[] AllTags = { "en", "cs", "sk", "hu", "it", "pl", "ua", "fr", "de", "ja", "ko", "zh-Hans", "zh-Hant" };
    private static readonly string[] PluralSuffixes = { ".zero", ".one", ".two", ".few", ".many", ".other" };

    private readonly string _root;
    private readonly string _shipped;
    private readonly string _user;
    private readonly CapturingLog _log = new();

    public LocalizationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ot-localization-tests", Guid.NewGuid().ToString("N"));
        _shipped = Path.Combine(_root, "lang");
        _user = Path.Combine(_root, "user-lang");
        Directory.CreateDirectory(_shipped);
        Directory.CreateDirectory(_user);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class CapturingLog : ILocalizationLog
    {
        public List<string> Warnings { get; } = new();

        public void Warn(string message) => Warnings.Add(message);
    }

    private LocalizationOptions Options(string setting, params string[] osLanguages) => new()
    {
        ShippedDir = _shipped,
        UserDir = _user,
        Setting = setting,
        OsUiLanguages = osLanguages,
        Log = _log,
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static void WritePack(string dir, string tag, params (string Key, string Value)[] entries)
    {
        var obj = new JsonObject
        {
            ["_meta.tag"] = tag,
            ["_meta.name"] = tag,
            ["_meta.class"] = "normal",
            ["_meta.version"] = 1,
        };
        foreach (var (key, value) in entries) obj[key] = value;
        File.WriteAllText(Path.Combine(dir, tag + ".json"), obj.ToJsonString(), new UTF8Encoding(false));
    }

    private void WriteAllTenPacks()
    {
        foreach (var tag in AllTags)
            WritePack(_shipped, tag, ("common.ok", tag + "-ok"), ("common.wind.n", "N"));
    }

    private static List<string> BaseKeys(IEnumerable<string> keys) =>
        keys.Select(k => PluralSuffixes.FirstOrDefault(s => k.EndsWith(s, StringComparison.Ordinal)) is { } suf
                ? k[..^suf.Length]
                : k)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

    // ---- L01 Key parity (sec 2, sec 6) ----

    [Fact]
    public void L01_ShippedPacks_TenPacksShip()
    {
        var dir = Path.Combine(RepoRoot(), "lang");
        var count = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").Length : 0;
        Assert.True(count >= 10,
            $"L01: expected >= 10 shipped packs in '{dir}' (S10 sec 1 set), found {count}. Packs come from Lingo.");
    }

    [Fact]
    public void L01_ShippedPacks_KeyParityWithEn()
    {
        var dir = Path.Combine(RepoRoot(), "lang");
        var svc = new LocalizationService(new LocalizationOptions
        {
            ShippedDir = dir,
            UserDir = _user,
            Setting = "en",
            Log = _log,
        });
        var enKeys = BaseKeys(svc.Keys("en"));
        Assert.NotEmpty(enKeys);
        var others = svc.LoadedTags.Where(t => t != "en").ToList();
        Assert.NotEmpty(others);
        foreach (var tag in others)
        {
            var keys = BaseKeys(svc.Keys(tag));
            Assert.True(enKeys.SequenceEqual(keys, StringComparer.Ordinal),
                $"L01 {tag}: missing [{string.Join(", ", enKeys.Except(keys))}] extra [{string.Join(", ", keys.Except(enKeys))}]");
        }
    }

    [Fact]
    public void L01_ShippedPacks_NoTodoPlaceholders()
    {
        var dir = Path.Combine(RepoRoot(), "lang");
        Assert.True(Directory.Exists(dir), $"L01: shipped lang dir '{dir}' missing.");
        var hits = new List<string>();
        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var tag = Path.GetFileNameWithoutExtension(file);
            var obj = JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8))?.AsObject();
            Assert.NotNull(obj);
            foreach (var (key, node) in obj!)
            {
                if (node is not JsonValue jv || !jv.TryGetValue<string>(out var value)) continue;
                if (value.StartsWith("TODO-", StringComparison.Ordinal)
                    || value.Contains("TODO-", StringComparison.Ordinal)
                    || value.Contains("TODO:", StringComparison.Ordinal))
                    hits.Add($"{tag}:{key}");
            }
        }
        Assert.True(hits.Count == 0,
            $"L01: {hits.Count} TODO placeholder(s) in shipped packs: [{string.Join(", ", hits)}]");
    }

    [Fact]
    public void L01_TestPacks_KeyParityWithEn()
    {
        WritePack(_shipped, "en", ("common.ok", "OK"), ("dlg.title", "Title"),
            ("x.items.one", "{count} item"), ("x.items.other", "{count} items"));
        WritePack(_shipped, "de", ("common.ok", "OK"), ("dlg.title", "Titel"),
            ("x.items.one", "{count} Element"), ("x.items.other", "{count} Elemente"));
        var svc = new LocalizationService(Options("de"));
        var enKeys = BaseKeys(svc.Keys("en"));
        Assert.NotEmpty(enKeys);
        Assert.Equal(enKeys, BaseKeys(svc.Keys("de")));
    }

    // ---- L02 Placeholder parity (sec 2, sec 6) ----

    [Fact]
    public void L02_Placeholders_EqualEnAndIgnoreEscapedBraces()
    {
        WritePack(_shipped, "en", ("dlg.msg", "Hi {name}, use {{x}} and {count}"));
        WritePack(_shipped, "de", ("dlg.msg", "Hallo {name}, nutze {{x}} und {count}"));
        var svc = new LocalizationService(Options("de"));
        var en = svc.Placeholders("en", "dlg.msg");
        Assert.Equal(new[] { "count", "name" }, en);
        Assert.Equal(en, svc.Placeholders("de", "dlg.msg"));
    }

    [Fact]
    public void L02_Placeholders_RenamedPlaceholderIsVisible()
    {
        WritePack(_shipped, "en", ("dlg.msg", "Hi {name}"));
        WritePack(_shipped, "de", ("dlg.msg", "Hallo {jmeno}"));
        var svc = new LocalizationService(Options("de"));
        Assert.Equal(new[] { "name" }, svc.Placeholders("en", "dlg.msg"));
        Assert.Equal(new[] { "jmeno" }, svc.Placeholders("de", "dlg.msg"));
    }

    // ---- L02 named placeholders in shipped packs (S10 sec 2: {identifier} only, never positional) ----

    [Fact]
    public void L02_ShippedPacks_PlaceholdersAreNamedAndMatchEn()
    {
        var dir = Path.Combine(RepoRoot(), "lang");
        Assert.True(Directory.Exists(dir), $"L02: shipped lang dir '{dir}' missing.");
        var identifier = new System.Text.RegularExpressions.Regex(@"^[A-Za-z_][A-Za-z0-9_]*$");
        var token = new System.Text.RegularExpressions.Regex(@"\{([^{}]*)\}");

        static List<string> Names(string value, System.Text.RegularExpressions.Regex re)
        {
            var stripped = value.Replace("{{", string.Empty, StringComparison.Ordinal).Replace("}}", string.Empty, StringComparison.Ordinal);
            var names = new List<string>();
            foreach (System.Text.RegularExpressions.Match m in re.Matches(stripped)) names.Add(m.Groups[1].Value);
            return names;
        }

        var packs = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var obj = JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8))?.AsObject();
            Assert.NotNull(obj);
            packs[Path.GetFileNameWithoutExtension(file)] = obj!;
        }
        Assert.True(packs.ContainsKey("en"), "L02: shipped en pack missing.");
        Assert.NotEmpty(packs["en"]);

        var problems = new List<string>();
        int checkedValues = 0;
        foreach (var (tag, pack) in packs)
        {
            foreach (var (key, node) in pack)
            {
                if (node is not JsonValue jv || !jv.TryGetValue<string>(out var value)) continue;
                checkedValues++;
                var names = Names(value, token);
                foreach (var n in names)
                    if (!identifier.IsMatch(n)) problems.Add($"{tag}:{key} uses '{{{n}}}' (positional or non-identifier)");

                if (tag == "en") continue;
                if (!packs["en"].TryGetPropertyValue(key, out var enNode) || enNode is not JsonValue ev || !ev.TryGetValue<string>(out var enValue))
                    continue;
                var enSet = Names(enValue, token).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
                var packSet = names.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
                if (!enSet.SequenceEqual(packSet, StringComparer.Ordinal))
                    problems.Add($"{tag}:{key} placeholders [{string.Join(", ", packSet)}] differ from en [{string.Join(", ", enSet)}]");
            }
        }
        Assert.True(checkedValues > 0, "L02: no shipped string values were checked.");
        Assert.True(problems.Count == 0,
            $"L02: {problems.Count} placeholder problem(s) in shipped packs: [{string.Join("; ", problems)}]");
    }

    // ---- L03 Plural coverage (sec 2, sec 6) ----

    [Fact]
    public void L03_PluralCategories_SamplesResolvePerLanguage()
    {
        var samples = new[] { 0, 1, 2, 5, 11, 21, 100 };
        var en = new[] { "other", "one", "other", "other", "other", "other", "other" };
        var fr = new[] { "one", "one", "other", "other", "other", "other", "other" };
        var cs = new[] { "other", "one", "few", "other", "other", "other", "other" };
        var other = new[] { "other", "other", "other", "other", "other", "other", "other" };
        var expected = new Dictionary<string, string[]>
        {
            ["en"] = en,
            ["de"] = en,
            ["hu"] = en,
            ["it"] = en,
            ["fr"] = fr,
            ["cs"] = cs,
            ["sk"] = cs,
            ["pl"] = new[] { "many", "one", "few", "many", "many", "many", "many" },
            ["ua"] = new[] { "many", "one", "few", "many", "many", "one", "many" },
            ["ja"] = other,
            ["ko"] = other,
            ["zh-Hans"] = other,
            ["zh-Hant"] = other,
        };
        Assert.Equal(AllTags.Length, expected.Count);
        var mismatches = new List<string>();
        foreach (var (tag, cats) in expected)
            for (var i = 0; i < samples.Length; i++)
            {
                var actual = PluralRules.Category(tag, samples[i]);
                if (actual != cats[i]) mismatches.Add($"{tag} {samples[i]}: want {cats[i]} got {actual}");
            }
        Assert.True(mismatches.Count == 0, "L03: " + string.Join("; ", mismatches));
    }

    [Fact]
    public void L03_Packs_ProvideRequiredCategoriesAndResolveCount()
    {
        WritePack(_shipped, "en", ("x.items.one", "{count} item"), ("x.items.other", "{count} items"));
        WritePack(_shipped, "cs", ("x.items.one", "ONE"), ("x.items.few", "FEW"),
            ("x.items.many", "MANY"), ("x.items.other", "OTHER"));
        var svc = new LocalizationService(Options("cs"));
        var csKeys = svc.Keys("cs");
        Assert.Contains("x.items.one", csKeys);
        Assert.Contains("x.items.few", csKeys);
        Assert.Contains("x.items.many", csKeys);
        Assert.Contains("x.items.other", csKeys);
        Assert.Equal("ONE", svc.Get("x.items", 1));
        Assert.Equal("FEW", svc.Get("x.items", 2));
        Assert.Equal("OTHER", svc.Get("x.items", 5));
    }

    // ---- L08 Auto selection (sec 1.1, sec 6) ----

    [Theory]
    [InlineData("de-AT", "de")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh", "zh-Hans")]
    [InlineData("pt-BR", "en")]
    [InlineData("fr-CA", "fr")]
    [InlineData("ko-KR", "ko")]
    [InlineData("ja-JP", "ja")]
    [InlineData("sk", "sk")]
    public void L08_Auto_ResolvesOsUiLanguage(string osTag, string expected)
    {
        WriteAllTenPacks();
        var svc = new LocalizationService(Options("auto", osTag));
        Assert.Equal(expected, svc.ResolvedTag);
    }

    [Fact]
    public void L08_Auto_FirstSupportedOsCandidateWins()
    {
        WriteAllTenPacks();
        var svc = new LocalizationService(Options("auto", "xx", "cs"));
        Assert.Equal("cs", svc.ResolvedTag);
    }

    [Fact]
    public void L08_ExplicitSetting_OverridesOs_UnknownSettingIsAuto()
    {
        WriteAllTenPacks();
        Assert.Equal("fr", new LocalizationService(Options("fr", "de-DE")).ResolvedTag);
        Assert.Equal("de", new LocalizationService(Options("klingon", "de-DE")).ResolvedTag);
    }

    // ---- L09 Fallback and log once (sec 1.1, sec 5 item 2, sec 6) ----

    [Fact]
    public void L09_MissingKeyInSelectedPack_FallsBackToEn()
    {
        WritePack(_shipped, "en", ("common.ok", "OK"), ("dlg.title", "Title"));
        WritePack(_shipped, "de", ("dlg.title", "Titel"));
        var svc = new LocalizationService(Options("de"));
        Assert.Equal("OK", svc.Get("common.ok"));
        Assert.Equal("Titel", svc.Get("dlg.title"));
    }

    [Fact]
    public void L09_MissingKey_LoggedOnceAcrossRepeatedLookups()
    {
        WritePack(_shipped, "en", ("common.ok", "OK"), ("dlg.title", "Title"));
        WritePack(_shipped, "de", ("dlg.title", "Titel"));
        var svc = new LocalizationService(Options("de"));
        for (var i = 0; i < 100; i++)
            Assert.Equal("OK", svc.Get("common.ok"));
        Assert.Single(_log.Warnings);
        Assert.Contains("common.ok", _log.Warnings[0]);
    }

    [Fact]
    public void L09_KeyAbsentFromEn_ShowsBracketedKey()
    {
        WritePack(_shipped, "en", ("common.ok", "OK"));
        WritePack(_shipped, "de", ("common.ok", "OK"));
        var svc = new LocalizationService(Options("de"));
        Assert.Equal("[!no.such.key]", svc.Get("no.such.key"));
    }

    // ---- L10 Pack load errors (sec 2, sec 6) ----

    private static byte[] BrokenBytes(PackLoadErrorKind kind) => kind switch
    {
        PackLoadErrorKind.InvalidJson => Encoding.UTF8.GetBytes("{\"_meta.tag\":\"cs\","),
        PackLoadErrorKind.BomPresent => new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes("{\"_meta.tag\":\"cs\",\"common.ok\":\"CS\"}")).ToArray(),
        PackLoadErrorKind.InvalidUtf8 => Encoding.UTF8.GetBytes("{\"_meta.tag\":\"cs\",\"common.ok\":\"")
            .Concat(new byte[] { 0xC3, 0x28 })
            .Concat(Encoding.UTF8.GetBytes("\"}")).ToArray(),
        PackLoadErrorKind.DuplicateKey => Encoding.UTF8.GetBytes("{\"_meta.tag\":\"cs\",\"common.ok\":\"A\",\"common.ok\":\"B\"}"),
        PackLoadErrorKind.TagMismatch => Encoding.UTF8.GetBytes("{\"_meta.tag\":\"de\",\"common.ok\":\"CS\"}"),
        PackLoadErrorKind.Oversize => Encoding.UTF8.GetBytes("{\"_meta.tag\":\"cs\",\"common.ok\":\""
            + new string('a', 256 * 1024 + 16) + "\"}"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [InlineData(PackLoadErrorKind.InvalidJson)]
    [InlineData(PackLoadErrorKind.BomPresent)]
    [InlineData(PackLoadErrorKind.InvalidUtf8)]
    [InlineData(PackLoadErrorKind.DuplicateKey)]
    [InlineData(PackLoadErrorKind.TagMismatch)]
    [InlineData(PackLoadErrorKind.Oversize)]
    public void L10_BrokenPack_IsSkipped_EnUsed_OneLogLine(PackLoadErrorKind kind)
    {
        WritePack(_shipped, "en", ("common.ok", "EN-OK"));
        File.WriteAllBytes(Path.Combine(_shipped, "cs.json"), BrokenBytes(kind));
        var svc = new LocalizationService(Options("cs"));
        Assert.Single(svc.LoadErrors);
        Assert.Equal(kind, svc.LoadErrors[0].Kind);
        Assert.DoesNotContain("cs", svc.LoadedTags);
        Assert.Equal("EN-OK", svc.Get("common.ok"));
        Assert.Single(_log.Warnings);
    }

    // ---- L11 Culture data (sec 3, sec 6) ----

    [Theory]
    [InlineData("en", "en-US")]
    [InlineData("cs", "cs-CZ")]
    [InlineData("sk", "sk-SK")]
    [InlineData("hu", "hu-HU")]
    [InlineData("fr", "fr-FR")]
    [InlineData("de", "de-DE")]
    [InlineData("ja", "ja-JP")]
    [InlineData("ko", "ko-KR")]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("zh-Hant", "zh-TW")]
    public void L11_WeekdayAndMonthNames_MatchCultureInfo(string tag, string culture)
    {
        WriteAllTenPacks();
        var svc = new LocalizationService(Options(tag));
        var dtf = new CultureInfo(culture).DateTimeFormat;
        for (var d = 0; d < 7; d++)
            Assert.Equal(dtf.DayNames[d], svc.DayName(d));
        for (var m = 1; m <= 12; m++)
        {
            Assert.Equal(dtf.MonthNames[m - 1], svc.MonthName(m));
            Assert.Equal(dtf.AbbreviatedMonthNames[m - 1], svc.MonthName(m, abbreviated: true));
        }
    }

    [Fact]
    public void L11_FixedEnglishAndChineseWeekdays_IndependentOfUiLanguage()
    {
        WriteAllTenPacks();
        var cs = new LocalizationService(Options("cs"));
        var ja = new LocalizationService(Options("ja"));
        Assert.Equal("Monday", cs.FixedEnglishDayName(1));
        Assert.Equal("Monday", ja.FixedEnglishDayName(1));
        var csZh = cs.FixedChineseDayName(1);
        Assert.False(string.IsNullOrEmpty(csZh));
        Assert.Equal(csZh, ja.FixedChineseDayName(1));
    }

    [Fact]
    public void L11_WindNames_FromPackKeys_FallBackToLetters()
    {
        WritePack(_shipped, "en", ("common.wind.n", "N"), ("common.wind.s", "S"));
        WritePack(_shipped, "cs", ("common.wind.n", "SEVER"));
        var svc = new LocalizationService(Options("cs"));
        Assert.Equal("SEVER", svc.WindName("n"));
        Assert.Equal("S", svc.WindName("s"));
        Assert.Equal("NE", svc.WindName("ne"));
    }

    // ---- L12 User override (sec 2, sec 6) ----

    [Fact]
    public void L12_UserPack_OverridesOnlyTheKeyItContains()
    {
        WritePack(_shipped, "en", ("common.ok", "OK"));
        WritePack(_shipped, "cs", ("common.ok", "OK-CS"), ("common.cancel", "CANCEL-CS"));
        WritePack(_user, "cs", ("common.ok", "USER-OK"));
        var svc = new LocalizationService(Options("cs"));
        Assert.Equal("USER-OK", svc.Get("common.ok"));
        Assert.Equal("CANCEL-CS", svc.Get("common.cancel"));
        Assert.Empty(svc.LoadErrors);
    }

    // ---- L13 Add-menu item names (T1270) ----
    // EditorWindow.xaml.cs CtxItem derives langKey = "edt.tb." + <menu> + "." + <name>.ToLowerInvariant()
    // for every "Add.*" context command registered in EditorViewModel; missing key -> "[!key]" shown to the user.

    [Fact]
    public void L13_AddMenuItems_HaveTranslatedNamesInEveryPack()
    {
        var dir = Path.Combine(RepoRoot(), "lang");
        var svc = new LocalizationService(new LocalizationOptions
        {
            ShippedDir = dir,
            UserDir = _user,
            Setting = "en",
            Log = _log,
        });
        var keys = new[] { "edt.tb.add.moonphase", "edt.tb.add.weatherforecastrow", "edt.tb.add.weatherforecastcol" };
        var tags = new[] { "en" }.Concat(svc.LoadedTags.Where(t => t != "en"));
        foreach (var tag in tags)
        {
            var packKeys = svc.Keys(tag);
            foreach (var key in keys)
            {
                // Keys(tag) membership first: Get() falls back to en silently and would mask a missing key.
                Assert.True(packKeys.Contains(key), $"L13 {tag}: key '{key}' missing from shipped pack.");
                // Per-tag lookup: the single-instance service resolves one tag, so read the raw pack value.
                var value = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, tag + ".json"), Encoding.UTF8))![key]?.GetValue<string>();
                Assert.False(string.IsNullOrWhiteSpace(value), $"L13 {tag}: '{key}' has empty value.");
                Assert.False(value!.StartsWith("[!", StringComparison.Ordinal), $"L13 {tag}: '{key}' unresolved ('{value}').");
                Assert.NotEqual(key, value);
            }
        }
    }
}
