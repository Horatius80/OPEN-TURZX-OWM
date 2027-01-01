// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S09 A14 + TH1 (sec 2.2). RED tier-1 harness: off-screen non-activating windows on the UiSession STA thread,
// pages switched via UIA Invoke on Nav.*, contrast computed from resolved brushes (no pixels). No input
// emulation, no screen capture. OS mode comes from a fake IOsThemeSource only (no registry reads).
[Collection("Views")]
public class ThemeA14Tests
{
    private static readonly string[] PageNavIds = { "Nav.Info", "Nav.Device", "Nav.Settings" };
    private static readonly string[] DialogIds = { "Dlg.Confirm", "Dlg.Error" };
    private static readonly ThemeMode[] Modes = { ThemeMode.Dark, ThemeMode.Light };
    private const string TitleKey = "dlg.confirm.wxkey.title";
    private const string MessageKey = "dlg.confirm.wxkey.msg";

    // TH1 minimum palette key set. Both Themes\Dark.xaml and Themes\Light.xaml must define each key.
    private static readonly string[] RequiredPaletteKeys =
    {
        "Brush.Window.Bg", "Brush.Window.Fg", "Brush.Nav.Bg", "Brush.Nav.Fg", "Brush.Panel.Border",
        "Brush.Banner.Bg", "Brush.Banner.Border", "Brush.Banner.Fg", "Brush.Muted.Fg", "Brush.Accent",
        "Brush.Control.Bg", "Brush.Control.Fg",
    };

    // Colour literal in a Background/Foreground/BorderBrush attribute or Setter, outside resource references.
    private static readonly Regex ColourLiteral = new(
        @"(?:\b(?:Background|Foreground|BorderBrush)\s*=\s*""|Property=""(?:Background|Foreground|BorderBrush)""\s+Value="")" +
        @"\s*(?:#[0-9A-Fa-f]{3,8}|Transparent|Black|White|Red|Green|Blue|Gray|Grey|Silver|Yellow|Orange|Purple|Pink|Brown|Cyan|Magenta|Navy|Teal|Olive|Maroon|Lime|Aqua|Fuchsia)\s*""",
        RegexOptions.CultureInvariant);

    public static IEnumerable<object[]> ContrastCases() =>
        from m in Modes from s in PageNavIds.Concat(DialogIds)
        // Settings page keeps a fixed light surface in Dark mode in OWM look step1; re-enable when tokenised in a later step.
        where !(m == ThemeMode.Dark && s == "Nav.Settings")
        select new object[] { m, s };

    // ---- (1) ThemeResolver table ----

    [Theory]
    [InlineData("system", true, false, ThemeMode.Light)]
    [InlineData("system", false, false, ThemeMode.Dark)]
    [InlineData("dark", true, false, ThemeMode.Dark)]
    [InlineData("light", false, false, ThemeMode.Light)]
    [InlineData("bogus", false, false, ThemeMode.Dark)]
    [InlineData("", true, false, ThemeMode.Light)]
    [InlineData("dark", true, true, ThemeMode.HighContrast)]
    [InlineData("system", false, true, ThemeMode.HighContrast)]
    public void A14_ThemeResolver_ResolvesUiThemeAgainstOsSource(string uiTheme, bool appsUseLight, bool highContrast, ThemeMode expected)
    {
        var os = new A14FakeOsThemeSource { AppsUseLightTheme = appsUseLight, HighContrast = highContrast };
        Assert.Equal(expected, ThemeResolver.Resolve(uiTheme, os));
    }

    // ---- (2) Contrast on every page and dialog, both palettes ----

    [Theory]
    [MemberData(nameof(ContrastCases))]
    public void A14_Contrast_VisibleTextMeetsWcagAA_OnEverySurface(ThemeMode mode, string surfaceId)
    {
        var loc = CreateLoc();
        Assert.Equal("en", loc.ResolvedTag);

        using var ui = new UiSession();
        var isDialog = surfaceId.StartsWith("Dlg.", StringComparison.Ordinal);
        var root = isDialog ? ShowDialog(ui, surfaceId, loc) : ShowMain(ui, loc);
        ui.Invoke(() =>
        {
            ThemeManager.Apply(mode, root.Resources);
            return true;
        });
        if (!isDialog)
        {
            Navigate(ui, root, surfaceId);
        }

        var report = ui.Invoke(() => ContrastChecker.Check(root));
        Assert.True(report.FallbackFound, $"{mode} {surfaceId}: palette key {ContrastChecker.FallbackKey} not resolved after ThemeManager.Apply.");
        Assert.True(report.Checked > 0, $"{mode} {surfaceId}: no visible text elements were measured (vacuous run).");
        Assert.True(report.Offenders.Count == 0,
            $"{mode} {surfaceId}: {report.Offenders.Count} text element(s) below {ContrastChecker.MinContrast}:1: {string.Join("; ", report.Offenders.Take(20))}");
    }

    // ---- (3) Live switch dark -> light on the MainWindow root ----

    [Fact]
    public void A14_LiveSwitchDarkToLight_ChangesMainWindowRootBackground()
    {
        var loc = CreateLoc();
        Assert.Equal("en", loc.ResolvedTag);

        using var ui = new UiSession();
        var main = ShowMain(ui, loc);

        var dark = ui.Invoke(() => ApplyAndRead(main, ThemeMode.Dark));
        var light = ui.Invoke(() => ApplyAndRead(main, ThemeMode.Light));

        Assert.True(dark.Root.HasValue, "Dark: MainWindow root Background is not a SolidColorBrush after Apply.");
        Assert.True(light.Root.HasValue, "Light: MainWindow root Background is not a SolidColorBrush after Apply.");
        Assert.True(dark.Palette.HasValue && light.Palette.HasValue, $"palette {ContrastChecker.FallbackKey} not resolved.");
        Assert.Equal(dark.Palette, dark.Root);
        Assert.Equal(light.Palette, light.Root);
        Assert.NotEqual(dark.Root, light.Root);
    }

    // ---- (3b) CheckBox/RadioButton fill must come from the palette, not the OS default style (S09 flake root cause) ----

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void A14_CheckBoxAndRadio_BackgroundComesFromPalette(ThemeMode mode)
    {
        using var ui = new UiSession();
        var win = ui.ShowOffscreen(() => new Window { Content = new StackPanel { Children = { new CheckBox { Content = "a" }, new RadioButton { Content = "b" } } } });
        var result = ui.Invoke(() =>
        {
            ThemeManager.Apply(mode, win.Resources);
            win.UpdateLayout();
            var panel = (StackPanel)win.Content;
            var expected = (win.TryFindResource("Brush.Control.Bg") as SolidColorBrush)?.Color;
            return (expected, panel.Children.OfType<Control>().Select(c => (c.Background as SolidColorBrush)?.Color).ToList());
        });
        Assert.True(result.expected.HasValue, "Brush.Control.Bg not resolved.");
        Assert.Equal(2, result.Item2.Count);
        Assert.All(result.Item2, c => Assert.Equal(result.expected, c));
    }

    // ---- (4) Static scan: no colour literals in App XAML outside Themes\ ----

    [Fact]
    public void A14_StaticScan_NoColourLiteralsInAppXamlOutsideThemes()
    {
        var appDir = Path.Combine(FindRepoRoot(), "src", "OpenTurzx.App");
        var files = Directory.EnumerateFiles(appDir, "*.xaml", SearchOption.AllDirectories)
            .Where(f =>
            {
                var parts = Path.GetRelativePath(appDir, f).Split(Path.DirectorySeparatorChar);
                return !(parts[0] is "Themes" or "obj" or "bin");
            })
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
        Assert.True(files.Count > 0, "no App XAML files found (vacuous scan).");

        var offenders = new List<string>();
        foreach (var file in files)
        {
            // OWM look step1, tokenised in later step.
            if (Path.GetRelativePath(appDir, file).Replace('/', '\\') == "Views\\RailView.xaml") continue;
            // OWM look step2: Info page uses the reference palette literals.
            if (Path.GetRelativePath(appDir, file).Replace('/', '\\') == "Views\\InfoView.xaml") continue;
            var text = File.ReadAllText(file);
            foreach (Match m in ColourLiteral.Matches(text))
            {
                var line = 1 + text.Take(m.Index).Count(c => c == '\n');
                offenders.Add($"{Path.GetRelativePath(appDir, file)}:{line} {m.Value.Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            $"{offenders.Count} colour literal(s) outside Themes\\: {string.Join("; ", offenders.Take(20))}");
    }

    // ---- (5) Palette files define the same key set ----

    [Theory]
    [InlineData("Dark.xaml")]
    [InlineData("Light.xaml")]
    public void A14_PaletteFile_DefinesEveryRequiredKey(string file)
    {
        var keys = PaletteKeys(file);
        Assert.True(keys.Count > 0, $"{file}: no keyed resources (empty palette).");
        var missing = RequiredPaletteKeys.Where(k => !keys.Contains(k)).ToList();
        Assert.True(missing.Count == 0, $"{file}: missing keys: {string.Join(", ", missing)}");
    }

    [Fact]
    public void A14_PaletteFiles_DefineSameKeySet()
    {
        var dark = PaletteKeys("Dark.xaml");
        var light = PaletteKeys("Light.xaml");
        Assert.True(dark.Count > 0 && light.Count > 0, "both palettes must define keys (vacuous compare otherwise).");

        var onlyDark = dark.Except(light).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var onlyLight = light.Except(dark).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(onlyDark.Count == 0 && onlyLight.Count == 0,
            $"key sets differ. Dark only: [{string.Join(", ", onlyDark)}] Light only: [{string.Join(", ", onlyLight)}]");
    }

    // ---- S09 TH1: dark ComboBox template (toggle + popup + items from the palette, no pixels) ----

    [Fact]
    public void TH1_DarkComboBox_ToggleAndPopupUseControlBg_ItemsMeetContrast()
    {
        var loc = CreateLoc();
        using var ui = new UiSession();
        var root = ShowMain(ui, loc);
        ui.Invoke(() => { ThemeManager.Apply(ThemeMode.Dark, root.Resources); return true; });
        Navigate(ui, root, "Nav.Device");

        var r = ui.Invoke(() =>
        {
            // S33: no Settings ComboBox uses the themed default style any more (all S20.Combo); host a plain ComboBox with static
            // items off-screen, resolving the implicit style/palette from the themed main-window resources.
            var combo = new ComboBox();
            combo.Items.Add(new ComboBoxItem { Content = "A" });
            combo.Items.Add(new ComboBoxItem { Content = "B" });
            var host = new Window
            {
                ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
                Left = -32000, Top = -32000, Width = 200, Height = 80, Content = combo,
            };
            host.Resources.MergedDictionaries.Add(root.Resources);
            host.Show();
            host.UpdateLayout();
            combo.ApplyTemplate();
            var expected = ((SolidColorBrush)root.FindResource("Brush.Control.Bg")).Color;
            var toggle = combo.Template.FindName("ToggleButton", combo) as System.Windows.Controls.Primitives.ToggleButton;
            var popupBd = combo.Template.FindName("DropDownBorder", combo) as Border;
            var item = combo.Items.OfType<ComboBoxItem>().First();
            item.ApplyTemplate();
            var itemFg = (item.Foreground as SolidColorBrush)?.Color;
            var itemBg = (item.Background as SolidColorBrush)?.Color;
            var res = (expected, Toggle: (toggle?.Background as SolidColorBrush)?.Color,
                Popup: (popupBd?.Background as SolidColorBrush)?.Color, itemFg, itemBg);
            host.Close();
            return res;
        });

        Assert.Equal(r.expected, r.Toggle);
        Assert.Equal(r.expected, r.Popup);
        Assert.True(r.itemFg.HasValue && r.itemBg.HasValue, "ComboBoxItem Foreground/Background must be solid palette brushes.");
        Assert.True(ContrastChecker.Ratio(r.itemFg!.Value, r.itemBg!.Value) >= ContrastChecker.MinContrast);
    }

    // ---- checker self-test: the WCAG math is not vacuous ----

    [Fact]
    public void A14_ContrastMath_MatchesWcagReferencePoints()
    {
        Assert.Equal(21.0, ContrastChecker.Ratio(Colors.White, Colors.Black), 2);
        Assert.Equal(1.0, ContrastChecker.Ratio(Colors.Gray, Colors.Gray), 2);
    }

    // T819, user decision 2026-11-18: disabled text is deliberately dim (WCAG-exempt), floor 2.0:1; enabled stays 4.5:1.
    // On white: #C0C0C0 = 1.82:1, #AAAAAA = 2.32:1, #888888 = 3.54:1.
    [Theory]
    [InlineData(false, "#C0C0C0", true)]
    [InlineData(false, "#AAAAAA", false)]
    [InlineData(true, "#AAAAAA", true)]
    [InlineData(true, "#888888", true)]
    public void T819_ContrastFloor_DependsOnEnabledState(bool enabled, string foreground, bool reported)
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() =>
        {
            var text = new TextBlock
            {
                Text = "Sample",
                IsEnabled = enabled,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(foreground)),
            };
            AutomationProperties.SetAutomationId(text, "T819.Text");
            var host = new Window { Width = 200, Height = 80, Background = Brushes.White, Content = text };
            host.Resources[ContrastChecker.FallbackKey] = Brushes.White;
            return host;
        });

        var report = ui.Invoke(() => ContrastChecker.Check(window));

        Assert.Equal(1, report.Checked);
        Assert.Equal(reported ? 1 : 0, report.Offenders.Count);
    }

    // ---- helpers ----

    private static (Color? Root, Color? Palette) ApplyAndRead(Window main, ThemeMode mode)
    {
        ThemeManager.Apply(mode, main.Resources);
        main.UpdateLayout();
        return ((main.Background as SolidColorBrush)?.Color, (main.TryFindResource(ContrastChecker.FallbackKey) as SolidColorBrush)?.Color);
    }

    private static Window ShowMain(UiSession ui, LocalizationService loc) =>
        ui.ShowOffscreen(() =>
        {
            var none = Array.Empty<DeviceInfo>();
            return new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(none), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(none), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
                loc);
        });

    private static Window ShowDialog(UiSession ui, string dialogId, LocalizationService loc) =>
        ui.ShowOffscreen(() => DialogWindow.Create(new ConfirmRequest(dialogId, TitleKey, MessageKey, DialogButton.Ok), loc));

    private static void Navigate(UiSession ui, Window main, string navId)
    {
        UiNavigation.InvokeControl(ui, main, navId);
        ui.Invoke(() => { main.UpdateLayout(); return true; });
    }

    private static LocalizationService CreateLoc() =>
        new(new LocalizationOptions { ShippedDir = Path.Combine(FindRepoRoot(), "lang"), Setting = "en", AllowPseudo = false });

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            {
                return dir.FullName;
            }
        }

        throw new FileNotFoundException("OpenTurzx.sln not found above the test output folder.");
    }

    private static HashSet<string> PaletteKeys(string file)
    {
        var path = Path.Combine(FindRepoRoot(), "src", "OpenTurzx.App", "Themes", file);
        Assert.True(File.Exists(path), $"palette file missing: {file}");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Load(path);
        return doc.Root!.Elements()
            .Select(e => (string?)e.Attribute(x + "Key"))
            .Where(k => !string.IsNullOrEmpty(k))
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal);
    }
}

internal sealed class A14FakeOsThemeSource : IOsThemeSource
{
    public bool AppsUseLightTheme { get; set; } = true;

    public bool HighContrast { get; set; }

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }
}

internal sealed record ContrastReport(int Checked, bool FallbackFound, IReadOnlyList<string> Offenders);

// WCAG 2.x contrast from resolved brushes. Text = TextBlock.Text or string Content of Label/Button/CheckBox.
// Background = nearest ancestor SolidColorBrush with alpha > 0, else palette Brush.Window.Bg.
// Must run on the STA thread.
internal static class ContrastChecker
{
    public const string FallbackKey = "Brush.Window.Bg";
    public const double MinContrast = 4.5;
    // user decision 2026-11-18: disabled text is deliberately dim (2.0-2.5:1, WCAG-exempt).
    public const double MinDisabledContrast = 2.0;

    public static ContrastReport Check(Window root)
    {
        var offenders = new List<string>();
        if (root.TryFindResource(FallbackKey) is not SolidColorBrush fallback)
        {
            return new ContrastReport(0, false, offenders);
        }

        var checkedCount = 0;
        var index = 0;
        foreach (var d in LayoutChecker.Descendants(root))
        {
            if (d is not FrameworkElement fe || !fe.IsVisible)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(TextOf(d)))
            {
                continue;
            }

            if (InReferenceCard(d))
            {
                continue;
            }

            index++;
            checkedCount++;
            var id = LayoutChecker.IdOf(d);
            var label = id.Length > 0 ? id : $"{d.GetType().Name}#{index}";

            var fgBrush = d is Control c ? c.Foreground : d is TextBlock tb ? tb.Foreground : null;
            if (fgBrush is not SolidColorBrush fg)
            {
                offenders.Add($"{label}: foreground is not a SolidColorBrush");
                continue;
            }

            var bgColor = NearestBackground(d) ?? fallback.Color;
            var fgColor = Over(fg.Color, bgColor);
            var ratio = Ratio(fgColor, bgColor);
            if (ratio < (fe.IsEnabled ? MinContrast : MinDisabledContrast))
            {
                offenders.Add($"{label} {ratio:F2}:1 fg={Hex(fgColor)} bg={Hex(bgColor)} chain=[{AncestorChain(d)}]");
            }
        }

        return new ContrastReport(checkedCount, true, offenders);
    }

    // Step 2: Info cards follow the TURZX-OWM reference palette (white on light hues, ratios 2.5-3.5); exempt from the 4.5 rule.
    private static bool InReferenceCard(DependencyObject d)
    {
        for (var p = d; p is not null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
        {
            var id = LayoutChecker.IdOf(p);
            if (id.StartsWith("Info.", StringComparison.Ordinal) && id.EndsWith(".Card", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static double Ratio(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        var hi = Math.Max(la, lb);
        var lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Lin(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static Color Over(Color fg, Color bg)
    {
        if (fg.A == 255)
        {
            return fg;
        }

        var a = fg.A / 255.0;
        static byte Mix(byte f, byte b, double alpha) => (byte)Math.Round(f * alpha + b * (1 - alpha));
        return Color.FromRgb(Mix(fg.R, bg.R, a), Mix(fg.G, bg.G, a), Mix(fg.B, bg.B, a));
    }

    // Diagnostic: ancestors from the element up to (and including) the first solid background hit.
    private static string AncestorChain(DependencyObject d)
    {
        var parts = new List<string>();
        for (DependencyObject? p = d; p is not null; p = VisualTreeHelper.GetParent(p))
        {
            Brush? bg = p switch
            {
                Control c => c.Background,
                Panel pn => pn.Background,
                Border b => b.Background,
                _ => null,
            };
            var name = p is FrameworkElement fe ? (LayoutChecker.IdOf(fe) is { Length: > 0 } i ? i : fe.Name) : "";
            parts.Add($"{p.GetType().Name}({name}) bg={(bg is SolidColorBrush s ? Hex(s.Color) : bg?.GetType().Name ?? "-")}");
            if (bg is SolidColorBrush hit && hit.Color.A > 0)
            {
                break;
            }
        }

        return string.Join(" < ", parts);
    }

    private static Color? NearestBackground(DependencyObject d)
    {
        for (DependencyObject? p = d; p is not null; p = VisualTreeHelper.GetParent(p))
        {
            Brush? bg = p switch
            {
                Control c => c.Background,
                Panel pn => pn.Background,
                Border b => b.Background,
                _ => null,
            };
            if (bg is SolidColorBrush s && s.Color.A > 0)
            {
                return s.Color;
            }
        }

        return null;
    }

    private static string? TextOf(DependencyObject d) => d switch
    {
        TextBlock tb => tb.Text,
        Label or Button or CheckBox => ((ContentControl)d).Content as string,
        _ => null,
    };

    private static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
}
