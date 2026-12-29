// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// S15 E2/E3: Studio copy naming (base_NN) and z-band insert position.
public static class CopyPlacement
{
    private static readonly Regex Suffix = new(@"_[0-9]+$", RegexOptions.Compiled);

    // Per document: name of an unnamed element (the app knows the data and localised type names).
    private static readonly ConditionalWeakTable<EditorDocument, Func<OpenElement, string>> Resolvers = new();

    public static void RegisterNameResolver(EditorDocument document, Func<OpenElement, string> resolver)
    {
        Resolvers.Remove(document);
        Resolvers.Add(document, resolver);
    }

    // S15 E2 effective name: the title if not blank, else the resolved name. The source may be outside the document (paste).
    public static string NextName(EditorDocument document, OpenElement source) =>
        NextName(document, string.IsNullOrWhiteSpace(source.Title) && Resolvers.TryGetValue(document, out var resolver)
            ? resolver(source)
            : source.Title);

    public static string NextName(EditorDocument document, string title)
    {
        string baseName = Suffix.Replace(title, "");
        for (int n = 1; ; n++)
        {
            string candidate = $"{baseName}_{n:00}";
            if (!document.Elements.Any(e => string.Equals(e.Title, candidate, StringComparison.Ordinal)))
            {
                return candidate;
            }
        }
    }

    private static bool IsText(OpenElement e) => e.Kind is "label" or "datetime" or "weather";

    // Top of the copy's type band: text band on top; every other kind sits below the first text element.
    public static int InsertIndex(EditorDocument document, OpenElement copy)
    {
        int count = document.Elements.Count;
        if (IsText(copy))
        {
            return count;
        }
        for (int i = 0; i < count; i++)
        {
            if (IsText(document.Elements[i]))
            {
                return i;
            }
        }
        return count;
    }
}
