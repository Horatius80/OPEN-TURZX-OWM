// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests;

// T1050: the font step is applied live to the five app/editor font keys.
[Collection("Views")]
public class FontWeightManagerTests
{
    private static readonly string[] Keys = { "BodyFontRegular", "S21.BoldFont", "BodyFont", "Studio.UiFont", "Type.Family" };
    private static readonly string[] Untouched = { "TitleFont", "DashFont", "IconFont" };

    // The test Application has no App.xaml resources: seed the same entries here.
    private static FontFamily AppFont(string key) =>
        new(OpenTurzx.App.Tests.Fonts.BundledFontTests.AppXamlUri, OpenTurzx.App.Tests.Fonts.BundledFontTests.FontResource(key));

    private static ResourceDictionary Dictionaries(UiSession ui) => ui.Invoke(() =>
    {
        var d = new ResourceDictionary();
        foreach (var key in new[] { "BodyFontRegular", "BodyFont" }.Concat(Untouched)) d[key] = AppFont(key);
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/Common.xaml", UriKind.Relative) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/StudioStyles.xaml", UriKind.Relative) });
        return d;
    });

    private static string File(FontFamily family, FontWeight weight)
    {
        Assert.True(new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal).TryGetGlyphTypeface(out var glyphs), family.Source);
        Assert.Equal(StyleSimulations.None, glyphs.StyleSimulations);
        return Path.GetFileName(Uri.UnescapeDataString(glyphs.FontUri.OriginalString));
    }

    // Everything except the leading face: the URI before '#' (pack URIs contain commas) and the fallback chain after it.
    private static string Frame(string source)
    {
        var hash = source.IndexOf('#');
        var comma = source.IndexOf(',', hash);
        return source[..(hash + 1)] + (comma < 0 ? "" : source[comma..]);
    }

    [Theory]
    [InlineData(1, "RobotoCondensed-Regular.ttf", "RobotoCondensed-Light.ttf")]
    [InlineData(2, "RobotoCondensedBook-Regular.ttf", "RobotoCondensedSemiLight-Regular.ttf")]
    [InlineData(3, "RobotoCondensedM500-Regular.ttf", "RobotoCondensed-Regular.ttf")]
    [InlineData(4, "RobotoCondensedSemiBold-Regular.ttf", "RobotoCondensedBook-Regular.ttf")]
    public void Apply_SetsFiveKeys_RightFiles_FallbackTailsKept(int step, string heading, string text)
    {
        using var ui = UiSession.OnApplicationThread();
        var d = Dictionaries(ui);
        ui.Invoke(() =>
        {
            var frames = Keys.ToDictionary(k => k, k => Frame(((FontFamily)d[k]).Source));
            var others = Untouched.ToDictionary(k => k, k => d[k]);
            FontWeightManager.Apply(step, d);
            foreach (var key in Keys)
            {
                var family = (FontFamily)d[key];
                Assert.Equal(frames[key], Frame(family.Source));
                Assert.Equal(key is "BodyFontRegular" or "S21.BoldFont" ? heading : text, File(family, FontWeights.Normal), ignoreCase: true);
                File(family, FontWeights.Bold);
            }

            foreach (var key in Untouched) Assert.Same(others[key], d[key]);
            return 0;
        });
    }

    [Fact]
    public void Apply_MissingKeysAreSkipped()
    {
        var d = new ResourceDictionary();
        FontWeightManager.Apply(4, d);
        Assert.Empty(d.Keys);
    }

    [Theory]
    [InlineData(4, "ja", 2)]
    [InlineData(1, "ko", 2)]
    [InlineData(3, "zh-Hans", 2)]
    [InlineData(4, "zh-Hant", 2)]
    [InlineData(4, "cs", 4)]
    [InlineData(1, "en", 1)]
    [InlineData(0, "en", 2)]
    [InlineData(5, "en", 2)]
    public void EffectiveStep_CjkForcesDefault(int stored, string language, int expected) =>
        Assert.Equal(expected, FontWeightManager.EffectiveStep(stored, language));

    // T1076: the splash applies the stored step to its own resources.
    [Theory]
    [InlineData("cs", "RobotoCondensed SemiBold")]
    [InlineData("ja", "RobotoCondensed Book")]
    public void Splash_UsesStoredStep_CjkForcesDefault(string language, string face)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var splash = new SplashWindow(new StartupProgress(k => k), k => k, 4, language);
            var source = ((FontFamily)splash.Resources["BodyFontRegular"]).Source;
            Assert.Equal($"./Assets/Fonts/#{face}, ./Assets/Fonts/#Noto Sans CJK SC", source);
            splash.Close();
            return 0;
        });
    }

    private sealed class Clock : OpenTurzx.Editor.IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero); }

    // T1077: pickers are built after the window Loaded event and merge their own StudioStyles copy.
    [Theory]
    [InlineData("label", "Edt.Prop.font")]
    [InlineData("ring", "Edt.Prop.fillColor")]
    public void Editor_PickerCreatedLater_UsesTheCurrentStep(string kind, string automationId)
    {
        using var ui = UiSession.OnApplicationThread();
        var doc = new OpenTurzx.Editor.EditorDocument(new OpenTurzx.Core.OpenTheme.OpenThemeDocument { Name = "Test", Canvas = new OpenTurzx.Core.OpenTheme.OpenCanvas { Width = 320, Height = 240 } }, new Clock());
        var window = ui.ShowOffscreen(() => new EditorWindow(doc, "t1077"));
        try
        {
            ui.Invoke(() =>
            {
                FontWeightManager.Apply(4, (DependencyObject)new Grid());
                var element = OpenTurzx.Editor.ElementFactory.Create(doc, kind)!;
                doc.Model.Elements = new List<OpenTurzx.Core.OpenTheme.OpenElement> { element };
                doc.Selection.SelectOnly(element.Id);
                typeof(EditorWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);

                var host = LayoutChecker.Descendants(window).OfType<FrameworkElement>()
                    .First(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == automationId);
                var picker = host is Border border ? (FrameworkElement)border.Child : host;
                var family = (FontFamily)picker.FindResource("Studio.UiFont");
                var expected = (FontFamily)Dictionary()["Studio.UiFont"];
                Assert.Equal(Frame(expected.Source), Frame(family.Source));
                Assert.Equal("RobotoCondensedBook-Regular.ttf", File(family, FontWeights.Normal), ignoreCase: true);
                return 0;
            });
        }
        finally
        {
            ui.Invoke(() =>
            {
                FontWeightManager.Apply(2, (DependencyObject)new Grid());
                window.Close();
                return 0;
            });
        }

        static ResourceDictionary Dictionary() => new() { Source = new Uri("/OpenTURZX;component/Themes/StudioStyles.xaml", UriKind.Relative) };
    }

    [Fact]
    public void ApplyLastEffective_UsesTheEffectiveStep_AndSkipsMissingKeys()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            try
            {
                FontWeightManager.Apply(FontWeightManager.EffectiveStep(4, "ja"), (DependencyObject)new Grid());
                Assert.Equal(2, FontWeightManager.LastEffectiveStep);
                var empty = new Grid();
                FontWeightManager.ApplyLastEffective(empty);
                Assert.Empty(empty.Resources.Keys);
            }
            finally
            {
                FontWeightManager.Apply(2, (DependencyObject)new Grid());
            }

            return 0;
        });
    }

    [Fact]
    public void ThemeSwitch_KeepsTheStep()
    {
        using var ui = UiSession.OnApplicationThread();
        var d = Dictionaries(ui);
        ui.Invoke(() =>
        {
            ThemeManager.Apply(ThemeMode.Light, d);
            FontWeightManager.Apply(4, d);
            var before = Keys.Select(k => ((FontFamily)d[k]).Source).ToArray();
            ThemeManager.Apply(ThemeMode.Dark, d);
            Assert.Equal(before, Keys.Select(k => ((FontFamily)d[k]).Source).ToArray());
            return 0;
        });
    }

    [Fact]
    public void Host_AppliesStoredStep_LiveChange_CjkOverride_AndNewWindows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "font-step-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        System.IO.File.WriteAllText(Path.Combine(dir, "settings.json"), """{"schemaVersion":1,"language":"cs","ui":{"fontWeight":4}}""");
        try
        {
            using var ui = UiSession.OnApplicationThread();
            ui.Invoke(() =>
            {
                Application.Current.Resources["BodyFont"] = AppFont("BodyFont");
                Application.Current.Resources["BodyFontRegular"] = AppFont("BodyFontRegular");
                return 0;
            });
            var host = ui.Invoke(() => MainWindowHost.Compose(dir, "cs", noActivate: true, autostart: null, devices: null, useRealLibrary: false));
            ui.Invoke(() => { host.Show(); return 0; });
            var vm = (SettingsViewModel)typeof(MainWindowHost).GetField("_settingsVm", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            var main = (Window)typeof(MainWindowHost).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;

            string App(string key) => ((FontFamily)Application.Current.Resources[key]).Source;
            void Set(string id, string value) => ui.Invoke(() =>
            {
                vm.TrySet(id, value);
                vm.FlushAsync().GetAwaiter().GetResult();
                return 0;
            });

            try
            {
                ui.Invoke(() =>
                {
                    Assert.Contains("#RobotoCondensed SemiBold,", App("BodyFontRegular"));
                    var settings = LayoutChecker.Descendants(main).OfType<OpenTurzx.App.Views.SettingsView>().First();
                    var bold = (FontFamily)settings.FindResource("S21.BoldFont");
                    Assert.EndsWith("#RobotoCondensed SemiBold", bold.Source);
                    return 0;
                });

                Set("Set.General.FontWeight", "3");
                ui.Invoke(() => { Assert.Contains("#RobotoCondensed M500,", App("BodyFontRegular")); return 0; });

                Set("Set.General.Language", "ja");
                ui.Invoke(() => { Assert.Contains("#RobotoCondensed Book,", App("BodyFontRegular")); return 0; });

                Set("Set.General.Language", "cs");
                ui.Invoke(() => { Assert.Contains("#RobotoCondensed M500,", App("BodyFontRegular")); return 0; });

                // A window opened after the step was applied (editor, dialogs) has its own StudioStyles copy.
                var late = ui.ShowOffscreen(() =>
                {
                    var w = new Window { Content = new Grid() };
                    w.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/StudioStyles.xaml", UriKind.Relative) });
                    return w;
                });
                ui.Invoke(() => { Assert.Contains("#Roboto Condensed,", ((FontFamily)late.FindResource("Studio.UiFont")).Source); return 0; });
            }
            finally
            {
                Set("Set.General.FontWeight", "2"); // the new-window hook is process-wide
                ui.Invoke(() => { main.Close(); return 0; });
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
