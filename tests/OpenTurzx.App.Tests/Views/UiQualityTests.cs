// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// RED tests for branch fix/ui-quality. Spec: S09 2.2 (contrast), S09 labels/text carriers, A25 names; S10 keys.
// Tier-1 harness: off-screen non-activating windows on UiSession STA thread, WPF visual/automation trees only.
// No input emulation, no screen capture. Each test reports offenders in its assertion message.
[Collection("Views")]
public class UiQualityTests
{
    private static readonly string[] DevDetailIds =
    {
        "DevDetail.Name",
        "DevDetail.Brightness",
        "DevDetail.Sleep.Enabled",
        "DevDetail.Sleep.Delay",
        "DevDetail.Display.Rotation",
        "DevDetail.Display.StartMode",
        "DevDetail.Display.OfflineMode",
        "DevDetail.Theme.Active",
        "DevDetail.Schedule",
    };

    private static readonly string[] SettingsRequiredCombos = { "Set.Sensors.Netcard" }; // S33: language moved to WeatherWindow

    // Literal key references in App/ViewModels source and XAML. Prefixes are namespaces that never hold app settings keys.
    private static readonly Regex KeyLiteral = new(
        "\"((?:dlg|dev|banner|thm|wx|tray|set|nav|about|fps\\.status)\\.[A-Za-z0-9_.\\-]*[A-Za-z0-9])\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ---- Test 1: labels ----

    [Fact]
    public void Set_DevDetail_Wx_Inputs_Have_Visible_Labels()
    {
        using var ui = new UiSession();
        var loc = CreateLoc();
        var main = ShowMain(ui, ConnectedDevices(), loc);
        var offenders = new List<string>();
        var checkedCount = 0;

        Navigate(ui, main, "Nav.Settings");
        var settings = ui.Invoke(() => UnlabeledInputs(main));
        checkedCount += settings.Checked;
        offenders.AddRange(settings.Offenders.Select(o => "Settings:" + o));

        Navigate(ui, main, "Nav.Device");
        var device = ui.Invoke(() => UnlabeledInputs(main));
        checkedCount += device.Checked;
        offenders.AddRange(device.Offenders.Select(o => "Device:" + o));

        var weather = ui.ShowOffscreen(() => new WeatherWindow(
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()), loc));
        var wx = ui.Invoke(() => UnlabeledInputs(weather));
        checkedCount += wx.Checked;
        offenders.AddRange(wx.Offenders.Select(o => "Wx:" + o));

        Assert.True(checkedCount > 0, "Vacuous: no visible Set.*/DevDetail.*/Wx.* input controls were checked.");
        Assert.True(offenders.Count == 0, "Visible inputs without a visible label (Label.Target or AutomationProperties.LabeledBy): " + string.Join(", ", offenders));
    }

    // ---- Test 2a: static key coverage ----

    [Fact]
    public void Lang_Keys_Referenced_In_Source_Exist_In_En_Json()
    {
        var root = RepoRoot();
        var en = EnKeys();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var refs = 0;

        var files = new[] { "src/OpenTurzx.App", "src/OpenTurzx.App.ViewModels" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var file in files)
        {
            foreach (Match m in KeyLiteral.Matches(File.ReadAllText(file)))
            {
                refs++;
                var key = m.Groups[1].Value;
                if (!en.Contains(key))
                {
                    missing.Add(key + " (" + Path.GetFileName(file) + ")");
                }
            }
        }

        // Dynamic keys: DeviceRowViewModel builds "dev.state." + enum name; every DeviceConnectionState must resolve.
        foreach (var state in Enum.GetValues<DeviceConnectionState>())
        {
            var key = new DeviceRowViewModel(new DeviceInfo("dev-x", "x", state, 0)).StateKey;
            refs++;
            if (!en.Contains(key))
            {
                missing.Add(key + " (DeviceRowViewModel, state " + state + ")");
            }
        }

        Assert.True(refs > 0, "Vacuous: no lang key references were scanned.");
        Assert.True(missing.Count == 0, "Lang keys referenced but missing from lang/en.json: " + string.Join(", ", missing));
    }

    // ---- Test 2b: rendered raw-key placeholders on each page ----

    [Fact]
    public void Rendered_Pages_And_Banner_Show_No_Raw_Key_Placeholders()
    {
        using var ui = new UiSession();
        var loc = CreateLoc();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var main = ShowMain(ui, ConnectedDevices(), loc, banners);
        var perPage = new Dictionary<string, List<string>>();
        var visibleTexts = 0;

        foreach (var (page, navId) in new[] { ("Info", "Nav.Info"), ("Device", "Nav.Device"), ("Settings", "Nav.Settings"),  })
        {
            Navigate(ui, main, navId);
            var found = ui.Invoke(() => RawKeyTexts(main));
            visibleTexts += found.Visible;
            perPage[page] = found.Raw;
        }

        Navigate(ui, main, "Nav.Device");
        ui.Invoke(() =>
        {
            banners.Post("Update", "banner.update.found", null);
            main.UpdateLayout();
            return true;
        });
        var banner = ui.Invoke(() => RawKeyTexts(main));
        visibleTexts += banner.Visible;
        perPage["Banner"] = banner.Raw;

        Assert.True(visibleTexts > 0, "Vacuous: no visible TextBlock/Label/Button text was inspected.");
        var offenders = perPage.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key + ": " + string.Join(" | ", kv.Value)).ToList();
        Assert.True(offenders.Count == 0, "Raw key placeholders rendered: " + string.Join("; ", offenders));
    }

    // ---- Test 3: combo selected values ----

    [Fact]
    public void Settings_Combos_Show_A_Selected_Value_For_Default_Settings()
    {
        using var ui = new UiSession();
        var loc = CreateLoc();
        var main = ShowMain(ui, ConnectedDevices(), loc);
        Navigate(ui, main, "Nav.Settings");

        var combos = ui.Invoke(() =>
        {
            main.UpdateLayout();
            return LayoutChecker.Descendants(main).OfType<ComboBox>()
                .Where(c => c.IsVisible && LayoutChecker.IdOf(c).StartsWith("Set.", StringComparison.Ordinal))
                .Select(c => (Id: LayoutChecker.IdOf(c), Text: SelectedText(c), c.SelectedIndex))
                .ToList();
        });

        foreach (var required in SettingsRequiredCombos)
        {
            Assert.Contains(combos, c => c.Id == required);
        }

        // Set.Weather.CityList holds city-search results; it is empty until a search runs.
        var empty = combos.Where(c => c.Id != "Set.Weather.CityList" && string.IsNullOrWhiteSpace(c.Text)).Select(c => c.Id + " (SelectedIndex " + c.SelectedIndex + ")").ToList();
        Assert.True(empty.Count == 0, "Settings combos with no selected value shown: " + string.Join(", ", empty));
    }

    // ---- Test 4: dark-mode contrast of device-row name and state ----

    [Fact]
    public void Dark_Device_Row_Name_And_State_Meet_Contrast_4_5()
    {
        using var ui = new UiSession();
        var loc = CreateLoc();
        var main = ShowMain(ui, ConnectedDevices(), loc);
        ui.Invoke(() => { ThemeManager.Apply(ThemeMode.Dark, main.Resources); return true; });
        Navigate(ui, main, "Nav.Device");

        var stateText = loc.Get("dev.state.connected");
        var m = ui.Invoke(() =>
        {
            main.UpdateLayout();
            var texts = LayoutChecker.Descendants(main).OfType<TextBlock>().Where(t => t.IsVisible).ToList();
            var name = texts.FirstOrDefault(t => t.Text == "Panel A");
            var state = texts.FirstOrDefault(t => t.Text == stateText);
            return (
                NameFound: name is not null,
                NameRatio: name is null ? 0 : ContrastFor(name, main),
                NameDesc: name is null ? "not found" : Describe(name, main),
                StateFound: state is not null,
                StateRatio: state is null ? 0 : ContrastFor(state, main),
                StateDesc: state is null ? "not found" : Describe(state, main));
        });

        Assert.True(m.NameFound, "Device-row name TextBlock 'Panel A' not found on Device page.");
        Assert.True(m.StateFound, "Device-row state TextBlock '" + stateText + "' not found on Device page.");
        Assert.True(m.NameRatio >= 4.5, $"Dark device-row name contrast {m.NameRatio:F2}:1 < 4.5:1 ({m.NameDesc}).");
        Assert.True(m.StateRatio >= 4.5, $"Dark device-row state contrast {m.StateRatio:F2}:1 < 4.5:1 ({m.StateDesc}).");
    }

    // ---- Test 5: DevDetail reachability at min size ----

    [Fact]
    public void DevDetail_Controls_Are_Reachable_At_Min_Size()
    {
        using var ui = new UiSession();
        var loc = CreateLoc();
        var main = ShowMain(ui, ConnectedDevices(), loc);
        Navigate(ui, main, "Nav.Device");

        var result = ui.Invoke(() =>
        {
            main.UpdateLayout();
            var registered = LayoutChecker.Registered(main).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            var report = LayoutChecker.Check(main, checkTargets: false);
            var missing = DevDetailIds.Where(id => !registered.Contains(id)).ToList();
            var violations = report.Violations.Where(v => v.Id.StartsWith("DevDetail.", StringComparison.Ordinal)).ToList();
            return (Missing: missing, Violations: violations, Checked: report.Checked, Width: main.ActualWidth, Height: main.ActualHeight);
        });

        Assert.True(result.Checked > 0, "Vacuous: layout checker visited no registered elements.");
        Assert.True(result.Missing.Count == 0, "DevDetail controls not visible at min size (" + result.Width + "x" + result.Height + "): " + string.Join(", ", result.Missing));
        Assert.True(result.Violations.Count == 0, "DevDetail controls unreachable (clipped, not in a ScrollViewer): " + LayoutChecker.Describe(result.Violations));
    }

    // ---- Test 6: root content fills client area ----

    [Fact]
    public void Main_Root_Content_Fills_Client_Area_Without_Unpainted_Strip()
    {
        using var ui = new UiSession();
        var loc = CreateLoc();
        var main = ShowMain(ui, ConnectedDevices(), loc);

        var r = ui.Invoke(() =>
        {
            main.UpdateLayout();
            var content = main.Content as FrameworkElement;
            var presenter = LayoutChecker.Descendants(main).OfType<ContentPresenter>()
                .FirstOrDefault(cp => ReferenceEquals(cp.Content, content));
            var rootBrush = main.Background as SolidColorBrush;
            var contentBrush = (content as Control)?.Background as SolidColorBrush ?? (content as Panel)?.Background as SolidColorBrush
                ?? (content as Border)?.Background as SolidColorBrush;
            var alpha = rootBrush?.Color.A ?? 0;
            if (alpha == 0) alpha = contentBrush?.Color.A ?? 0;
            return (
                ContentFound: content is not null,
                PresenterFound: presenter is not null,
                ContentH: content?.ActualHeight ?? -1,
                ClientH: presenter?.ActualHeight ?? -1,
                ContentW: content?.ActualWidth ?? -1,
                ClientW: presenter?.ActualWidth ?? -1,
                Alpha: alpha);
        });

        Assert.True(r.ContentFound && r.PresenterFound, "Main window content or its window ContentPresenter not found.");
        Assert.True(r.ClientH > 0 && r.ClientW > 0, "Vacuous: client area has no size.");
        Assert.True(Math.Abs(r.ContentH - r.ClientH) <= 1.0,
            $"Root content height {r.ContentH:F1} differs from client height {r.ClientH:F1} by more than 1 DIP (unpainted strip).");
        Assert.True(Math.Abs(r.ContentW - r.ClientW) <= 1.0,
            $"Root content width {r.ContentW:F1} differs from client width {r.ClientW:F1} by more than 1 DIP.");
        Assert.True(r.Alpha > 0, "Main window root Background resolves to transparent (no painted root background).");
    }

    // ---- UI quality pass 2: real composition (SettingsStoreAdapter defaults, real VMs, Dark palette) ----

    private static readonly string[] SettingsComboIds =
    {
        "Set.Sensors.Netcard", "Set.Sensors.CpuTemp", "Set.Sensors.CpuUsage",
    };

    private static readonly string[] SettingsTextIds = { "Set.General.AutostartDelay" };

    private static readonly string[] DevDetailComboIds =
    {
        "DevDetail.Display.StartMode", "DevDetail.Display.OfflineMode", "DevDetail.Theme.Active",
    };

    private static Window ShowRealMain(UiSession ui, ThemeMode mode, LocalizationService loc)
    {
        var dir = Path.Combine(Path.GetTempPath(), "otowm-p2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var devices = ConnectedDevices();
        return ui.ShowOffscreen(() =>
        {
            var dialogs = new FakeDialogService();
            var list = new DeviceListViewModel(devices, dialogs);
            list.Select(0);
            var store = new SettingsStoreAdapter(new OpenTurzx.Core.Settings.SettingsStore(dir));
            var window = new MainWindow(
                list,
                new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Aurora", "Neon"), dialogs),
                new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), store, dialogs),
                new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z")),
                loc);
            ThemeManager.Apply(mode, window.Resources);
            return window;
        });
    }

    // Text the user actually sees in the closed combo: first non-empty TextBlock under the selection-box ContentPresenter.
    private static string ShownComboText(ComboBox c)
    {
        var site = LayoutChecker.Descendants(c).OfType<ContentPresenter>().FirstOrDefault(p => p.Name == "ContentSite");
        if (site is null) return c.Text ?? string.Empty;
        foreach (var tb in LayoutChecker.Descendants(site).OfType<TextBlock>())
        {
            if (!string.IsNullOrWhiteSpace(tb.Text)) return tb.Text;
        }

        return string.Empty;
    }

    private static List<T> ById<T>(Window w, IEnumerable<string> ids) where T : FrameworkElement
    {
        var all = LayoutChecker.Descendants(w).OfType<T>().ToList();
        return ids.Select(id => all.FirstOrDefault(e => LayoutChecker.IdOf(e) == id)
            ?? throw new InvalidOperationException("Control not found: " + id)).ToList();
    }

    [Fact]
    public void Real_Settings_Combos_And_Defaults_Show_Values()
    {
        using var ui = new UiSession();
        var main = ShowRealMain(ui, ThemeMode.Dark, CreateLoc());
        Navigate(ui, main, "Nav.Settings");
        var r = ui.Invoke(() =>
        {
            main.UpdateLayout();
            var combos = ById<ComboBox>(main, SettingsComboIds);
            var texts = ById<TextBox>(main, SettingsTextIds);
            return (Combos: combos.Where(c => c.Items.Count == 0 || ShownComboText(c).Length == 0).Select(LayoutChecker.IdOf).ToList(),
                    Texts: texts.Where(t => t.Text.Length == 0).Select(LayoutChecker.IdOf).ToList(), N: combos.Count + texts.Count);
        });
        Assert.Equal(SettingsComboIds.Length + SettingsTextIds.Length, r.N);
        Assert.True(r.Combos.Count == 0, "Settings combos empty or without items: " + string.Join(", ", r.Combos));
        Assert.True(r.Texts.Count == 0, "Settings text boxes empty: " + string.Join(", ", r.Texts));
        // SC-6 / S09 SC2: the Playback section and its controls are gone (Set.Index.Playback renamed Library).
        var playbackIds = ui.Invoke(() => LayoutChecker.Descendants(main).Select(LayoutChecker.IdOf)
            .Where(id => id.StartsWith("Set.Playback.") || id == "Set.Index.Playback").ToList());
        Assert.Empty(playbackIds);
    }

    [Fact]
    public void Real_DevDetail_Combos_And_Sleep_Delay_Show_Values()
    {
        using var ui = new UiSession();
        var main = ShowRealMain(ui, ThemeMode.Dark, CreateLoc());
        Navigate(ui, main, "Nav.Device");
        var r = ui.Invoke(() =>
        {
            main.UpdateLayout();
            var combos = ById<ComboBox>(main, DevDetailComboIds);
            var delay = ById<TextBox>(main, new[] { "DevDetail.Sleep.Delay" })[0];
            return (Combos: combos.Where(c => c.Items.Count == 0 || ShownComboText(c).Length == 0).Select(LayoutChecker.IdOf).ToList(),
                    DelayEmpty: delay.Text.Length == 0);
        });
        Assert.True(r.Combos.Count == 0, "DevDetail combos empty or without items: " + string.Join(", ", r.Combos));
        Assert.False(r.DelayEmpty, "DevDetail.Sleep.Delay is empty.");
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Settings_Expander_Headers_Have_AA_Contrast(ThemeMode mode)
    {
        using var ui = new UiSession();
        var main = ShowRealMain(ui, mode, CreateLoc());
        Navigate(ui, main, "Nav.Settings");
        var r = ui.Invoke(() =>
        {
            main.UpdateLayout();
            var offenders = new List<string>();
            var n = 0;
            // S21: Expander headers were replaced by Regular (90eee22) section/field labels (Tag LblCol) on the settings canvas.
            var view = LayoutChecker.Descendants(main).OfType<SettingsView>().First();
            foreach (var tb in LayoutChecker.Descendants(view).OfType<TextBlock>().Where(t => t.Text.Length > 0 && t.IsVisible && Equals(t.Tag, "LblCol")))
            {
                n++;
                var fg = (tb.Foreground as SolidColorBrush)?.Color ?? Colors.Transparent;
                var bg = BackgroundOf(tb, main);
                if (Ratio(fg, bg) < 4.5) offenders.Add($"'{tb.Text}' fg {fg} bg {bg}");
            }

            return (N: n, Offenders: offenders);
        });
        Assert.True(r.N >= 7, "Vacuous: section header texts found " + r.N);
        Assert.True(r.Offenders.Count == 0, "Expander headers below 4.5:1: " + string.Join("; ", r.Offenders));
    }

    // ---- helpers ----

    private static (int Checked, List<string> Offenders) UnlabeledInputs(Window root)
    {
        var all = LayoutChecker.Descendants(root).ToList();
        var labels = all.OfType<Label>().ToList();
        var inputs = all.OfType<FrameworkElement>()
            .Where(fe => (fe is TextBox || fe is ComboBox || fe is Slider) && fe.IsVisible && IsRegisteredId(LayoutChecker.IdOf(fe)))
            .ToList();
        var offenders = inputs.Where(el => !HasVisibleLabel(el, labels)).Select(LayoutChecker.IdOf).ToList();
        return (inputs.Count, offenders);
    }

    private static bool IsRegisteredId(string id) =>
        id.StartsWith("Set.", StringComparison.Ordinal) || id.StartsWith("DevDetail.", StringComparison.Ordinal) || id.StartsWith("Wx.", StringComparison.Ordinal);

    private static bool HasVisibleLabel(FrameworkElement el, List<Label> labels)
    {
        if (labels.Any(l => ReferenceEquals(l.Target, el) && l.IsVisible && HasText(l.Content)))
        {
            return true;
        }

        if (AutomationProperties.GetLabeledBy(el) is FrameworkElement by && by.IsVisible && HasText(by))
        {
            return true;
        }

        // S21 canvas: a visible TextBlock whose text equals the input's localized AutomationProperties.Name.
        var name = AutomationProperties.GetName(el);
        return !string.IsNullOrWhiteSpace(name) && LayoutChecker.Descendants(Window.GetWindow(el)).OfType<TextBlock>()
            .Any(t => t.IsVisible && t.Text == name);
    }

    private static bool HasText(object? content) => content switch
    {
        string s => !string.IsNullOrWhiteSpace(s),
        TextBlock tb => !string.IsNullOrWhiteSpace(tb.Text),
        Label lb => HasText(lb.Content),
        _ => false,
    };

    private static (int Visible, List<string> Raw) RawKeyTexts(Window root)
    {
        var raw = new List<string>();
        var visible = 0;
        foreach (var d in LayoutChecker.Descendants(root))
        {
            if (d is UIElement ue && !ue.IsVisible)
            {
                continue;
            }

            string? text = d switch
            {
                TextBlock tb => tb.Text,
                Label lb => lb.Content as string,
                Button bt => bt.Content as string,
                _ => null,
            };
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            visible++;
            if (text.StartsWith("[!", StringComparison.Ordinal))
            {
                raw.Add(text);
            }
        }

        return (visible, raw);
    }

    private static string SelectedText(ComboBox c) => c.SelectedItem switch
    {
        ComboBoxItem item => item.Content?.ToString() ?? string.Empty,
        null => c.Text ?? string.Empty,
        var other => other.ToString() ?? string.Empty,
    };

    private static double ContrastFor(TextBlock tb, Window root)
    {
        var fg = (tb.Foreground as SolidColorBrush)?.Color ?? throw new InvalidOperationException("Foreground is not a SolidColorBrush.");
        var bg = BackgroundOf(tb, root);
        return Ratio(fg, bg);
    }

    private static string Describe(TextBlock tb, Window root)
    {
        var fg = (tb.Foreground as SolidColorBrush)?.Color;
        var bg = BackgroundOf(tb, root);
        return $"text '{tb.Text}', fg {fg}, bg {bg}";
    }

    private static Color BackgroundOf(DependencyObject start, Window root)
    {
        var bg = Colors.Transparent;
        for (DependencyObject? p = start; p is not null && bg.A == 0; p = VisualTreeHelper.GetParent(p))
        {
            bg = p switch
            {
                Control c when c.Background is SolidColorBrush cb => cb.Color,
                Border b when b.Background is SolidColorBrush bb => bb.Color,
                Panel pn when pn.Background is SolidColorBrush pb => pb.Color,
                _ => Colors.Transparent,
            };
        }

        if (bg.A == 0 && root.Background is SolidColorBrush rb)
        {
            bg = rb.Color;
        }

        return bg;
    }

    // WCAG 2.x contrast ratio over sRGB relative luminance (alpha ignored).
    private static double Ratio(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    // ---- UI quality pass 3: combo selection text visible + opaque themed roots ----

    private static readonly string[] ClosedComboIds =
    {
        "DevDetail.Display.StartMode", "DevDetail.Display.OfflineMode", "DevDetail.Theme.Active",
        "Set.Sensors.Netcard", "Set.Sensors.CpuTemp", "Set.Sensors.CpuUsage",
    };

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Closed_Combos_Show_Visible_High_Contrast_Selection_Text(ThemeMode mode)
    {
        using var ui = new UiSession();
        var main = ShowRealMain(ui, mode, CreateLoc());
        var offenders = new List<string>();
        var n = 0;
        foreach (var page in new[] { "Nav.Device", "Nav.Settings" })
        {
            Navigate(ui, main, page);
            var r = ui.Invoke(() =>
            {
                main.UpdateLayout();
                var res = new List<string>();
                var count = 0;
                foreach (var c in LayoutChecker.Descendants(main).OfType<ComboBox>()
                             .Where(c => c.IsVisible && ClosedComboIds.Contains(LayoutChecker.IdOf(c))))
                {
                    count++;
                    var id = LayoutChecker.IdOf(c);
                    var site = LayoutChecker.Descendants(c).OfType<ContentPresenter>().FirstOrDefault(p => p.Name == "ContentSite");
                    if (site is null || site.Content is null || !ReferenceEquals(site.Content, c.SelectionBoxItem)) { res.Add(id + ": ContentSite.Content != SelectionBoxItem"); continue; }
                    var tb = LayoutChecker.Descendants(site).OfType<TextBlock>().FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Text));
                    if (tb is null || !tb.IsVisible || tb.ActualWidth <= 0) { res.Add(id + ": no visible TextBlock"); continue; }
                    if (tb.Foreground is not SolidColorBrush) { res.Add(id + ": foreground not solid"); continue; }
                    if (ContrastFor(tb, main) < 4.5) res.Add(id + ": low contrast " + Describe(tb, main));
                    if (!TextPixelsVisible(c, site, tb, main)) res.Add(id + ": selection text not painted (covered): " + tb.Text);
                }

                return (res, count);
            });
            offenders.AddRange(r.res);
            n += r.count;
        }

        Assert.True(n >= ClosedComboIds.Length, $"Vacuous: only {n} of {ClosedComboIds.Length} combos checked.");
        Assert.True(offenders.Count == 0, mode + ": " + string.Join("; ", offenders));
    }

    // Renders the combo and requires pixels inside the text area that differ clearly from the face background.
    private static bool TextPixelsVisible(ComboBox c, ContentPresenter site, TextBlock tb, Window root)
    {
        var w = (int)Math.Ceiling(c.ActualWidth);
        var h = (int)Math.Ceiling(c.ActualHeight);
        if (w <= 0 || h <= 0) return false;
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new VisualBrush(c), null, new Rect(0, 0, w, h));
        }

        bmp.Render(dv);
        var origin = tb.TransformToAncestor(c).Transform(new Point(0, 0));
        var x0 = Math.Max(0, (int)origin.X);
        var y0 = Math.Max(0, (int)origin.Y);
        var tw = Math.Min((int)Math.Ceiling(tb.ActualWidth), w - x0);
        var th = Math.Min((int)Math.Ceiling(tb.ActualHeight), h - y0);
        if (tw <= 0 || th <= 0) return false;
        var buf = new byte[tw * th * 4];
        bmp.CopyPixels(new Int32Rect(x0, y0, tw, th), buf, tw * 4, 0);
        var bg = BackgroundOf(c, root);
        var hits = 0;
        for (var i = 0; i < buf.Length; i += 4)
        {
            var d = Math.Abs(buf[i] - bg.B) + Math.Abs(buf[i + 1] - bg.G) + Math.Abs(buf[i + 2] - bg.R);
            if (d > 150) hits++;
        }

        return hits >= 5;
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Window_And_View_Roots_Have_Opaque_Window_Bg(ThemeMode mode)
    {
        using var ui = new UiSession();
        var main = ShowRealMain(ui, mode, CreateLoc());
        var offenders = ui.Invoke(() =>
        {
            main.UpdateLayout();
            var expected = ((SolidColorBrush)main.FindResource("Brush.Window.Bg")).Color;
            var res = new List<string>();
            void Check(string name, object? root)
            {
                var brush = root switch
                {
                    Panel p => p.Background,
                    Control c => c.Background,
                    Border b => b.Background,
                    _ => null,
                };
                if (brush is not SolidColorBrush sb || sb.Color.A != 255 || sb.Color != expected)
                    res.Add($"{name}: {(brush as SolidColorBrush)?.Color.ToString() ?? "null"} (expected {expected})");
            }

            Check("MainWindow.Content", main.Content);
            foreach (var view in new UserControl?[]
                     {
                         LayoutChecker.Descendants(main).OfType<SettingsView>().FirstOrDefault(),
                     })
            {
                if (view is null) res.Add("view missing");
                else Check(view.GetType().Name + ".Content", view.Content);
            }

            return res;
        });
        Assert.True(offenders.Count == 0, mode + ": " + string.Join("; ", offenders));
    }

    private static FakeDeviceSource ConnectedDevices() =>
        new(new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) });

    private static Window ShowMain(UiSession ui, FakeDeviceSource devices, LocalizationService loc, BannerViewModel? banners = null) =>
        ui.ShowOffscreen(() =>
        {
            var dialogs = new FakeDialogService();
            var list = new DeviceListViewModel(devices, dialogs);
            if (devices.Devices.Count > 0) list.Select(0);
            var window = new MainWindow(
                list,
                new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
                banners ?? new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z")),
                loc);
            if (window.MinWidth > 0) window.Width = window.MinWidth;
            if (window.MinHeight > 0) window.Height = window.MinHeight;
            return window;
        });

    private static void Navigate(UiSession ui, Window main, string navId)
    {
        UiNavigation.InvokeControl(ui, main, navId);
        ui.Invoke(() => { main.UpdateLayout(); return true; });
    }

    private sealed class SilentBalloonSink : IBalloonSink
    {
        public void Show(string kind, string text)
        {
        }
    }

    private static LocalizationService CreateLoc() =>
        new(new LocalizationOptions { ShippedDir = Path.Combine(RepoRoot(), "lang"), Setting = "en" });

    private static HashSet<string> EnKeys()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "lang", "en.json")));
        return doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")) && Directory.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App")))
            {
                return dir.FullName;
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }
}
