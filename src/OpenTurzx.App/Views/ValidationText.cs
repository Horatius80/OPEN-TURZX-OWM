// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Text.RegularExpressions;

namespace OpenTurzx.App.Views;

// T1091: UI-side map of (code, English Core message) to a lang key; Core codes and messages stay untouched.
internal static class ValidationText
{
    // First match on code and pattern wins (specific before generic). Named groups are the template placeholders.
    private static readonly (string Code, Regex Pattern, string Key)[] Catalog =
    {
        Entry("E-ZIP", "zip archive could not be read: (?<error>.*)", "zip.read"),
        Entry("E-ZIP", "not a valid zip: (?<error>.*)", "zip.invalid"),
        Entry("E-ZIP", @"cannot read theme\.json: (?<error>.*)", "zip.themejson"),
        Entry("E-ZIP", "cannot read entry: (?<error>.*)", "zip.entry"),
        Entry("E-PATH", "unsafe zip entry name", "path.entry"),
        Entry("E-PATH", "duplicate zip entry name", "path.duplicate"),
        Entry("E-PATH", "unsafe asset reference", "path.asset"),
        Entry("E-ASSET", "asset entry missing: (?<path>.*)", "asset.missing"),
        Entry("E-JSON", @"theme\.json could not be processed: (?<error>.*)", "json.process"),
        Entry("E-JSON", @"theme\.json is not valid JSON: (?<error>.*)", "json.invalid"),
        Entry("E-ROOT", @"theme\.json root must be an object", "root"),
        Entry("E-NOJSON", @"(?<name>\S+) missing", "missing"),
        Entry("E-VERSION", @"(?<name>\S+) missing", "missing"),
        Entry("E-REQUIRED", @"(?<name>\S+) missing", "missing"),
        Entry("E-VERSION", "schemaVersion malformed", "version.malformed"),
        Entry("E-VERSION", @"unsupported schema major (?<major>\d+)", "version.major"),
        Entry("W-VERSION", "higher minor version (?<version>.*)", "version.minor"),
        Entry("E-RANGE", "number out of range for '(?<name>.*)'", "range.number"),
        Entry("E-RANGE", @"(?<name>\S+) out of range (?<min>\S+?)\.\.(?<max>\S+)", "range"),
        Entry("E-TYPE", "wrong type for '(?<name>.*)'", "type"),
        Entry("E-TYPE", @"element (?<index>\d+) is not an object", "element.notobject"),
        Entry("E-REQUIRED", @"element (?<index>\d+): (?<name>\S+) missing", "element.missing"),
        Entry("E-COUNT", "more than 512 elements", "count"),
        Entry("E-COLOR", "bad colour syntax: (?<color>.*)", "color"),
        Entry("E-DUPID", "duplicate id '(?<id>.*)'", "dupid"),
        Entry("W-VIDEO", "more than one active video element; first one wins", "video"),
        Entry("W-KIND", @"element (?<index>\d+): unknown kind '(?<kind>.*)'", "element.kind"),
        Entry("W-BINDING", @"element (?<index>\d+): binding\.key missing, element skipped", "element.nokey"),
        Entry("W-BINDING", @"element (?<index>\d+): binding missing, element skipped", "element.nobinding"),
        Entry("E-STRLEN", @"element (?<index>\d+): binding\.key longer than 64", "element.keylong"),
        Entry("E-SCHEMA", @"element (?<index>\d+): binding\.key must not contain '\|'", "element.keypipe"),
        Entry("E-LIMIT", @"theme\.json larger than 4 MB", "limit.themejson"),
        Entry("E-LIMIT", @"more than (?<max>\d+) zip entries", "limit.entries"),
        Entry("E-LIMIT", "entry larger than 256 MB", "limit.entry"),
        Entry("E-LIMIT", "compression ratio above 200:1", "limit.ratio"),
        Entry("E-LIMIT", "total uncompressed size above 512 MB", "limit.total"),
        Entry("E-LIMIT", "entry exceeds its declared or allowed size", "limit.exceeds"),
        Entry("E-LIMIT", "header scan exceeds limit", "limit.header"),
        Entry("E-LIMIT", @"unsupported image format \(only PNG/JPEG\)", "limit.format"),
        Entry("E-LIMIT", "truncated or malformed PNG header", "limit.png"),
        Entry("E-LIMIT", "truncated or malformed JPEG", "limit.jpeg"),
        Entry("E-LIMIT", @"image (?<w>-?\d+)x(?<h>-?\d+) is empty or exceeds 8192x8192 / 64 MP", "limit.imagesize"),
    };

    public static string Translate(string code, string message, Func<string, string?> translate)
    {
        foreach (var (entryCode, pattern, key) in Catalog)
        {
            if (entryCode != code || pattern.Match(message) is not { Success: true } match) continue;
            if (translate(key) is not { } template) return message;
            // One pass: inserted values are never re-expanded.
            return Regex.Replace(template, @"\{(\w+)\}", p => match.Groups[p.Groups[1].Value] is { Success: true } g ? g.Value : p.Value);
        }

        return message;
    }

    private static (string, Regex, string) Entry(string code, string pattern, string key) =>
        (code, new Regex("^" + pattern + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant), key);
}
