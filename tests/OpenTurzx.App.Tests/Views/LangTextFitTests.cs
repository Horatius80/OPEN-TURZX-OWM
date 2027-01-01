// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

/// <summary>
/// T362 PM slice 30 (B-013, B-019): per-language-pack text fit via PseudoLocale.
/// Drives PseudoLocale only through LocalizationService (PseudoLocale is internal, no IVT to App.Tests).
/// </summary>
[Collection("Views")]
public sealed class LangTextFitTests
{
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
                return dir.FullName;
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private static IEnumerable<string> PackTags() =>
        Directory.GetFiles(Path.Combine(RepoRoot(), "lang"), "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .OrderBy(t => t, StringComparer.Ordinal);

    private static LocalizationService Loc(string tag, bool allowPseudo = true) =>
        new(new LocalizationOptions
        {
            ShippedDir = Path.Combine(RepoRoot(), "lang"),
            Setting = tag,
            AllowPseudo = allowPseudo,
        });

    private static string Inner(string wrapped)
    {
        Assert.StartsWith("[", wrapped);
        Assert.EndsWith("]", wrapped);
        return wrapped.Substring(1, wrapped.Length - 2);
    }

    private static int ExpectedPad(string enValue, string pseudoTag) =>
        string.Equals(pseudoTag, "x-pseudo-200", StringComparison.Ordinal)
            ? enValue.Length
            : (int)Math.Ceiling(enValue.Length * 0.4);

    [Fact]
    public void AllTenPacks_LoadWithoutError()
    {
        var tags = PackTags().ToList();
        Assert.Equal(13, tags.Count);

        var svc = Loc("en");
        Assert.Empty(svc.LoadErrors);
        Assert.Equal(13, svc.LoadedTags.Count);

        foreach (var tag in tags)
        {
            var s = Loc(tag);
            Assert.Empty(s.LoadErrors);
            Assert.Equal(tag, s.ResolvedTag);
        }
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void Pack_KeysMatchEnglishKeySet(string tag)
    {
        var svc = Loc("en");
        var plural = PluralBases(svc);
        var enKeys = new HashSet<string>(BaseKeys(svc.Keys("en"), plural), StringComparer.Ordinal);
        var tagKeys = new HashSet<string>(BaseKeys(svc.Keys(tag), plural), StringComparer.Ordinal);

        var missing = enKeys.Except(tagKeys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var extra = tagKeys.Except(enKeys).OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.True(
            missing.Count == 0 && extra.Count == 0,
            $"Pack '{tag}' key set differs from 'en'. Missing: {string.Join(", ", missing)}. Extra: {string.Join(", ", extra)}.");
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void Pack_ValuesResolveAndAreNonEmpty(string tag)
    {
        var svc = Loc(tag);
        foreach (var key in svc.Keys(tag))
        {
            var value = svc.Get(key);
            Assert.False(string.IsNullOrEmpty(value), $"Key '{key}' in '{tag}' resolved to empty/null.");
            Assert.False(value.StartsWith("[!", StringComparison.Ordinal), $"Key '{key}' in '{tag}' resolved to missing-key marker.");
        }
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void Pack_PlaceholdersMatchEnglish(string tag)
    {
        var en = Loc("en");
        var svc = Loc(tag);
        var plural = PluralBases(en);

        // Non-plural keys: strict placeholder sequence equality with en.
        foreach (var key in en.Keys("en").Where(k => !IsPluralForm(k, plural)))
        {
            var enPh = en.Placeholders("en", key);
            if (enPh.Count == 0) continue;

            var tagPh = svc.Placeholders(tag, key);
            Assert.True(
                tagPh.SequenceEqual(enPh),
                $"Key '{key}' placeholders differ between 'en' and '{tag}'. Expected: {string.Join(",", enPh)}. Actual: {string.Join(",", tagPh)}.");
        }

        // Plural groups: the tag's `.other` form must match en `.other`; every other tag form
        // must use only placeholders that appear somewhere in the en group.
        foreach (var b in plural)
        {
            var enOther = en.Placeholders("en", b + ".other");
            var enUnion = en.Keys("en")
                .Where(k => IsPluralForm(k, plural) && BaseOf(k, plural) == b)
                .SelectMany(k => en.Placeholders("en", k))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var k in svc.Keys(tag).Where(k => IsPluralForm(k, plural) && BaseOf(k, plural) == b))
            {
                var tagPh = svc.Placeholders(tag, k);
                if (k == b + ".other")
                {
                    Assert.True(
                        tagPh.SequenceEqual(enOther),
                        $"Key '{k}' placeholders differ between 'en' and '{tag}'. Expected: {string.Join(",", enOther)}. Actual: {string.Join(",", tagPh)}.");
                }
                else
                {
                    var stray = tagPh.Where(p => !enUnion.Contains(p)).ToList();
                    Assert.True(
                        stray.Count == 0,
                        $"Key '{k}' in '{tag}' uses placeholders not present in en group '{b}': {string.Join(",", stray)}.");
                }
            }
        }
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void Pack_PluralGroupsHaveRequiredCategories(string tag)
    {
        var en = Loc("en");
        var svc = Loc(tag);
        var plural = PluralBases(en);
        Assert.NotEmpty(plural);

        var tagKeys = new HashSet<string>(svc.Keys(tag), StringComparer.Ordinal);
        var counts = Enumerable.Range(0, 201).Select(i => (long)i).Append(1_000_000L).ToList();

        foreach (var b in plural)
        {
            Assert.True(tagKeys.Contains(b + ".other"), $"Plural group '{b}' has no '.other' form in '{tag}'.");

            var required = counts
                .Select(n => PluralRules.Category(tag, n))
                .Distinct(StringComparer.Ordinal)
                .Select(c => b + "." + c)
                .ToList();
            var missing = required.Where(k => !tagKeys.Contains(k)).ToList();

            Assert.True(
                missing.Count == 0,
                $"Plural group '{b}' in '{tag}' lacks required categories: {string.Join(", ", missing)}.");
        }
    }

    private static readonly string[] PluralCategories = { "zero", "one", "two", "few", "many", "other" };

    // Bases B where en has `B.other` (plural groups, S10 ruling P1).
    private static HashSet<string> PluralBases(LocalizationService en) =>
        en.Keys("en")
            .Where(k => k.EndsWith(".other", StringComparison.Ordinal) && !k.StartsWith("data.group.", StringComparison.Ordinal)) // group name, not a plural
            .Select(k => k[..^".other".Length])
            .ToHashSet(StringComparer.Ordinal);

    private static bool IsPluralForm(string key, HashSet<string> plural) => BaseOf(key, plural) is not null;

    // Returns B when key is `B.<category>` and B is a plural base; otherwise null.
    private static string? BaseOf(string key, HashSet<string> plural)
    {
        foreach (var c in PluralCategories)
        {
            var suffix = "." + c;
            if (key.EndsWith(suffix, StringComparison.Ordinal))
            {
                var b = key[..^suffix.Length];
                if (plural.Contains(b)) return b;
            }
        }
        return null;
    }

    // Collapses plural forms to their base key; other keys unchanged. Distinct, ordinal-sorted.
    private static List<string> BaseKeys(IEnumerable<string> keys, HashSet<string> plural) =>
        keys.Select(k => BaseOf(k, plural) ?? k)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

    [Theory]
    [InlineData("x-pseudo")]
    [InlineData("x-pseudo-200")]
    public void Pseudo_EveryEnglishKeyWrapsAndLengthens(string pseudoTag)
    {
        var svc = Loc(pseudoTag);
        Assert.Equal(pseudoTag, svc.ResolvedTag);

        var enSvc = Loc("en");
        foreach (var key in enSvc.Keys("en"))
        {
            var enValue = enSvc.Get(key);
            var pseudoValue = svc.Get(key);

            Assert.StartsWith("[", pseudoValue);
            Assert.EndsWith("]", pseudoValue);

            var inner = Inner(pseudoValue);
            var pad = ExpectedPad(enValue, pseudoTag);
            Assert.Equal(enValue.Length + pad, inner.Length);
            Assert.Equal(pad, inner.Count(c => c == '~'));

            // Placeholders must survive verbatim.
            foreach (var ph in enSvc.Placeholders("en", key))
                Assert.Contains("{" + ph + "}", pseudoValue);
        }
    }

    [Fact]
    public void Pseudo_NotHonoured_WhenAllowPseudoFalse()
    {
        var svc = Loc("x-pseudo", allowPseudo: false);
        Assert.Equal("en", svc.ResolvedTag);
    }

    [Fact]
    public void AccessKey_CountUnchangedInPseudo()
    {
        var enSvc = Loc("en");
        var key = "set.general.langweather.label";
        var enValue = enSvc.Get(key);
        var ampCount = enValue.Count(c => c == '&');
        Assert.Equal(1, ampCount);

        var pseudo = Loc("x-pseudo");
        var pseudoValue = pseudo.Get(key);
        Assert.Equal(ampCount, pseudoValue.Count(c => c == '&'));
    }

    [Fact]
    public void TrailingPunctuation_PadInsertedBeforePunctuation()
    {
        var enSvc = Loc("en");
        var found = false;
        foreach (var key in enSvc.Keys("en"))
        {
            var v = enSvc.Get(key);
            if (v.EndsWith(".") || v.EndsWith("?"))
            {
                found = true;
                var pseudo = Loc("x-pseudo");
                var pv = pseudo.Get(key);
                var inner = Inner(pv);
                var lastPunct = inner.LastIndexOfAny(new[] { '.', '?' });
                var lastTilde = inner.LastIndexOf('~');
                if (lastPunct >= 0 && lastTilde >= 0)
                    Assert.True(lastTilde < lastPunct, $"Padding inserted after trailing punctuation for key '{key}'.");
                break;
            }
        }

        Assert.True(found, "No en value ending with '.' or '?' found.");
    }

    // T1053: "lang|step|key|px" overflows of the Settings page. Step 2 = as at BASE; hu step 4 waits for its own ticket.
    private static readonly string[] KnownOverflows =
    {
        "fr|1|set.general.animations.label|73",
        "fr|2|set.general.animations.label|74",
        "fr|3|set.general.animations.label|75",
        "fr|4|set.general.animations.label|75",
        "hu|1|set.general.animations.label|82",
        "hu|2|set.general.animations.label|83",
        "hu|3|set.general.animations.label|84",
        "hu|4|set.general.animations.label|84",
        "ja|2|set.general.animations.label|16",
        "ja|2|set.general.gallery.label|60", // two lines on the 101 px high button
    };

    [Theory]
    [MemberData(nameof(LanguageSteps))]
    public void SettingsTexts_FitAtFontStep(string tag, int step)
    {
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var dialogs = new FakeDialogService();
        var loc = Loc(tag);
        var keyOf = loc.Keys(tag).OrderBy(k => k, StringComparer.Ordinal)
            .GroupBy(k => loc.Get(k).Replace("&", ""), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        using var ui = new UiSession();
        var win = ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(none, dialogs),
            new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            loc) { Width = 1140, Height = 800 });
        UiNavigation.InvokeControl(ui, win, "Nav.Settings");
        ui.Invoke(() => { win.UpdateLayout(); FontWeightManager.Apply(step, (DependencyObject)win); });
        var (measured, faces, found) = ui.Invoke(() =>
        {
            win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            win.UpdateLayout();
            var view = Descendants(win).OfType<SettingsView>().Single();
            var canvas = Descendants(view).OfType<Canvas>().First(c => c.Width == 894);
            var count = 0;
            var sources = new HashSet<string>(StringComparer.Ordinal);
            var overflows = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var text in Descendants(view).OfType<TextBlock>())
            {
                if (!text.IsVisible || !keyOf.TryGetValue(text.Text.Replace("&", ""), out var key)) continue;
                count++;
                sources.Add(text.FontFamily.Source);
                var px = OverflowPx(text, canvas);
                if (px > 0) overflows[key] = Math.Max(px, overflows.GetValueOrDefault(key));
            }

            return (count, sources, overflows);
        });
        FontWeightManager.LastEffectiveStep = 2;

        Assert.True(measured >= 15, $"Only {measured} localized Settings texts measured.");
        var expected = new[] { "Roboto Condensed Light", "RobotoCondensed SemiLight", "Roboto Condensed", "RobotoCondensed Book" }[step - 1];
        Assert.Contains(faces, f => f.Contains("#" + expected + ",", StringComparison.Ordinal) || f.EndsWith("#" + expected, StringComparison.Ordinal));

        var known = KnownOverflows.Select(k => k.Split('|')).Where(k => k[0] == tag && k[1] == step.ToString(CultureInfo.InvariantCulture))
            .ToDictionary(k => k[2], k => int.Parse(k[3], CultureInfo.InvariantCulture), StringComparer.Ordinal);
        var unlisted = found.Where(o => !known.TryGetValue(o.Key, out var max) || o.Value > max + 1)
            .Select(o => $"{tag}|{step}|{o.Key}|{o.Value}").OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(unlisted.Count == 0, "OVERFLOW " + string.Join(" ; ", unlisted));
    }

    // cs/sk/en/de/fr/hu: all 4 steps. ja/ko/zh: the slider is disabled, only the default step 2.
    public static TheoryData<string, int> LanguageSteps()
    {
        var data = new TheoryData<string, int>();
        foreach (var tag in new[] { "cs", "sk", "en", "de", "fr", "hu", "it", "pl", "ua" })
            for (var step = 1; step <= 4; step++)
                data.Add(tag, step);
        foreach (var tag in new[] { "ja", "ko", "zh-Hans", "zh-Hant" })
            data.Add(tag, 2);
        return data;
    }

    // Pixels by which a text does not fit: clipped/trimmed width, a wrapped line, or crossing its column edge.
    private static int OverflowPx(TextBlock text, Canvas canvas)
    {
        var probe = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, Language = text.Language };
        TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(text));
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var natural = probe.DesiredSize.Width;
        var over = 0.0;
        // A label meant for two lines (finite MaxWidth) fits when its longest word fits the width and two lines hold the text.
        if (text.TextWrapping != TextWrapping.NoWrap && !double.IsInfinity(text.MaxWidth) && text.ActualHeight <= probe.DesiredSize.Height * 2 + 1)
        {
            probe.TextWrapping = TextWrapping.Wrap;
            probe.Measure(new Size(text.MaxWidth, double.PositiveInfinity));
            if (probe.DesiredSize.Height <= text.ActualHeight + 1 && text.Text.Split(' ').All(word => WordWidth(text, word) <= text.MaxWidth))
                return 0;
        }

        var wraps = text.TextWrapping != TextWrapping.NoWrap && text.ActualHeight > probe.DesiredSize.Height * 1.5;
        if (wraps || natural > text.ActualWidth + 1)
            over = natural - text.ActualWidth;
        if (canvas.IsAncestorOf(text))
        {
            var box = text.TransformToAncestor(canvas).TransformBounds(new Rect(0, 0, text.ActualWidth, text.ActualHeight));
            var edge = box.Left < 470 ? 470 : canvas.Width;
            over = Math.Max(over, box.Right - edge);
        }

        return over > 1 ? (int)Math.Ceiling(over) : 0;
    }

    private static double WordWidth(TextBlock text, string word)
    {
        var probe = new TextBlock { Text = word, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    // T1067: width of a Settings text in the body font, as WPF lays it out.
    private static double[] Widths(IReadOnlyList<(string Tag, string Text)> items, double fontSize)
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new TextPromptDialog("t", "p", "v"));
        var widths = new double[items.Count];
        ui.Invoke(() =>
        {
            var tf = new Typeface((FontFamily)w.FindResource("BodyFontRegular"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            for (var i = 0; i < items.Count; i++)
                widths[i] = new FormattedText(items[i].Text, CultureInfo.GetCultureInfo(items[i].Tag), FlowDirection.LeftToRight, tf, fontSize, Brushes.Black, 1.0).Width;
        });
        return widths;
    }

    [Fact]
    public void JaImperialCheckbox_FitsOneLine()
    {
        // The real laid-out Settings checkbox: one text line has the height of a one-line probe in the same font.
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var dialogs = new FakeDialogService();
        var loc = Loc("ja");
        using var ui = new UiSession();
        var win = ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(none, dialogs),
            new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            loc) { Width = 1140, Height = 800 });
        UiNavigation.InvokeControl(ui, win, "Nav.Settings");
        var (height, line, width) = ui.Invoke(() =>
        {
            win.UpdateLayout();
            win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var box = Descendants(win).OfType<CheckBox>().Single(c => AutomationProperties.GetAutomationId(c) == "Set.Display.Units");
            var text = Descendants(box).OfType<TextBlock>().Single();
            var probe = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, Language = text.Language };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return (text.ActualHeight, probe.DesiredSize.Height, probe.DesiredSize.Width);
        });
        Assert.True(height < line * 1.5, $"ja imperial checkbox wraps: height {height:F1}, one line {line:F1}, unwrapped width {width:F1}");
    }

    [Fact]
    public void JaNotConnectedLink_FitsOneLine()
    {
        // T1075: the real laid-out sidebar "display not connected" link must stay on one line (rail width 246).
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var dialogs = new FakeDialogService();
        var loc = Loc("ja");
        using var ui = new UiSession();
        var win = ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(none, dialogs),
            new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            loc) { Width = 1140, Height = 800 });
        var (text, line) = ui.Invoke(() =>
        {
            win.UpdateLayout();
            win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var link = Descendants(win).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "Dev.NotConnected.Link");
            Assert.True(link.IsVisible, "Dev.NotConnected.Link must be visible with no devices.");
            var tb = Descendants(link).OfType<TextBlock>().Single();
            Assert.Equal(loc.Get("dev.notconnected.link"), tb.Text);
            var probe = new TextBlock { Text = tb.Text, FontFamily = tb.FontFamily, FontSize = tb.FontSize, FontWeight = tb.FontWeight, Language = tb.Language };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return (tb.ActualHeight, probe.DesiredSize.Height);
        });
        Assert.True(text < line * 1.5, $"ja not-connected link wraps: height {text:F1}, one line {line:F1}");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child))
                yield return d;
        }
    }

    [Fact]
    public void JaEditorShortcutButton_NotSmallerThanSmallestOtherLanguage()
    {
        // S21.BtnBlue: Viewbox DownOnly, width 130 - 2 x 6 px margin, FontSize 12.
        var items = PackTags().Select(t => (Tag: t, Text: Loc(t).Get("set.editorshortcut.label"))).ToList();
        var widths = Widths(items, 12);
        var scales = items.Select((x, i) => (x.Tag, x.Text, Scale: Math.Min(1.0, 118 / widths[i]))).ToList();
        var ja = scales.Single(x => x.Tag == "ja");
        var min = scales.Where(x => x.Tag != "ja").Min(x => x.Scale);
        Assert.True(ja.Scale >= min, $"ja '{ja.Text}' scale {ja.Scale:F3} < smallest other {min:F3}; " +
            string.Join(", ", scales.Select(x => $"{x.Tag}={x.Scale:F3}")));
    }
}
