// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Fonts;

// UI must look the same without Segoe fonts: no literal Segoe font family in App sources except the
// bundled fonts.
public class NoSystemFontLiteralTests
{
    private static string AppSrc()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "OpenTurzx.App");
    }

    // T65: editor icons use the old Theme Studio system icon fonts; only this icon-font key definition is exempt.
    private static bool IsExemptIconFontKey(string line) =>
        line.Contains("x:Key=\"Font.SystemIcons\"")
        || (line.Contains("x:Key=\"Studio.IconFont\"")
            && line.Contains("Segoe Fluent Icons, Segoe MDL2 Assets")
            && !line.Contains("Segoe UI", StringComparison.OrdinalIgnoreCase));

    // T64: editor-scope body font = old Theme Studio UiFont chain; only this exact key definition in StudioStyles.xaml is exempt.
    // T651 (ee8c37aa) inserted the bundled Noto Sans CJK SC after Segoe UI.
    private const string UiFontChain = "pack://application:,,,/OpenTURZX;component/Assets/Fonts/#RobotoCondensed SemiLight, Segoe UI Variable Text, Segoe UI, pack://application:,,,/OpenTURZX;component/Assets/Fonts/#Noto Sans CJK SC, Microsoft YaHei UI, Microsoft JhengHei UI, Yu Gothic UI, Malgun Gothic, Segoe UI Symbol";
    private static bool IsExemptUiFontKey(string line) =>
        line.Contains("x:Key=\"Studio.UiFont\"") && line.Contains(">" + UiFontChain + "</FontFamily>");

    [Fact]
    public void UiFontExemption_covers_only_the_exact_Studio_UiFont_definition()
    {
        Assert.True(IsExemptUiFontKey("<FontFamily x:Key=\"Studio.UiFont\">" + UiFontChain + "</FontFamily>"));
        Assert.False(IsExemptUiFontKey("<FontFamily x:Key=\"BodyFont\">" + UiFontChain + "</FontFamily>"));
        Assert.False(IsExemptUiFontKey("<FontFamily x:Key=\"Studio.UiFont\">Segoe UI</FontFamily>"));
        Assert.False(IsExemptUiFontKey("<Setter Property=\"FontFamily\" Value=\"Segoe UI\"/>"));
    }

    [Fact]
    public void Exemption_does_not_cover_Segoe_UI_body_text()
    {
        Assert.True(IsExemptIconFontKey("<FontFamily x:Key=\"Studio.IconFont\">Segoe Fluent Icons, Segoe MDL2 Assets</FontFamily>"));
        Assert.False(IsExemptIconFontKey("<FontFamily x:Key=\"BodyFont\">Segoe UI</FontFamily>"));
        Assert.False(IsExemptIconFontKey("<FontFamily x:Key=\"Studio.IconFont\">Segoe UI, Segoe MDL2 Assets</FontFamily>"));
        Assert.False(IsExemptIconFontKey("<Setter Property=\"FontFamily\" Value=\"Segoe Fluent Icons\"/>"));
    }

    [Fact]
    public void App_sources_have_no_literal_Segoe_font_family()
    {
        var root = AppSrc();
        var sep = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => !f.Contains(sep + "obj" + sep) && !f.Contains(sep + "bin" + sep))
            .Where(f => !string.Equals(Path.GetFileName(f), "App.xaml", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(files.Count > 20, "scan must cover the App sources");
        var hits = files.SelectMany(f => File.ReadLines(f)
                .Select((l, i) => (f, n: i + 1, l))
                .Where(t => t.l.Contains("Segoe", StringComparison.OrdinalIgnoreCase))
                // user decision 2026-11-17: rail rename/editor icons, Windows system font, referenced not shipped
                .Where(t => !IsExemptIconFontKey(t.l) && !IsExemptUiFontKey(t.l)))
            .Select(t => Path.GetRelativePath(root, t.f) + ":" + t.n)
            .ToList();
        Assert.True(hits.Count == 0, "Segoe literals: " + string.Join(", ", hits));
    }
}
