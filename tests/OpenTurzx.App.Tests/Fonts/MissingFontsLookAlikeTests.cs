// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Fonts;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Fonts;

// T888 / S40 sec 2 + sec 5: look-alike map. Headless, no network, no font files.
[Collection("Views")]
public class MissingFontsLookAlikeTests
{
    private const string Identical = "fonts.grade.identical";
    private const string VeryGood = "fonts.grade.veryGood";
    private const string Good = "fonts.grade.good";
    private const string Weak = "fonts.grade.weak";

    private sealed class Catalog : IFontCatalog
    {
        public bool IsInstalled(string family) => false;

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            family = string.Empty;
            return false;
        }
    }

    private sealed class InstalledCatalog : IFontCatalog
    {
        private readonly HashSet<string> _installed;

        public InstalledCatalog(string installed) => _installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { installed };

        public bool IsInstalled(string family) => _installed.Contains(family);

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            family = string.Empty;
            return false;
        }
    }

    [Theory]
    [InlineData("Helvetica Neue LT", "Inter", "ofl/inter/Inter[opsz,wght].ttf", Good, false)]
    [InlineData("Helvetica Neue LT Cn", "Archivo", "ofl/archivo/Archivo[wdth,wght].ttf", Good, false)]
    [InlineData("Helvetica Neue LT Ex", "Archivo", "ofl/archivo/Archivo[wdth,wght].ttf", Good, false)]
    [InlineData("Helvetica Neue LT Ou", "Inter", "ofl/inter/Inter[opsz,wght].ttf", Weak, false)]
    [InlineData("Helvetica Neue LT Italic", "Inter", "ofl/inter/Inter-Italic[opsz,wght].ttf", Good, false)]
    [InlineData("HarmonyOS Sans", "Roboto", "ofl/roboto/Roboto[wdth,wght].ttf", Good, false)]
    [InlineData("Kumbh Sans", "Kumbh Sans", "ofl/kumbhsans/KumbhSans[YOPQ,wght].ttf", Identical, false)]
    [InlineData("Garamond 3 LT Std", "EB Garamond", "ofl/ebgaramond/EBGaramond[wght].ttf", VeryGood, false)]
    [InlineData("Futura LT Book", "Jost", "ofl/jost/Jost[wght].ttf", Good, false)]
    [InlineData("Futura LT Cond. XBold", "League Gothic", "ofl/leaguegothic/LeagueGothic[wdth].ttf", Good, false)]
    [InlineData("GeForce Bold", "Barlow Bold", "ofl/barlow/Barlow-Bold.ttf", Good, true)]
    [InlineData("Bahnschrift SemiBold", "Barlow SemiBold", "ofl/barlow/Barlow-SemiBold.ttf", Good, true)]
    [InlineData("RACE SPACE", "Russo One", "ofl/russoone/RussoOne-Regular.ttf", Weak, true)]
    [InlineData("Quantum", "Saira Stencil One", "ofl/sairastencilone/SairaStencilOne-Regular.ttf", Weak, true)]
    [InlineData("GenSen TW", "Noto Sans SC", "ofl/notosanssc/NotoSansSC[wght].ttf", Good, false)]
    [InlineData("Source Han Sans BLOD", "Noto Sans SC", "ofl/notosanssc/NotoSansSC[wght].ttf", Good, false)]
    public void Table_row_with_substitute(string family, string substitute, string file, string grade, bool isStatic)
    {
        var entry = FontLookAlikes.Find(family);

        Assert.NotNull(entry);
        Assert.Equal(substitute, entry.Substitute);
        Assert.Equal(file, entry.UpstreamFile);
        Assert.Equal(grade, entry.GradeKey);
        Assert.Equal(isStatic, entry.IsStatic);
    }

    [Theory]
    [InlineData("Alien Encounters")]
    [InlineData("Azonix")]
    [InlineData("Liquid Crystal")]
    [InlineData("Just Bubble")]
    [InlineData("MotorBlock")]
    [InlineData("PerryGothic")]
    [InlineData("i_fink_u_freeky")]
    public void Table_row_without_substitute(string family)
    {
        var entry = FontLookAlikes.Find(family);

        Assert.NotNull(entry);
        Assert.Null(entry.Substitute);
        Assert.Null(entry.UpstreamFile);
        Assert.Null(entry.GradeKey);
        Assert.False(entry.IsStatic);
    }

    [Theory]
    [InlineData("  helvetica neue lt  ", "Inter", Good)]
    [InlineData("HelveticaNeue LT", "Inter", Good)]
    [InlineData("HelveticaNeueLT Std", "Inter", Good)]
    [InlineData("Helvetica Neue LT Std 45 Light", "Inter", Good)]
    [InlineData("Helvetica Neue LT Std 46 Light Italic", "Inter", Good)]
    [InlineData("Helvetica Neue LT Std 57 Condensed", "Archivo", Good)]
    [InlineData("HelveticaNeueLT Pro 57Cn", "Archivo", Good)]
    [InlineData("Helvetica Neue LT Std 53 Extended", "Archivo", Good)]
    [InlineData("Helvetica Neue LT Std 75 Bold Outline", "Inter", Weak)]
    [InlineData("HARMONYOS SANS SC", "Roboto", Good)]
    [InlineData("HarmonyOSSansSC", "Roboto", Good)]
    [InlineData("KumbhSans Light", "Kumbh Sans", Identical)]
    [InlineData("Garamond", "EB Garamond", VeryGood)]
    [InlineData("GaramondPremrPro", "EB Garamond", VeryGood)]
    [InlineData("Futura Book", "Jost", Good)]
    [InlineData("Futura Condensed XBold", "League Gothic", Good)]
    [InlineData("GeForce-Bold", "Barlow Bold", Good)]
    [InlineData("GeForceBold", "Barlow Bold", Good)]
    [InlineData("race space regular", "Russo One", Weak)]
    [InlineData("RaceSpace", "Russo One", Weak)]
    [InlineData("GenSenRounded TW", "Noto Sans SC", Good)]
    [InlineData("SourceHanSansCN", "Noto Sans SC", Good)]
    public void Family_variants_match(string family, string substitute, string grade)
    {
        var entry = FontLookAlikes.Find(family);

        Assert.NotNull(entry);
        Assert.Equal(substitute, entry.Substitute);
        Assert.Equal(grade, entry.GradeKey);
    }

    [Theory]
    [InlineData("Mystery Font")]
    [InlineData("Quantumania")]
    [InlineData("Helvetica")]
    [InlineData("Futura Medium")]
    [InlineData("EB Garamondish")]
    [InlineData("")]
    public void Unknown_family_has_no_entry(string family) => Assert.Null(FontLookAlikes.Find(family));

    [Theory]
    [InlineData("RACE SPACE", "Russo One", "Slabá shoda - vzhled se znatelně změní")]
    [InlineData("Quantum", "Saira Stencil One", "Slabá shoda - vzhled se znatelně změní")]
    [InlineData("GeForce Bold", "Barlow Bold", "Dobrá shoda")]
    [InlineData("Bahnschrift SemiBold", "Barlow SemiBold", "Dobrá shoda")]
    public void Static_substitute_row_has_download_button(string family, string substitute, string grade) =>
        InCzech(temp =>
        {
            var window = Window(temp, family);

            var texts = Texts(window);
            Assert.Contains("Náhrada: " + substitute, texts);
            Assert.Contains(grade, texts);
            Assert.Single(Buttons(window));
        });

    [Theory]
    [InlineData("Helvetica Neue LT Std", "Inter", "Dobrá shoda")]
    [InlineData("Helvetica Neue LT Std Cn", "Archivo", "Dobrá shoda")]
    [InlineData("HarmonyOS Sans", "Roboto", "Dobrá shoda")]
    [InlineData("Kumbh Sans", "Kumbh Sans", "Shodné")]
    [InlineData("Garamond 3 LT Std", "EB Garamond", "Velmi dobrá shoda")]
    [InlineData("Futura LT Book", "Jost", "Dobrá shoda")]
    [InlineData("Futura LT Cond. XBold", "League Gothic", "Dobrá shoda")]
    [InlineData("GenSen TW", "Noto Sans SC", "Dobrá shoda")]
    public void Variable_font_row_shows_substitute_without_button(string family, string substitute, string grade) =>
        InCzech(temp =>
        {
            var window = Window(temp, family);

            var texts = Texts(window);
            Assert.Contains("Náhrada: " + substitute, texts);
            Assert.Contains(grade, texts);
            Assert.DoesNotContain("náhradní písmo", texts);
            Assert.Empty(Buttons(window));
        });

    [Theory]
    [InlineData("Alien Encounters")]
    [InlineData("Mystery Font")]
    public void Row_without_substitute_shows_badge_and_no_button(string family) => InCzech(temp =>
    {
        var window = Window(temp, family);

        Assert.Null(Assert.Single(window.Rows).SubstituteName);
        Assert.Contains("náhradní písmo", Texts(window));
        Assert.Empty(Buttons(window));
    });

    [Fact]
    public void Grade_strings_exist_in_all_ten_packs()
    {
        foreach (var pack in new[] { "cs", "de", "en", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" })
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "lang", pack + ".json")));
            foreach (var key in new[] { Identical, VeryGood, Good, Weak })
            {
                Assert.True(doc.RootElement.TryGetProperty(key, out var v), "missing " + key + " in " + pack);
                Assert.False(string.IsNullOrWhiteSpace(v.GetString()), "empty " + key + " in " + pack);
            }
        }
    }

    // T915: when the substitute is installed and the look-alike is static, the row gets
    // Status = installed and SubstituteInstalled = true.
    [Fact]
    public void T915_Detect_StaticSubstituteInstalled_RowHasSubstituteInstalled()
    {
        InCzech(_ =>
        {
            var catalog = new InstalledCatalog("Russo One");
            var rows = MissingFontsWindow.Detect(new[] { "RACE SPACE" }, catalog);

            var row = Assert.Single(rows);
            Assert.True(row.SubstituteInstalled);
            Assert.Equal("Nainstalováno", row.Status);
        });
    }

    // T915: variable font substitute is installed, but IsStatic = false, so row stays missing.
    [Fact]
    public void T915_Detect_VariableSubstituteInstalled_RowStaysMissing()
    {
        InCzech(_ =>
        {
            var catalog = new InstalledCatalog("Inter");
            var rows = MissingFontsWindow.Detect(new[] { "Helvetica Neue LT" }, catalog);

            var row = Assert.Single(rows);
            Assert.False(row.SubstituteInstalled);
            Assert.Equal("Chybí", row.Status);
        });
    }

    // T915: no substitute at all, row stays missing.
    [Fact]
    public void T915_Detect_NoSubstitute_RowStaysMissing()
    {
        InCzech(_ =>
        {
            var catalog = new InstalledCatalog("SomeFont");
            var rows = MissingFontsWindow.Detect(new[] { "Alien Encounters" }, catalog);

            var row = Assert.Single(rows);
            Assert.False(row.SubstituteInstalled);
            Assert.Equal("Chybí", row.Status);
        });
    }

    private static MissingFontsWindow Window(string temp, string family) =>
        new("Demo", new[] { family }, new Catalog(), Path.Combine(temp, "fonts"), _ => Array.Empty<byte>());

    private static IEnumerable<DependencyObject> Tree(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var nested in Tree(child))
                yield return nested;
    }

    private static List<string> Texts(Window window) =>
        Tree(window).OfType<TextBlock>().Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text).ToList();

    private static List<Button> Buttons(Window window) =>
        Tree(window).OfType<Button>()
            .Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Fonts.Download")
            .ToList();

    private static void InCzech(Action<string> body)
    {
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(RepoRoot(), "lang"), Setting = "cs" });
        var temp = Path.Combine(Path.GetTempPath(), "owm-lookalike-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new System.Threading.Thread(() =>
        {
            var previous = DialogHelper.Translate;
            OpenTurzx.App.Tests.Views.OffscreenGuard.Install();
            try
            {
                DialogHelper.Translate = loc.Get;
                body(temp);
            }
            catch (Exception ex) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
            finally
            {
                DialogHelper.Translate = previous;
                OpenTurzx.App.Tests.Views.OffscreenGuard.Uninstall();
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        Directory.Delete(temp, true);
        error?.Throw();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
