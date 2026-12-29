// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T029 RED (Option B, look-preserving): NewThemeDialog's error text colour moves from the literal #D13438 into a
// Studio.Error.Fg token with the SAME value in all three Studio dictionaries. Source/XML scans only, no window.
public class T029NewThemeErrorBrushTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Key = "Studio.Error.Fg";

    public static IEnumerable<object[]> StudioDictionaries() =>
        new[] { "StudioDark.xaml", "StudioLight.xaml", "StudioHighContrast.xaml" }.Select(f => new object[] { f });

    [Theory]
    [MemberData(nameof(StudioDictionaries))]
    public void T029_StudioDictionary_DefinesErrorFg_WithFormerLiteralValue(string file)
    {
        var el = KeyedElement(file, Key);
        Assert.True(el is not null, $"{file}: token {Key} is missing.");
        Assert.Equal("SolidColorBrush", el!.Name.LocalName);
        var colour = (string?)el.Attribute("Color");
        // T089: Dark uses accessible #FF99A4 (>= 4.5:1 on #202020); other themes keep the former literal.
        var expected = file == "StudioDark.xaml" ? "#FF99A4" : "#D13438";
        Assert.True(colour is not null && (colour.Equals(expected, StringComparison.OrdinalIgnoreCase)
            || colour.Equals("#FF" + expected.Substring(1), StringComparison.OrdinalIgnoreCase)),
            $"{file}: {Key} Color is '{colour}', expected {expected}.");
    }

    [Fact]
    public void T029_NewThemeDialog_Xaml_HasNoErrorColourLiteral()
    {
        var text = File.ReadAllText(Path.Combine(DialogDir(), "NewThemeDialog.xaml"));
        Assert.True(text.Contains("ErrText", StringComparison.Ordinal), "NewThemeDialog.xaml has no ErrText (vacuous scan).");
        Assert.DoesNotContain("D13438", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void T029_NewThemeDialog_CodeBehind_HasNoErrorColourLiteral()
    {
        var text = File.ReadAllText(Path.Combine(DialogDir(), "NewThemeDialog.xaml.cs"));
        Assert.True(text.Contains("class NewThemeDialog", StringComparison.Ordinal), "NewThemeDialog.xaml.cs not the expected file (vacuous scan).");
        Assert.DoesNotContain("D13438", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void T029_NewThemeDialog_ErrText_UsesErrorFgViaDynamicResource()
    {
        var text = File.ReadAllText(Path.Combine(DialogDir(), "NewThemeDialog.xaml"));
        Assert.True(text.Contains("{DynamicResource " + Key + "}", StringComparison.Ordinal),
            $"NewThemeDialog.xaml does not reference {{DynamicResource {Key}}} (StaticResource would break theme switching).");
        Assert.DoesNotContain("{StaticResource " + Key + "}", text, StringComparison.Ordinal);
    }

    private static XElement? KeyedElement(string file, string key)
    {
        var doc = XDocument.Load(Path.Combine(AppDir(), "Themes", file));
        return doc.Root!.Elements().FirstOrDefault(e => (string?)e.Attribute(X + "Key") == key);
    }

    private static string DialogDir() => Path.Combine(AppDir(), "Editor", "Dialogs");

    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var app = Path.Combine(dir.FullName, "src", "OpenTurzx.App");
            if (Directory.Exists(app) && File.Exists(Path.Combine(app, "Editor", "Dialogs", "NewThemeDialog.xaml"))) return app;
        }

        throw new FileNotFoundException("src/OpenTurzx.App not found above the test output folder.");
    }
}
