// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenTurzx.App.Tests;

// T303: every confirm-dialog key used by src/ (ConfirmDestructiveAsync areas and literal dlg.confirm.* keys)
// must exist non-empty in all 10 lang packs (en, cs, de, fr, hu, ja, ko, sk, zh-Hans, zh-Hant),
// and each pack's {placeholder} set must equal en.json's for that key.
public sealed class ConfirmDialogLangKeyTests
{
    private static readonly Regex AreaCall = new(
        @"ConfirmDestructiveAsync\s*\([^,]+,\s*""([a-z]+)""", RegexOptions.Compiled);

    private static readonly Regex LiteralKey = new(
        @"""(dlg\.confirm\.[a-z]+\.(?:title|msg))""", RegexOptions.Compiled);

    [Fact]
    public void ConfirmDialogKeys_UsedInSource_ExistNonEmptyInAllPacks()
    {
        var root = FindRepoRoot();
        var keys = new SortedSet<string>(System.StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in AreaCall.Matches(text))
            {
                var area = m.Groups[1].Value;
                keys.Add($"dlg.confirm.{area}.title");
                keys.Add($"dlg.confirm.{area}.msg");
            }

            foreach (Match m in LiteralKey.Matches(text))
            {
                keys.Add(m.Groups[1].Value);
            }
        }

        Assert.True(keys.Count >= 5, $"Anti-vacuous: scan found only {keys.Count} confirm keys.");

        var enObj = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "lang", "en.json")))!.AsObject();
        var missing = new List<string>();
        var drift = new List<string>();
        foreach (var pack in new[]
        {
            "en.json", "cs.json", "de.json", "fr.json", "hu.json",
            "ja.json", "ko.json", "sk.json", "zh-Hans.json", "zh-Hant.json",
        })
        {
            var obj = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "lang", pack)))!.AsObject();
            foreach (var key in keys)
            {
                var value = obj[key]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(value))
                {
                    missing.Add($"{pack}:{key}");
                    continue;
                }

                var expected = Placeholders(enObj[key]?.GetValue<string>());
                var actual = Placeholders(value);
                if (actual != expected)
                {
                    drift.Add($"{pack}:{key} want [{expected}] got [{actual}]");
                }
            }
        }

        Assert.True(missing.Count == 0, "Missing confirm lang keys: " + string.Join(", ", missing));
        Assert.True(drift.Count == 0, "Placeholder drift vs en.json: " + string.Join(", ", drift));
    }

    // Sorted, joined {token} list so placeholder sets compare independent of order.
    private static string Placeholders(string? text) =>
        string.Join("|", Regex.Matches(text ?? string.Empty, @"\{[^{}]*\}")
            .Select(m => m.Value)
            .OrderBy(v => v, System.StringComparer.Ordinal));

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))
                && (Directory.Exists(Path.Combine(dir.FullName, "src"))
                    || File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln"))))
            {
                return dir.FullName;
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }
}
