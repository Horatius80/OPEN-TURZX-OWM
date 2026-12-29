// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.Core.Fonts;

// One row of the S40 sec 2 look-alike map. UpstreamFile is the path in google/fonts.
// IsStatic = the upstream file can be installed as it is (variable fonts cannot, S40 OQ1).
public sealed record FontLookAlike(string Family, string? Substitute, string? UpstreamFile, string? GradeKey, bool IsStatic);

public static class FontLookAlikes
{
    private const string Identical = "fonts.grade.identical";
    private const string VeryGood = "fonts.grade.veryGood";
    private const string Good = "fonts.grade.good";
    private const string Weak = "fonts.grade.weak";

    private const string InterFile = "ofl/inter/Inter[opsz,wght].ttf";
    private const string ArchivoFile = "ofl/archivo/Archivo[wdth,wght].ttf";
    private const string NotoFile = "ofl/notosanssc/NotoSansSC[wght].ttf";

    private static readonly FontLookAlike Helvetica = new("Helvetica Neue", "Inter", InterFile, Good, false);
    private static readonly FontLookAlike HelveticaCondensed = new("Helvetica Neue Cn", "Archivo", ArchivoFile, Good, false);
    // Extended = the Archivo file at wdth 125.
    private static readonly FontLookAlike HelveticaExtended = new("Helvetica Neue Ex", "Archivo", ArchivoFile, Good, false);
    private static readonly FontLookAlike HelveticaOutline = new("Helvetica Neue Ou", "Inter", InterFile, Weak, false);
    private static readonly FontLookAlike HelveticaItalic =
        new("Helvetica Neue Italic", "Inter", "ofl/inter/Inter-Italic[opsz,wght].ttf", Good, false);

    private static readonly FontLookAlike Garamond =
        new("Garamond", "EB Garamond", "ofl/ebgaramond/EBGaramond[wght].ttf", VeryGood, false);
    private static readonly FontLookAlike FuturaBook = new("Futura Book", "Jost", "ofl/jost/Jost[wght].ttf", Good, false);
    private static readonly FontLookAlike FuturaCondensed =
        new("Futura Cond XBold", "League Gothic", "ofl/leaguegothic/LeagueGothic[wdth].ttf", Good, false);
    private static readonly FontLookAlike GenSen = new("GenSen", "Noto Sans SC", NotoFile, Good, false);
    private static readonly FontLookAlike SourceHan = new("Source Han", "Noto Sans SC", NotoFile, Good, false);

    // Matched by the family name alone or followed by a style suffix.
    private static readonly FontLookAlike[] Named =
    {
        new("HarmonyOS Sans", "Roboto", "ofl/roboto/Roboto[wdth,wght].ttf", Good, false),
        new("Kumbh Sans", "Kumbh Sans", "ofl/kumbhsans/KumbhSans[YOPQ,wght].ttf", Identical, false),
        new("GeForce", "Barlow Bold", "ofl/barlow/Barlow-Bold.ttf", Good, true),
        new("Bahnschrift", "Barlow SemiBold", "ofl/barlow/Barlow-SemiBold.ttf", Good, true),
        new("RACE SPACE", "Russo One", "ofl/russoone/RussoOne-Regular.ttf", Weak, true),
        new("Quantum", "Saira Stencil One", "ofl/sairastencilone/SairaStencilOne-Regular.ttf", Weak, true),
        new("Alien Encounters", null, null, null, false),
        new("Azonix", null, null, null, false),
        new("Liquid Crystal", null, null, null, false),
        new("Just Bubble", null, null, null, false),
        new("MotorBlock", null, null, null, false),
        new("PerryGothic", null, null, null, false),
        new("i_fink_u_freeky", null, null, null, false),
    };

    // Null = the family is not in the map.
    public static FontLookAlike? Find(string family)
    {
        var name = family.Trim();

        if (Suffix(name, "Helvetica Neue") is { } helvetica) return HelveticaVariant(Tokens(helvetica));
        if (Suffix(name, "Futura") is { } futura) return FuturaVariant(Tokens(futura));
        // Any family starting with these names.
        if (PrefixLength(name, "Garamond") >= 0) return Garamond;
        if (PrefixLength(name, "GenSen") >= 0) return GenSen;
        if (PrefixLength(name, "Source Han") >= 0) return SourceHan;

        return Named.FirstOrDefault(l => Suffix(name, l.Family) is not null);
    }

    private static FontLookAlike HelveticaVariant(string[] tokens)
    {
        if (Has(tokens, "Cn", "Condensed")) return HelveticaCondensed;
        if (Has(tokens, "Ex", "Extended")) return HelveticaExtended;
        if (Has(tokens, "Ou", "Outline")) return HelveticaOutline;
        return Has(tokens, "It", "Italic") ? HelveticaItalic : Helvetica;
    }

    private static FontLookAlike? FuturaVariant(string[] tokens)
    {
        if (tokens.Any(t => t.StartsWith("Cond", StringComparison.OrdinalIgnoreCase)) && Has(tokens, "XBold"))
            return FuturaCondensed;
        return Has(tokens, "Book") ? FuturaBook : null;
    }

    private static bool Has(string[] tokens, params string[] wanted) =>
        tokens.Any(t => wanted.Contains(t, StringComparer.OrdinalIgnoreCase));

    // Style words of a suffix; a leading weight number ("57Cn") is dropped.
    private static string[] Tokens(string suffix) =>
        suffix.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'))
            .ToArray();

    // Characters of family used up by vendor, ignoring case and spaces; -1 = family does not start with it.
    private static int PrefixLength(string family, string vendor)
    {
        var i = 0;
        foreach (var c in vendor)
        {
            if (c == ' ') continue;
            while (i < family.Length && family[i] == ' ') i++;
            if (i == family.Length || char.ToUpperInvariant(family[i]) != char.ToUpperInvariant(c)) return -1;
            i++;
        }

        return i;
    }

    // The style suffix after vendor ("" for an exact match); null when the vendor name is only part of a longer word.
    // A word ends at a non-letter or at a capital after a small letter ("HelveticaNeueLT").
    private static string? Suffix(string family, string vendor)
    {
        var length = PrefixLength(family, vendor);
        if (length < 0) return null;
        var wordEnds = length == family.Length
            || !char.IsLetter(family[length])
            || char.IsLower(family[length - 1]) && char.IsUpper(family[length]);
        return wordEnds ? family[length..] : null;
    }
}
