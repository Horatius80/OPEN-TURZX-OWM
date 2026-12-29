// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T028 RED (rail slice): RailView must carry no colour literal; the white-alpha overlay values move into
// same-value brush tokens in BOTH theme dictionaries (look-preserving: values identical to the former literals).
// Source/XML scans only, no window is created.
public class T028RailThemeTokenTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex HexLiteral = new(@"#[0-9A-Fa-f]{6,8}\b", RegexOptions.CultureInvariant);

    public static IEnumerable<object[]> OverlayTokens() =>
        from file in new[] { "Dark.xaml", "Light.xaml" }
        from tok in new[]
        {
            ("Rail.Overlay.Low", "#1AFFFFFF"),
            ("Rail.Overlay.Mid", "#33FFFFFF"),
            ("Rail.Overlay.High", "#4DFFFFFF"),
        }
        select new object[] { file, tok.Item1, tok.Item2 };

    [Fact]
    public void T028_RailView_Xaml_HasNoHexColourLiteral()
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), "Views", "RailView.xaml"));
        Assert.True(text.Length > 0, "RailView.xaml is empty (vacuous scan).");
        var hits = HexLiteral.Matches(text).Select(m => $"line {1 + text.Take(m.Index).Count(c => c == '\n')}: {m.Value}").ToList();
        Assert.True(hits.Count == 0, $"RailView.xaml has {hits.Count} #hex literal(s): {string.Join("; ", hits)}");
    }

    [Fact]
    public void T028_RailView_CodeBehind_HasNoColorFromRgb()
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), "Views", "RailView.xaml.cs"));
        Assert.True(text.Contains("class RailView", StringComparison.Ordinal), "RailView.xaml.cs not the expected file (vacuous scan).");
        Assert.DoesNotContain("Color.FromRgb", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Color.FromArgb", text, StringComparison.Ordinal);
    }

    [Fact]
    public void T028_RailView_Xaml_UsesOverlayTokensViaDynamicResource()
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), "Views", "RailView.xaml"));
        foreach (var key in new[] { "Rail.Overlay.Low", "Rail.Overlay.Mid", "Rail.Overlay.High" })
        {
            Assert.True(text.Contains("{DynamicResource " + key + "}", StringComparison.Ordinal),
                $"RailView.xaml does not reference {{DynamicResource {key}}}.");
        }
    }

    [Theory]
    [MemberData(nameof(OverlayTokens))]
    public void T028_Palette_DefinesOverlayBrush_WithFormerLiteralValue(string file, string key, string expected)
    {
        var el = KeyedElement(file, key);
        Assert.True(el is not null, $"{file}: token {key} is missing.");
        Assert.Equal("SolidColorBrush", el!.Name.LocalName);
        Assert.Equal(expected, (string?)el.Attribute("Color"), ignoreCase: true);
    }

    [Fact]
    public void T028_OverlayTokens_AreEqualInDarkAndLight()
    {
        foreach (var key in new[] { "Rail.Overlay.Low", "Rail.Overlay.Mid", "Rail.Overlay.High" })
        {
            var dark = (string?)KeyedElement("Dark.xaml", key)?.Attribute("Color");
            var light = (string?)KeyedElement("Light.xaml", key)?.Attribute("Color");
            Assert.False(string.IsNullOrEmpty(dark) || string.IsNullOrEmpty(light), $"{key}: missing in Dark ({dark}) or Light ({light}).");
            Assert.Equal(dark, light, ignoreCase: true);
        }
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
            if (Directory.Exists(app) && File.Exists(Path.Combine(app, "Views", "RailView.xaml"))) return app;
        }

        throw new FileNotFoundException("src/OpenTurzx.App not found above the test output folder.");
    }
}
