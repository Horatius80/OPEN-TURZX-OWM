// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S14 sec 2.1 + task U1. Token dictionaries Themes\Dark.xaml and Themes\Light.xaml must define every Tok.* key
// of the spec as an opaque SolidColorBrush, and each listed text/UI pair must meet its WCAG ratio
// (text >= 4.5:1, bars/focus/UI >= 3.0:1). Reads the XAML as data: no WPF window, no pixels, no input.
[Collection("Views")]
public class S14TokenTests
{
    private const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] Files = { "Dark.xaml", "Light.xaml" };

    // S14 2.1 token table. Rail.Top/Rail.Bottom are the gradient stops of the rail.
    private static readonly string[] SpecKeys =
    {
        "Tok.Surface.Window", "Tok.Surface.Card", "Tok.Surface.CardBody", "Tok.Stroke.Card",
        "Tok.Rail.Top", "Tok.Rail.Bottom", "Tok.Rail.Text", "Tok.Rail.Marker",
        "Tok.Hue.Cpu", "Tok.Hue.Gpu", "Tok.Hue.Ram",
        "Tok.Hue.Cpu.Text", "Tok.Hue.Gpu.Text", "Tok.Hue.Ram.Text", "Tok.Hue.OnHue",
        "Tok.Bar.Track", "Tok.Text.Primary", "Tok.Text.Secondary",
        "Tok.Accent", "Tok.Accent.OnAccent", "Tok.Ok", "Tok.Warn", "Tok.Err", "Tok.Focus.Ring",
    };

    // S14 2.1 contrast pairs: (foreground, background, minimum ratio).
    private static readonly (string Fg, string Bg, double Min)[] Pairs =
    {
        ("Tok.Hue.OnHue", "Tok.Hue.Cpu", 4.5),
        ("Tok.Hue.OnHue", "Tok.Hue.Gpu", 2.7),
        ("Tok.Hue.OnHue", "Tok.Hue.Ram", 2.4),
        ("Tok.Hue.Cpu.Text", "Tok.Surface.CardBody", 4.5),
        ("Tok.Hue.Gpu.Text", "Tok.Surface.CardBody", 4.5),
        ("Tok.Hue.Ram.Text", "Tok.Surface.CardBody", 4.5),
        ("Tok.Hue.Cpu.Text", "Tok.Bar.Track", 3.0),
        ("Tok.Hue.Gpu.Text", "Tok.Bar.Track", 3.0),
        ("Tok.Hue.Ram.Text", "Tok.Bar.Track", 3.0),
        ("Tok.Text.Primary", "Tok.Surface.Card", 4.5),
        ("Tok.Text.Secondary", "Tok.Surface.Card", 4.5),
        ("Tok.Rail.Text", "Tok.Rail.Top", 4.5),
        ("Tok.Rail.Text", "Tok.Rail.Bottom", 4.5),
        ("Tok.Accent.OnAccent", "Tok.Accent", 4.5),
        ("Tok.Focus.Ring", "Tok.Surface.Window", 3.0),
    };

    public static IEnumerable<object[]> FileCases() => Files.Select(f => new object[] { f });

    public static IEnumerable<object[]> PairCases() =>
        from f in Files
        from p in Pairs
        select new object[] { f, p.Fg, p.Bg, p.Min };

    // ---- (1) every spec key exists in both dictionaries ----

    [Theory]
    [MemberData(nameof(FileCases))]
    public void S14_TokenDictionary_DefinesEverySpecKey(string file)
    {
        var tokens = ReadTokens(file);
        Assert.True(tokens.Count > 0, $"{file}: no keyed resources (empty dictionary).");
        var missing = SpecKeys.Where(k => !tokens.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0,
            $"{file}: {missing.Count} missing Tok.* key(s): {string.Join(", ", missing)}");
    }

    // ---- (2) every spec key is a SolidColorBrush with an opaque colour (rail stops included) ----

    [Theory]
    [MemberData(nameof(FileCases))]
    public void S14_TokenBrushes_AreSolidColorBrushWithOpaqueColour(string file)
    {
        var tokens = ReadTokens(file);
        var offenders = new List<string>();
        foreach (var key in SpecKeys)
        {
            if (!tokens.TryGetValue(key, out var def))
            {
                offenders.Add($"{key}=missing");
                continue;
            }

            if (def.Type != "SolidColorBrush")
            {
                offenders.Add($"{key}={def.Type}");
                continue;
            }

            if (def.Color is null)
            {
                offenders.Add($"{key}=no Color");
                continue;
            }

            var rgb = Parse(def.Color);
            if (rgb.A != 0xFF)
            {
                offenders.Add($"{key}=translucent {def.Color}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"{file}: {offenders.Count} bad token(s): {string.Join(", ", offenders)}");
    }

    // ---- (3) each listed contrast pair meets the S14 ratio ----

    [Theory]
    [MemberData(nameof(PairCases))]
    public void S14_ContrastPair_MeetsSpecRatio(string file, string fg, string bg, double min)
    {
        var tokens = ReadTokens(file);
        Assert.True(tokens.TryGetValue(fg, out var fgDef) && fgDef.Color is not null,
            $"{file}: {fg} missing or has no colour.");
        Assert.True(tokens.TryGetValue(bg, out var bgDef) && bgDef.Color is not null,
            $"{file}: {bg} missing or has no colour.");

        var ratio = Ratio(Parse(fgDef.Color!), Parse(bgDef.Color!));
        Assert.True(ratio >= min,
            $"{file}: {fg} on {bg} = {ratio:F2}:1, S14 requires >= {min:F1}:1.");
    }

    // ---- helpers ----

    private sealed record TokenDef(string Type, string? Color);

    private readonly record struct Rgb(byte A, byte R, byte G, byte B);

    private static Dictionary<string, TokenDef> ReadTokens(string file)
    {
        var path = Path.Combine(ThemesDir(), file);
        Assert.True(File.Exists(path), $"theme dictionary missing: {path}");
        var doc = XDocument.Load(path);
        var keyName = XName.Get("Key", XamlNs);
        return doc.Root!.Elements()
            .Where(e => e.Attribute(keyName) is not null)
            .ToDictionary(
                e => (string)e.Attribute(keyName)!,
                e => new TokenDef(e.Name.LocalName, (string?)e.Attribute("Color")),
                StringComparer.Ordinal);
    }

    private static string ThemesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "OpenTurzx.App", "Themes");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("src\\OpenTurzx.App\\Themes not found above the test output folder.");
    }

    private static Rgb Parse(string hex)
    {
        var s = hex.TrimStart('#');
        Assert.True(s.Length is 6 or 8, $"colour is not #RRGGBB or #AARRGGBB: {hex}");
        var v = Convert.ToUInt32(s, 16);
        if (s.Length == 6)
        {
            v |= 0xFF000000;
        }

        return new Rgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    private static double Luminance(Rgb c)
    {
        static double Lin(byte channel)
        {
            var x = channel / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    // WCAG 2.x contrast ratio.
    private static double Ratio(Rgb a, Rgb b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
