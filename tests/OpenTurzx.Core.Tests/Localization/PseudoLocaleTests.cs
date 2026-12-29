// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.Core.Tests.Localization;

// S10 sec 4 item 3: pseudo-locale transform (x-pseudo +40 %, x-pseudo-200 +100 %). Headless, temp dirs only.
public sealed class PseudoLocaleTests : IDisposable
{
    private readonly string _root;
    private readonly string _shipped;

    public PseudoLocaleTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ot-pseudo-tests", Guid.NewGuid().ToString("N"));
        _shipped = Path.Combine(_root, "lang");
        Directory.CreateDirectory(_shipped);
        File.WriteAllText(Path.Combine(_shipped, "en.json"),
            "{\n" +
            "  \"_meta.tag\": \"en\",\n" +
            "  \"_meta.name\": \"English\",\n" +
            "  \"_meta.class\": \"normal\",\n" +
            "  \"_meta.version\": 1,\n" +
            "  \"ui.save\": \"Save settings\",\n" +
            "  \"ui.confirm\": \"Are you sure?\",\n" +
            "  \"ui.more\": \"Save settings...\",\n" +
            "  \"ui.greet\": \"Hello {name}, you have {count} files.\",\n" +
            "  \"ui.access\": \"&Save settings\",\n" +
            "  \"ui.escaped\": \"Literal {{braces}} here\",\n" +
            "  \"items.one\": \"{count} item\",\n" +
            "  \"items.other\": \"{count} items\"\n" +
            "}\n",
            new System.Text.UTF8Encoding(false));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private LocalizationService Make(string setting, bool allowPseudo = true) =>
        new(new LocalizationOptions
        {
            ShippedDir = _shipped,
            Setting = setting,
            AllowPseudo = allowPseudo,
        });

    private static string Inner(string wrapped)
    {
        Assert.StartsWith("[", wrapped);
        Assert.EndsWith("]", wrapped);
        return wrapped.Substring(1, wrapped.Length - 2);
    }

    private static int TildeCount(string s) => s.Count(c => c == '~');

    // ---- Release gating (sec 4 item 3: not selectable in release) ----

    [Theory]
    [InlineData("x-pseudo")]
    [InlineData("x-pseudo-200")]
    public void Pseudo_NotHonoured_WhenAllowPseudoFalse(string tag)
    {
        var loc = Make(tag, allowPseudo: false);
        Assert.Equal("en", loc.ResolvedTag);
        Assert.Equal("Save settings", loc.Get("ui.save"));
    }

    [Theory]
    [InlineData("x-pseudo")]
    [InlineData("x-pseudo-200")]
    public void Pseudo_Honoured_WhenAllowPseudoTrue(string tag)
    {
        var loc = Make(tag);
        Assert.Equal(tag, loc.ResolvedTag);
        Assert.DoesNotContain(tag, loc.LoadedTags);
    }

    // ---- Length budget ----

    [Theory]
    [InlineData("ui.save", 13)]      // "Save settings" n=13, +40 % = +6 (ceil 5.2)
    [InlineData("ui.confirm", 13)]   // "Are you sure?" n=13, +40 % = +6 (ceil 5.2)
    [InlineData("ui.greet", 37)]     // n=37, +40 % = +15 (ceil 14.8)
    public void X_Pseudo_LengthensByForty_RoundedUp(string key, int n)
    {
        var source = Make("en").Get(key);
        Assert.Equal(n, source.Length);

        var inner = Inner(Make("x-pseudo").Get(key));
        var pad = (int)Math.Ceiling(n * 0.40);
        Assert.Equal(n + pad, inner.Length);
        Assert.Equal(pad, TildeCount(inner));
    }

    [Theory]
    [InlineData("ui.save", 13)]
    [InlineData("ui.confirm", 13)]
    [InlineData("ui.greet", 37)]
    public void X_Pseudo200_LengthensByHundred(string key, int n)
    {
        var inner = Inner(Make("x-pseudo-200").Get(key));
        Assert.Equal(2 * n, inner.Length);
        Assert.Equal(n, TildeCount(inner));
    }

    // ---- Wrap and look-alikes ----

    [Fact]
    public void X_Pseudo_WrapsValueInBrackets_AndMapsLettersToAccented()
    {
        var value = Make("x-pseudo").Get("ui.save");
        Assert.StartsWith("[", value);
        Assert.EndsWith("]", value);
        var inner = Inner(value);
        Assert.NotEqual("Save settings", inner.Replace("~", ""));
        Assert.True(inner.Any(c => c > 127), "Expected accented look-alike letters.");
    }

    // ---- Placeholders and access keys ----

    [Fact]
    public void X_Pseudo_PlaceholdersUnchanged()
    {
        var loc = Make("x-pseudo-200");
        var value = loc.Get("ui.greet");
        Assert.Contains("{name}", value);
        Assert.Contains("{count}", value);
        Assert.Equal(loc.Placeholders("en", "ui.greet"), loc.Placeholders("x-pseudo-200", "ui.greet"));
    }

    [Fact]
    public void X_Pseudo_EscapedBracesUnchanged()
    {
        var value = Make("x-pseudo").Get("ui.escaped");
        Assert.Contains("{{", value);
        Assert.Contains("}}", value);
    }

    [Fact]
    public void X_Pseudo_AccessKeyMarkerAndLetterUnchanged()
    {
        var value = Make("x-pseudo").Get("ui.access");
        var inner = Inner(value);
        Assert.Equal(1, inner.Count(c => c == '&'));
        var idx = inner.IndexOf('&');
        Assert.Equal('S', inner[idx + 1]);
    }

    // ---- Trailing punctuation ----

    [Fact]
    public void X_Pseudo_PadBeforeTrailingPunctuation_QuestionMark()
    {
        var inner = Inner(Make("x-pseudo").Get("ui.confirm"));
        Assert.EndsWith("?", inner);
        Assert.Equal('~', inner[inner.Length - 2]);
    }

    [Fact]
    public void X_Pseudo_PadBeforeTrailingPunctuation_Ellipsis()
    {
        var inner = Inner(Make("x-pseudo").Get("ui.more"));
        Assert.EndsWith("...", inner);
        var body = inner.TrimEnd('.');
        Assert.EndsWith("~", body);
    }

    // ---- Plurals ----

    [Fact]
    public void X_Pseudo_PluralsStillResolve()
    {
        var loc = Make("x-pseudo");
        var one = loc.Get("items", 1);
        var many = loc.Get("items", 5);
        Assert.StartsWith("[", one);
        Assert.StartsWith("[", many);
        Assert.Equal(loc.Placeholders("en", "items.one"), loc.Placeholders("x-pseudo", "items.one"));
        Assert.Equal(new[] { "count" }, loc.Placeholders("x-pseudo", "items.other"));
        // "{count} items" n=13 -> +6 pad; "{count} item" n=12 -> +5 pad (ceil 4.8 = 5)
        Assert.Equal(13 + 6, Inner(many).Length);
        Assert.Equal(12 + 5, Inner(one).Length);
    }

    // ---- Missing keys still bracketed ----

    [Fact]
    public void X_Pseudo_KeyAbsentFromEn_StillShowsBracketedKey()
    {
        Assert.Equal("[!ui.missing]", Make("x-pseudo").Get("ui.missing"));
    }
}
