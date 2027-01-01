// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenTurzx.App.Tests.Localization;

// The two banner texts shown after an update or a failed update must exist in every shipped language pack.
public class UpdateBannerLangTests
{
    private const string UpdatedKey = "banner.updated.msg";
    private const string FailedKey = "banner.update.failed.msg";

    private static readonly string[] Languages =
    {
        "cs", "de", "en", "fr", "hu", "it", "ja", "ko", "pl", "sk", "ua", "zh-Hans", "zh-Hant",
    };

    [Fact]
    public void Every_pack_has_both_update_banner_keys_with_text()
    {
        var lang = FindRepoLangDir();
        foreach (var code in Languages)
        {
            var pack = JsonNode.Parse(File.ReadAllText(Path.Combine(lang, code + ".json")))!.AsObject();
            foreach (var key in new[] { UpdatedKey, FailedKey })
            {
                var text = pack[key]?.GetValue<string>();
                Assert.False(string.IsNullOrWhiteSpace(text), $"{code}.json is missing {key}");
            }
        }
    }

    [Fact]
    public void Updated_text_has_version_placeholder_and_failed_text_has_none()
    {
        var lang = FindRepoLangDir();
        foreach (var code in Languages)
        {
            var pack = JsonNode.Parse(File.ReadAllText(Path.Combine(lang, code + ".json")))!.AsObject();
            var updated = pack[UpdatedKey]!.GetValue<string>();
            var failed = pack[FailedKey]!.GetValue<string>();
            Assert.Contains("{version}", updated);
            Assert.DoesNotContain("{version}", failed);
            Assert.DoesNotContain("TODO", updated);
            Assert.DoesNotContain("TODO", failed);
        }
    }

    [Fact]
    public void Non_english_packs_translate_both_keys()
    {
        var lang = FindRepoLangDir();
        var en = JsonNode.Parse(File.ReadAllText(Path.Combine(lang, "en.json")))!.AsObject();
        foreach (var code in Languages.Where(c => c != "en"))
        {
            var pack = JsonNode.Parse(File.ReadAllText(Path.Combine(lang, code + ".json")))!.AsObject();
            foreach (var key in new[] { UpdatedKey, FailedKey })
            {
                Assert.NotEqual(en[key]!.GetValue<string>(), pack[key]!.GetValue<string>());
            }
        }
    }

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }
}
