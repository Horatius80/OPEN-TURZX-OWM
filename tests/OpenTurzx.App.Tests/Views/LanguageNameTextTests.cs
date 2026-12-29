// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T1062: lang.name.<tag> = name of that language in every pack, exact values, all 10 x 10.
public class LanguageNameTextTests
{
    private static readonly string[] Tags = { "cs", "de", "en", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" };

    private static readonly Dictionary<string, Dictionary<string, string>> Expected = new()
    {
        ["cs"] = new() { ["cs"] = "čeština", ["de"] = "němčina", ["en"] = "angličtina", ["fr"] = "francouzština", ["hu"] = "maďarština", ["ja"] = "japonština", ["ko"] = "korejština", ["sk"] = "slovenština", ["zh-Hans"] = "zjednodušená čínština", ["zh-Hant"] = "tradiční čínština" },
        ["sk"] = new() { ["cs"] = "čeština", ["de"] = "nemčina", ["en"] = "angličtina", ["fr"] = "francúzština", ["hu"] = "maďarčina", ["ja"] = "japončina", ["ko"] = "kórejčina", ["sk"] = "slovenčina", ["zh-Hans"] = "zjednodušená čínština", ["zh-Hant"] = "tradičná čínština" },
        ["en"] = new() { ["cs"] = "Czech", ["de"] = "German", ["en"] = "English", ["fr"] = "French", ["hu"] = "Hungarian", ["ja"] = "Japanese", ["ko"] = "Korean", ["sk"] = "Slovak", ["zh-Hans"] = "Simplified Chinese", ["zh-Hant"] = "Traditional Chinese" },
        ["de"] = new() { ["cs"] = "Tschechisch", ["de"] = "Deutsch", ["en"] = "Englisch", ["fr"] = "Französisch", ["hu"] = "Ungarisch", ["ja"] = "Japanisch", ["ko"] = "Koreanisch", ["sk"] = "Slowakisch", ["zh-Hans"] = "Vereinfachtes Chinesisch", ["zh-Hant"] = "Traditionelles Chinesisch" },
        ["fr"] = new() { ["cs"] = "tchèque", ["de"] = "allemand", ["en"] = "anglais", ["fr"] = "français", ["hu"] = "hongrois", ["ja"] = "japonais", ["ko"] = "coréen", ["sk"] = "slovaque", ["zh-Hans"] = "chinois simplifié", ["zh-Hant"] = "chinois traditionnel" },
        ["hu"] = new() { ["cs"] = "cseh", ["de"] = "német", ["en"] = "angol", ["fr"] = "francia", ["hu"] = "magyar", ["ja"] = "japán", ["ko"] = "koreai", ["sk"] = "szlovák", ["zh-Hans"] = "egyszerűsített kínai", ["zh-Hant"] = "hagyományos kínai" },
        ["ja"] = new() { ["cs"] = "チェコ語", ["de"] = "ドイツ語", ["en"] = "英語", ["fr"] = "フランス語", ["hu"] = "ハンガリー語", ["ja"] = "日本語", ["ko"] = "韓国語", ["sk"] = "スロバキア語", ["zh-Hans"] = "簡体字中国語", ["zh-Hant"] = "繁体字中国語" },
        ["ko"] = new() { ["cs"] = "체코어", ["de"] = "독일어", ["en"] = "영어", ["fr"] = "프랑스어", ["hu"] = "헝가리어", ["ja"] = "일본어", ["ko"] = "한국어", ["sk"] = "슬로바키아어", ["zh-Hans"] = "중국어 간체", ["zh-Hant"] = "중국어 번체" },
        ["zh-Hans"] = new() { ["cs"] = "捷克语", ["de"] = "德语", ["en"] = "英语", ["fr"] = "法语", ["hu"] = "匈牙利语", ["ja"] = "日语", ["ko"] = "韩语", ["sk"] = "斯洛伐克语", ["zh-Hans"] = "简体中文", ["zh-Hant"] = "繁体中文" },
        ["zh-Hant"] = new() { ["cs"] = "捷克文", ["de"] = "德文", ["en"] = "英文", ["fr"] = "法文", ["hu"] = "匈牙利文", ["ja"] = "日文", ["ko"] = "韓文", ["sk"] = "斯洛伐克文", ["zh-Hans"] = "簡體中文", ["zh-Hant"] = "繁體中文" },
    };

    private static string LangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
                return Path.Combine(dir.FullName, "lang");
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void LangName_HasExactText(string packTag, string langTag, string expected)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(LangDir(), packTag + ".json")));
        Assert.True(doc.RootElement.TryGetProperty("lang.name." + langTag, out var prop),
            $"Pack '{packTag}' is missing key 'lang.name.{langTag}'.");
        Assert.Equal(expected, prop.GetString());
    }

    public static IEnumerable<object[]> Cases()
    {
        foreach (var packTag in Tags)
        foreach (var langTag in Tags)
            yield return new object[] { packTag, langTag, Expected[packTag][langTag] };
    }
}
