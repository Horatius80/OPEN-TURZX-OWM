// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenTurzx.Core.Shell;

// The changelog file is plain text with one section per language, each opened by a line "<!-- lang:CODE -->".
public static class UpdateChangelog
{
    public const int MaxBytes = 256 * 1024;

    private const string MarkerStart = "<!-- lang:";
    private const string MarkerEnd = "-->";

    public static IReadOnlyList<string> SectionOrder { get; } =
        new[] { "en", "cs", "sk", "hu", "zh-Hans", "zh-Hant", "fr", "de", "ja", "ko", "it", "pl", "ua" };

    // Returns the section of the given language, else the English one, else null.
    public static string? Select(string text, string language)
    {
        // A byte order mark would otherwise hide a marker on the first line.
        string[] lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        return Section(lines, language) ?? Section(lines, "en");
    }

    // The first marker of a language counts. A section without any text is treated as missing.
    private static string? Section(string[] lines, string language)
    {
        int marker = Array.FindIndex(lines, l => string.Equals(MarkerCode(l), language, StringComparison.OrdinalIgnoreCase));
        if (marker < 0) return null;
        string body = string.Join('\n', lines.Skip(marker + 1).TakeWhile(l => MarkerCode(l) is null)).Trim();
        return body.Length == 0 ? null : body;
    }

    private static string? MarkerCode(string line)
    {
        string trimmed = line.Trim();
        return trimmed.StartsWith(MarkerStart, StringComparison.Ordinal) && trimmed.EndsWith(MarkerEnd, StringComparison.Ordinal)
            ? trimmed[MarkerStart.Length..^MarkerEnd.Length].Trim()
            : null;
    }
}
