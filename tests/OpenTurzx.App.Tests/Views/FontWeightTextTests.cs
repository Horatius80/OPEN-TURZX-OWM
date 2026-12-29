// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T1051: font weight slider texts (label, 4 step names, tooltip) in all packs.
public class FontWeightTextTests
{
    private const string Prefix = "set.general.fontweight.";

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
    [InlineData("cs", "Váha písma", "Lehké", "Normální", "Střední", "Tučné", "Váha písma není podporována pro japonštinu, korejštinu a čínštinu.")]
    [InlineData("sk", "Hrúbka písma", "Ľahké", "Normálne", "Stredné", "Tučné", "Hrúbka písma nie je podporovaná pre japončinu, kórejčinu a čínštinu.")]
    [InlineData("en", "Font weight", "Light", "Normal", "Medium", "Bold", "Font weight is not supported for Japanese, Korean and Chinese.")]
    [InlineData("de", "Schriftstärke", "Leicht", "Normal", "Mittel", "Fett", "Die Schriftstärke wird für Japanisch, Koreanisch und Chinesisch nicht unterstützt.")]
    [InlineData("fr", "Graisse du texte", "Léger", "Normal", "Moyen", "Gras", "La graisse du texte n’est pas prise en charge pour le japonais, le coréen et le chinois.")]
    [InlineData("hu", "Betűvastagság", "Vékony", "Normál", "Közepes", "Félkövér", "A betűvastagság japán, koreai és kínai nyelven nem támogatott.")]
    [InlineData("ja", "文字の太さ", "細字", "標準", "中字", "太字", "文字の太さは、日本語、韓国語、中国語には対応していません。")]
    [InlineData("ko", "글꼴 두께", "가늘게", "보통", "중간", "굵게", "글꼴 두께는 일본어, 한국어, 중국어에서 지원되지 않습니다.")]
    [InlineData("zh-Hans", "字体粗细", "细体", "常规", "中等", "粗体", "日语、韩语和中文不支持调整字体粗细。")]
    [InlineData("zh-Hant", "字體粗細", "細體", "標準", "中等", "粗體", "日文、韓文和中文不支援調整字體粗細。")]
    public void FontWeightTexts_HaveExactValues(string tag, string label, string step1, string step2, string step3, string step4, string tooltip)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(LangDir(), tag + ".json")));
        string Get(string suffix)
        {
            Assert.True(doc.RootElement.TryGetProperty(Prefix + suffix, out var value), $"{tag}: missing {Prefix}{suffix}");
            return value.GetString()!;
        }

        var steps = new[] { Get("1"), Get("2"), Get("3"), Get("4") };

        Assert.Equal(label, Get("label"));
        Assert.Equal(new[] { step1, step2, step3, step4 }, steps);
        Assert.Equal(4, steps.Distinct().Count());
        Assert.Equal(tooltip, Get("tooltip"));
    }
}
