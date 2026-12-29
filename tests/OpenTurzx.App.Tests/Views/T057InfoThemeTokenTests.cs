// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T057 RED (info slice of T028): InfoView must carry no colour literal; Info.Navy, the RAM graph line and the nine
// drive-ring colours move into same-value tokens in BOTH theme dictionaries (look-preserving: values identical to
// the former literals, so dark and light render exactly as before). Source/XML scans only, no window is created.
public class T057InfoThemeTokenTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex HexLiteral = new(@"#[0-9A-Fa-f]{6,8}\b", RegexOptions.CultureInvariant);

    // (key, element local name, attribute carrying the value, former literal value)
    private static readonly (string Key, string Element, string Expected)[] Tokens =
    {
        ("Info.Navy", "SolidColorBrush", "#FF1A5091"),
        ("Info.RamGraphLine", "SolidColorBrush", "#FFB5A3D7"),
        ("Info.Ring0.From", "Color", "#FFE85C9E"),
        ("Info.Ring0.To", "Color", "#FF9A6CC8"),
        ("Info.Ring0.Text", "SolidColorBrush", "#FFA06CC8"),
        ("Info.Ring1.From", "Color", "#FFF29A5E"),
        ("Info.Ring1.To", "Color", "#FFE84F8A"),
        ("Info.Ring1.Text", "SolidColorBrush", "#FFE88A5E"),
        ("Info.Ring2.From", "Color", "#FF4FC3F0"),
        ("Info.Ring2.To", "Color", "#FFB05CC8"),
        ("Info.Ring2.Text", "SolidColorBrush", "#FF4FB8E8"),
    };

    public static IEnumerable<object[]> TokenCases() =>
        from file in new[] { "Dark.xaml", "Light.xaml" }
        from tok in Tokens
        select new object[] { file, tok.Key, tok.Element, tok.Expected };

    public static IEnumerable<object[]> Keys() => Tokens.Select(t => new object[] { t.Key });

    [Fact]
    public void T057_InfoView_Xaml_HasNoHexColourLiteral()
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), "Views", "InfoView.xaml"));
        Assert.True(text.Length > 0, "InfoView.xaml is empty (vacuous scan).");
        var hits = HexLiteral.Matches(text).Select(m => $"line {1 + text.Take(m.Index).Count(c => c == '\n')}: {m.Value}").ToList();
        Assert.True(hits.Count == 0, $"InfoView.xaml has {hits.Count} #hex literal(s): {string.Join("; ", hits)}");
    }

    [Fact]
    public void T057_InfoView_CodeBehind_HasNoColorFromRgb()
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), "Views", "InfoView.xaml.cs"));
        Assert.True(text.Contains("class InfoView", StringComparison.Ordinal), "InfoView.xaml.cs not the expected file (vacuous scan).");
        Assert.DoesNotContain("Color.FromRgb", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Color.FromArgb", text, StringComparison.Ordinal);
    }

    [Fact]
    public void T057_InfoView_Xaml_UsesTokensViaDynamicResource()
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), "Views", "InfoView.xaml"));
        foreach (var key in new[] { "Info.Navy", "Info.RamGraphLine" })
        {
            Assert.True(text.Contains("{DynamicResource " + key + "}", StringComparison.Ordinal),
                $"InfoView.xaml does not reference {{DynamicResource {key}}}.");
        }
    }

    [Fact]
    public void T057_InfoView_Xaml_NoLongerDefinesInfoNavyLocally()
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), "Views", "InfoView.xaml"));
        Assert.DoesNotContain("x:Key=\"Info.Navy\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void T057_InfoView_CodeBehind_ReferencesRingTokensViaResources()
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), "Views", "InfoView.xaml.cs"));
        Assert.True(text.Contains("FindResource", StringComparison.Ordinal) || text.Contains("SetResourceReference(TextBlock.ForegroundProperty, \"Info.Ring", StringComparison.Ordinal),
            "InfoView.xaml.cs resolves no ring token via FindResource/SetResourceReference.");
        foreach (var part in new[] { "Info.Ring", ".From", ".To", ".Text" })
        {
            Assert.True(text.Contains(part, StringComparison.Ordinal), $"InfoView.xaml.cs does not reference the ring token part '{part}'.");
        }
    }

    [Theory]
    [MemberData(nameof(TokenCases))]
    public void T057_Palette_DefinesToken_WithFormerLiteralValue(string file, string key, string element, string expected)
    {
        var el = KeyedElement(file, key);
        Assert.True(el is not null, $"{file}: token {key} is missing.");
        Assert.Equal(element, el!.Name.LocalName);
        var actual = element == "Color" ? el.Value.Trim() : (string?)el.Attribute("Color");
        Assert.Equal(expected, actual, ignoreCase: true);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void T057_Token_IsEqualInDarkAndLight(string key)
    {
        var dark = ValueOf("Dark.xaml", key);
        var light = ValueOf("Light.xaml", key);
        Assert.False(string.IsNullOrEmpty(dark) || string.IsNullOrEmpty(light), $"{key}: missing in Dark ({dark}) or Light ({light}).");
        Assert.Equal(dark, light, ignoreCase: true);
    }

    private static string? ValueOf(string file, string key)
    {
        var el = KeyedElement(file, key);
        if (el is null) return null;
        return el.Name.LocalName == "Color" ? el.Value.Trim() : (string?)el.Attribute("Color");
    }

    private static XElement? KeyedElement(string file, string key)
    {
        var doc = XDocument.Load(Path.Combine(AppDir(), "Themes", file));
        return doc.Root!.Elements().FirstOrDefault(e => (string?)e.Attribute(X + "Key") == key);
    }

    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var app = Path.Combine(dir.FullName, "src", "OpenTurzx.App");
            if (Directory.Exists(app) && File.Exists(Path.Combine(app, "Views", "InfoView.xaml"))) return app;
        }

        throw new FileNotFoundException("src/OpenTurzx.App not found above the test output folder.");
    }
}
