// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T1256: High Contrast replaces the palette, so it must define every Tok./S18. key.
[Collection("Views")]
public sealed class HighContrastKeysTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex Used = new(@"(?:Dynamic|Static)Resource\s+(?:ResourceKey=)?((?:Tok|S18)\.[\w.]*\w)");
    private static readonly string[] Palettes = { "Light.xaml", "Dark.xaml", "StudioHighContrast.xaml" };

    [Fact]
    public void HighContrast_DefinesEveryPaletteKey_WithTheLightType()
    {
        var app = AppDir();
        var files = Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(app, f).Split(Path.DirectorySeparatorChar).Any(p => p is "obj" or "bin"))
            .Where(f => !Palettes.Contains(Path.GetFileName(f)))
            .ToArray();
        var local = files.SelectMany(f => XDocument.Load(f).Descendants())
            .Select(e => (string?)e.Attribute(X + "Key")).OfType<string>().ToHashSet();
        var used = files.SelectMany(f => Used.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Where(k => !local.Contains(k)).ToArray();

        using var ui = new UiSession();
        var (count, bad) = ui.Invoke(() =>
        {
            var light = Load("Light.xaml");
            var hc = Load("StudioHighContrast.xaml");
            var keys = light.Keys.OfType<string>().Where(IsPaletteKey).Union(used)
                .OrderBy(k => k, StringComparer.Ordinal).ToArray();
            var wrong = new List<string>();
            foreach (var key in keys)
            {
                // A key used in XAML but absent in Light is a brush.
                var expected = light.Contains(key) ? light[key].GetType() : typeof(SolidColorBrush);
                if (!hc.Contains(key)) wrong.Add(key + " missing");
                else if (hc[key]?.GetType() != expected) wrong.Add($"{key} is {hc[key]?.GetType().Name}, not {expected.Name}");
            }

            return (keys.Length, wrong);
        });

        Assert.True(count >= 70, $"Only {count} keys found (vacuous scan).");
        Assert.True(bad.Count == 0, $"{bad.Count} of {count} keys wrong: {string.Join("; ", bad)}");
    }

    [Theory]
    [InlineData("Tok.Text.Primary", "WindowText", "Tok.Surface.Card", "Window")]
    [InlineData("S18.Br.FF000000", "WindowText", "S18.Br.BtnOffFill", "Control")]
    [InlineData("S18.Br.BtnText", "HighlightText", "S18.Br.BtnFill", "Highlight")]
    [InlineData("Tok.Accent.OnAccent", "HighlightText", "Tok.Accent", "Highlight")]
    [InlineData("S18.Br.FFFFFFFF", "Window", "S18.Br.FF1A5091", "Highlight")]
    public void HighContrast_TextAndBackground_UseContrastingSystemColors(string text, string textColor, string back, string backColor)
    {
        var doc = XDocument.Load(Path.Combine(AppDir(), "Themes", "StudioHighContrast.xaml"));
        foreach (var (key, color) in new[] { (text, textColor), (back, backColor) })
        {
            var element = doc.Root!.Elements().SingleOrDefault(e => (string?)e.Attribute(X + "Key") == key);
            Assert.True(element is not null, $"{key} missing.");
            Assert.Equal($"{{DynamicResource {{x:Static SystemColors.{color}ColorKey}}}}", (string?)element!.Attribute("Color"));
        }
    }

    // The link for a new version has its own rail colour; High Contrast uses the system link colour.
    [Theory]
    [InlineData("Dark.xaml", "#FFF2B84B")]
    [InlineData("Light.xaml", "#FFFFF3B0")]
    [InlineData("StudioHighContrast.xaml", "{DynamicResource {x:Static SystemColors.HotTrackColorKey}}")]
    public void RailUpdateColour_IsDefinedInEveryPalette(string palette, string colour)
    {
        var element = XDocument.Load(Path.Combine(AppDir(), "Themes", palette)).Root!.Elements()
            .SingleOrDefault(e => (string?)e.Attribute(X + "Key") == "Rail.Update");
        Assert.True(element is not null, $"{palette}: Rail.Update missing.");
        Assert.Equal(colour, (string?)element!.Attribute("Color"));
    }

    private static bool IsPaletteKey(string key) =>
        key.StartsWith("Tok.", StringComparison.Ordinal) || key.StartsWith("S18.", StringComparison.Ordinal);

    private static ResourceDictionary Load(string file) =>
        new() { Source = new Uri("/OpenTURZX;component/Themes/" + file, UriKind.Relative) };

    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var app = Path.Combine(dir.FullName, "src", "OpenTurzx.App");
            if (Directory.Exists(app)) return app;
        }

        throw new DirectoryNotFoundException("src/OpenTurzx.App not found above the test output folder.");
    }
}
