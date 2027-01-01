// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 A22 text rules RED: static source scan only (no window). Markup literals, key existence, English length budgets.
public class TextRulesTests
{
    private static readonly Regex MarkupLiteral = new(
        @"\b(Content|Text|Header|ToolTip|Title|AutomationProperties\.(?:Name|HelpText))=\x22([^\x22]*)\x22",
        RegexOptions.Compiled);

    // Lang-key lookup call sites only. Dotted literals elsewhere (settings keys, file names) are out of scope.
    private static readonly Regex LocCallLiteral = new(
        @"\b(?:_?loc\.Get|T)\(\s*\x22([^\x22]+)\x22",
        RegexOptions.Compiled);

    private static readonly Regex ShellIndexerLiteral = new(
        @"\b[sS]hell\[\s*\x22([^\x22]+)\x22\s*\]",
        RegexOptions.Compiled);

    private static readonly Regex XamlBindingKey = new(
        @"\{Binding\s+\[([^\]]+)\]",
        RegexOptions.Compiled);

    // Not translated: the full product name (About) and the "<n> FPS" value.
    private const string ProductName = "Open TURZX OWM";
    private static readonly Regex FpsValue = new(@"^\d+ FPS$", RegexOptions.Compiled);

    [Fact]
    public void A22a_AppMarkup_HasNoHardcodedUserVisibleLiterals()
    {
        var files = AppSourceFiles("*.xaml").ToList();
        Assert.NotEmpty(files);

        var offenders = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (Match m in MarkupLiteral.Matches(text))
            {
                var value = WebUtility.HtmlDecode(m.Groups[2].Value).Trim();
                if (value.Length == 0 || value.StartsWith('{'))
                {
                    continue;
                }
                if (value.All(IsPunctuationOrDigit) || value is "OWM" or ProductName || FpsValue.IsMatch(value))
                {
                    continue;
                }

                var brand = value.Contains("TURZX", StringComparison.OrdinalIgnoreCase) ? " [brand: bind app.title]" : string.Empty;
                offenders.Add($"{RelPath(file)}:{LineOf(text, m.Index)} {m.Groups[1].Value}=\"{value}\"{brand}");
            }
        }

        Assert.True(offenders.Count == 0,
            "A22a hardcoded literals in markup (must be lang keys):\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void A22b_EveryKeyReferencedByApp_ExistsInEnglishTable()
    {
        var english = LoadEnglish();
        Assert.NotEmpty(english);

        var referenced = new SortedDictionary<string, string>(StringComparer.Ordinal); // key -> first file
        var usage = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in AppSourceFiles("*.cs").Concat(AppSourceFiles("*.xaml")))
        {
            var text = File.ReadAllText(file);
            var patterns = file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                ? new[] { XamlBindingKey }
                : new[] { LocCallLiteral, ShellIndexerLiteral };
            foreach (var pattern in patterns)
            {
                foreach (Match m in pattern.Matches(text))
                {
                    var key = m.Groups[1].Value;
                    if (key.EndsWith('.')) continue;
                    referenced.TryAdd(key, RelPath(file));
                    usage[key] = usage.TryGetValue(key, out var n) ? n + 1 : 1;
                }
            }
        }

        // Anti-vacuity: detection must still see real call sites and a known key used by the app.
        var totalSites = usage.Values.Sum();
        Assert.True(totalSites >= 20, $"A22b found only {totalSites} localization call sites in src/OpenTurzx.App (expected >= 20).");
        Assert.True(usage.TryGetValue("dlg.btn.ok", out var okUses) && okUses > 0,
            "A22b detection found no usage of known key 'dlg.btn.ok' (DialogWindows.cs loc.Get).");
        Assert.NotEmpty(referenced);

        var missing = referenced
            .Where(kv => !english.ContainsKey(kv.Key))
            .Select(kv => $"{kv.Value}: {kv.Key}")
            .ToList();
        Assert.True(missing.Count == 0,
            "A22b keys used by src/OpenTurzx.App but missing from lang/en.json:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void A22c_EnglishButtonAndLabelLengths_WithinBudget()
    {
        var english = LoadEnglish();

        var checkedKeys = 0;
        var over = new List<string>();
        foreach (var (key, value) in english)
        {
            int budget;
            if (key.EndsWith(".btn", StringComparison.Ordinal))
            {
                budget = 20;
            }
            else if (key.EndsWith(".label", StringComparison.Ordinal))
            {
                budget = 40;
            }
            else
            {
                continue;
            }

            checkedKeys++;
            if (value.Length > budget)
            {
                over.Add($"{key} = {value.Length} chars > {budget}: '{value}'");
            }
        }

        Assert.True(checkedKeys > 0, "A22c found no .btn/.label keys in lang/en.json to check.");
        Assert.True(over.Count == 0, "A22c English length budget exceeded (spec sec 10):\n" + string.Join("\n", over));
    }

    private static bool IsPunctuationOrDigit(char c) =>
        char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.PrivateUse || char.IsPunctuation(c) || char.IsSymbol(c) || char.IsDigit(c) || char.IsWhiteSpace(c);

    internal static Dictionary<string, string> LoadEnglish()
    {
        var path = Path.Combine(RepoRoot(), "lang", "en.json");
        Assert.True(File.Exists(path), $"lang/en.json missing at '{path}'.");

        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in root)
        {
            if (kv.Key.StartsWith("_meta", StringComparison.Ordinal))
            {
                continue;
            }
            result[kv.Key] = kv.Value?.ToString() ?? string.Empty;
        }
        return result;
    }

    private static IEnumerable<string> AppSourceFiles(string pattern)
    {
        var src = Path.Combine(RepoRoot(), "src", "OpenTurzx.App");
        return Directory.EnumerateFiles(src, pattern, SearchOption.AllDirectories)
            .Where(f => !IsBuildOutput(f));
    }

    private static bool IsBuildOutput(string file)
    {
        var normalized = file.Replace('\\', '/');
        return normalized.Contains("/obj/", StringComparison.Ordinal) || normalized.Contains("/bin/", StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string RelPath(string file) =>
        Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');

    private static int LineOf(string text, int index) =>
        1 + text.Take(index).Count(c => c == '\n');
}
