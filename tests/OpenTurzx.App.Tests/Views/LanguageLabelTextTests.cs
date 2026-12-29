// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using OpenTurzx.App.Editor.Dialogs;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T1054: set.general.language.label = "Interface language" in all packs; fits 137 px (label x 748, combo x 889).
[Collection("Views")]
public class LanguageLabelTextTests
{
    private const string Key = "set.general.language.label";

    private static string LangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
                return Path.Combine(dir.FullName, "lang");
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    [Theory]
    [InlineData("cs", "Jazyk rozhraní")]
    [InlineData("sk", "Jazyk rozhrania")]
    [InlineData("en", "Interface language")]
    [InlineData("de", "Oberflächensprache")] // "Sprache der Oberfläche" = 147.8 px
    [InlineData("fr", "Langue de l’interface")]
    [InlineData("hu", "Felület nyelve")]
    [InlineData("ja", "表示言語")]
    [InlineData("ko", "표시 언어")]
    [InlineData("zh-Hans", "界面语言")]
    [InlineData("zh-Hant", "介面語言")]
    public void LanguageLabel_HasExactText_AndFits137Px(string tag, string expected)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(LangDir(), tag + ".json")));
        var text = doc.RootElement.GetProperty(Key).GetString()!;
        Assert.Equal(expected, text);

        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new TextPromptDialog("t", "p", "v"));
        ui.Invoke(() =>
        {
            var tf = new Typeface((FontFamily)w.FindResource("BodyFontRegular"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText(text, CultureInfo.GetCultureInfo(tag), FlowDirection.LeftToRight, tf, 16, Brushes.Black, 1.0);
            Assert.True(ft.Width <= 137, $"{tag} '{text}' width {ft.Width:F1}");
        });
    }
}
