// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 A12 (pseudo-locale 200 %) and A13 (DPI sweep) + S10 L06 layout checker.
// Tier-1 harness: off-screen, non-activating windows on the UiSession STA thread. Pages are switched
// through UIA Invoke on the nav buttons; no input emulation, no screen capture.
//
// DPI emulation choice: WPF lays out in DIP and DPI only changes rendering, so the DPI case is
// emulated with LayoutTransform = ScaleTransform(s) on the root content inside a window sized
// 1140*s x 800*s (MainWindow fixed size, T24). The content therefore lays out at the minimum DIP size and renders s-times
// larger; clip and overlap are measured in rendered window space (TransformToAncestor, transform-aware).
// Target size (A13 >= 24 DIP) is measured on ActualWidth/ActualHeight, which ignore LayoutTransform.
// VisualTreeHelper.SetRootDpi is not used.
internal sealed record LayoutViolation(string Kind, string Id, string Detail);

internal sealed record LayoutReport(int Checked, IReadOnlyList<LayoutViolation> Violations);

// Reusable checker. Every method must run on the STA thread (inside UiSession.Invoke).
internal static class LayoutChecker
{
    public const double Tolerance = 1.0;
    public const double MinTargetDip = 24.0;

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child))
            {
                yield return d;
            }
        }
    }

    // Visible FrameworkElements with a non-empty AutomationId, excluding the root itself.
    public static IReadOnlyList<(FrameworkElement El, string Id)> Registered(Window root) =>
        Descendants(root)
            .OfType<FrameworkElement>()
            .Where(fe => fe.IsVisible && IdOf(fe).Length > 0)
            .Select(fe => (El: fe, Id: IdOf(fe)))
            .ToList();

    public static string IdOf(DependencyObject d) => AutomationProperties.GetAutomationId(d) ?? string.Empty;

    private static Rect BoundsIn(FrameworkElement el, Window root)
    {
        var local = new Rect(0, 0, el.ActualWidth, el.ActualHeight);
        if (ReferenceEquals(el, root))
        {
            return local;
        }

        return el.TransformToAncestor(root).TransformBounds(local);
    }

    // Nearest clipping ancestor: ScrollContentPresenter (horizontal axis only, vertical scrolling is by design),
    // a UIElement with ClipToBounds, or the window itself (full clip).
    private static (FrameworkElement? Clip, bool HorizontalOnly) NearestClip(DependencyObject el)
    {
        for (var p = VisualTreeHelper.GetParent(el); p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is ScrollContentPresenter scp)
            {
                return (scp, true);
            }

            if (p is Window w)
            {
                return (w, false);
            }

            if (p is UIElement ue && ue.ClipToBounds && p is FrameworkElement pf)
            {
                return (pf, false);
            }
        }

        return (null, false);
    }

    public static LayoutReport Check(Window root, bool checkTargets)
    {
        var regs = Registered(root);
        var sink = new List<LayoutViolation>();

        foreach (var (el, id) in regs)
        {
            CheckClip(root, el, id, sink);
        }

        CheckOverlaps(regs, sink);
        CheckNoHorizontalScroll(root, sink);

        if (checkTargets)
        {
            CheckTargets(regs, sink);
        }

        return new LayoutReport(regs.Count, sink);
    }

    private static void CheckClip(Window root, FrameworkElement el, string id, List<LayoutViolation> sink)
    {
        var (clip, horizontalOnly) = NearestClip(el);
        if (clip is null)
        {
            sink.Add(new LayoutViolation("Unbound", id, "no clipping ancestor (element not under window)"));
            return;
        }

        var b = BoundsIn(el, root);
        var c = BoundsIn(clip, root);
        var parts = new List<string>();
        if (b.Left < c.Left - Tolerance) parts.Add("left");
        if (b.Right > c.Right + Tolerance) parts.Add("right");
        if (!horizontalOnly && b.Top < c.Top - Tolerance) parts.Add("top");
        if (!horizontalOnly && b.Bottom > c.Bottom + Tolerance) parts.Add("bottom");

        if (parts.Count > 0)
        {
            var owner = clip is Window ? "window" : clip.GetType().Name;
            sink.Add(new LayoutViolation("Clip", id, $"outside {owner} on {string.Join(',', parts)}"));
        }
    }

    private static void CheckOverlaps(IReadOnlyList<(FrameworkElement El, string Id)> regs, List<LayoutViolation> sink)
    {
        for (var i = 0; i < regs.Count; i++)
        {
            for (var j = i + 1; j < regs.Count; j++)
            {
                var (a, idA) = regs[i];
                var (b, idB) = regs[j];
                if (!ReferenceEquals(VisualTreeHelper.GetParent(a), VisualTreeHelper.GetParent(b)))
                {
                    continue;
                }

                var ra = BoundsIn(a, RootOf(a));
                var rb = BoundsIn(b, RootOf(b));
                var ow = Math.Min(ra.Right, rb.Right) - Math.Max(ra.Left, rb.Left);
                var oh = Math.Min(ra.Bottom, rb.Bottom) - Math.Max(ra.Top, rb.Top);
                if (ow > Tolerance && oh > Tolerance)
                {
                    sink.Add(new LayoutViolation("Overlap", idA + " / " + idB, $"overlap {ow:F1}x{oh:F1} DIP"));
                }
            }
        }
    }

    private static Window RootOf(DependencyObject d)
    {
        DependencyObject? p = d;
        while (p is not null && p is not Window)
        {
            p = VisualTreeHelper.GetParent(p);
        }

        return (Window)p!;
    }

    private static void CheckNoHorizontalScroll(Window root, List<LayoutViolation> sink)
    {
        foreach (var d in Descendants(root))
        {
            if (d is ScrollViewer sv && sv.IsVisible && sv.ComputedHorizontalScrollBarVisibility == Visibility.Visible)
            {
                sink.Add(new LayoutViolation("HScroll", Named(sv, "ScrollViewer"), "horizontal ScrollBar visible"));
            }

            if (d is ScrollBar sb && sb.Orientation == Orientation.Horizontal && sb.IsVisible && sb.ActualWidth > 0)
            {
                sink.Add(new LayoutViolation("HScroll", Named(sb, "ScrollBar"), "horizontal ScrollBar visible"));
            }
        }
    }

    private static void CheckTargets(IReadOnlyList<(FrameworkElement El, string Id)> regs, List<LayoutViolation> sink)
    {
        foreach (var (el, id) in regs)
        {
            if (el is not (ButtonBase or Selector or TextBoxBase or RangeBase or PasswordBox))
            {
                continue;
            }

            if (el.ActualWidth < MinTargetDip || el.ActualHeight < MinTargetDip)
            {
                sink.Add(new LayoutViolation("Target", id, $"{el.ActualWidth:F1}x{el.ActualHeight:F1} DIP < {MinTargetDip:F0}"));
            }
        }
    }

    private static string Named(DependencyObject d, string fallback)
    {
        var id = IdOf(d);
        return id.Length > 0 ? id : fallback;
    }

    public static string Describe(IEnumerable<LayoutViolation> violations) =>
        string.Join("; ", violations.Select(v => $"{v.Kind}[{v.Id}] {v.Detail}"));
}

[Collection("Views")]
public class LayoutA12A13Tests
{
    private static readonly string[] PageNavIds = { "Nav.Info", "Nav.Device", "Nav.Settings" };
    private static readonly string[] DialogIds = { "Dlg.Confirm", "Dlg.Error" };
    private static readonly double[] DpiScales = { 1.0, 1.25, 1.5, 1.75, 2.0 };
    private const string TitleKey = "dlg.confirm.wxkey.title";
    private const string MessageKey = "dlg.confirm.wxkey.msg";

    public static IEnumerable<object[]> DpiPageCases() =>
        from s in DpiScales from p in PageNavIds select new object[] { s, p };

    public static IEnumerable<object[]> DpiDialogCases() =>
        from s in DpiScales from d in DialogIds select new object[] { s, d };

    // ---- Checker self-tests: prove the checker is not vacuous (each detects a planted defect) ----

    [Fact]
    public void Checker_SelfTest_DetectsClippedChild()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new Window
        {
            Width = 400,
            Height = 300,
            Content = new Border
            {
                ClipToBounds = true,
                Width = 50,
                Height = 50,
                Child = WithId(new Button { Width = 200, Height = 30, Content = "x" }, "Self.Clipped"),
            },
        });

        var report = ui.Invoke(() => LayoutChecker.Check(window, checkTargets: false));
        Assert.True(report.Checked > 0, "Checker visited no registered elements.");
        Assert.Contains(report.Violations, v => v.Kind == "Clip" && v.Id == "Self.Clipped");
    }

    [Fact]
    public void Checker_SelfTest_DetectsSiblingOverlap()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new Window
        {
            Width = 400,
            Height = 300,
            Content = new Grid
            {
                Children =
                {
                    WithId(new Button { Width = 100, Height = 30, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Content = "a" }, "Self.A"),
                    WithId(new Button { Width = 100, Height = 30, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Content = "b" }, "Self.B"),
                },
            },
        });

        var report = ui.Invoke(() => LayoutChecker.Check(window, checkTargets: false));
        Assert.True(report.Checked > 0, "Checker visited no registered elements.");
        Assert.Contains(report.Violations, v => v.Kind == "Overlap" && v.Id.Contains("Self.A") && v.Id.Contains("Self.B"));
    }

    [Fact]
    public void Checker_SelfTest_DetectsUndersizedTarget()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new Window
        {
            Width = 400,
            Height = 300,
            Content = WithId(new Button { Width = 20, Height = 20, Content = "s" }, "Self.Small"),
        });

        var report = ui.Invoke(() => LayoutChecker.Check(window, checkTargets: true));
        Assert.True(report.Checked > 0, "Checker visited no registered elements.");
        Assert.Contains(report.Violations, v => v.Kind == "Target" && v.Id == "Self.Small");
    }

    [Fact]
    public void Checker_SelfTest_DetectsHorizontalScrollBar()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new Window
        {
            Width = 400,
            Height = 300,
            Content = WithId(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
                Content = new TextBlock { Text = "scroll" },
            }, "Self.Scroll"),
        });

        var report = ui.Invoke(() => LayoutChecker.Check(window, checkTargets: false));
        Assert.True(report.Checked > 0, "Checker visited no registered elements.");
        Assert.Contains(report.Violations, v => v.Kind == "HScroll" && v.Id == "Self.Scroll");
    }

    // ---- S10 L06 / S09 A12: pseudo-locale x-pseudo-200 (+100 %) ----

    // Gate: the product must honour the x-pseudo-200 tag and wrap/lengthen values (S10 sec 3.3).
    // RED today: LocalizationService has no pseudo transform and falls back to en.
    [Fact]
    public void A12_PseudoTag_HonouredByLocalization_WrapsAndLengthens()
    {
        var pseudo = CreateLoc("x-pseudo-200");
        var english = CreateLoc("en");
        Assert.Equal("x-pseudo-200", pseudo.ResolvedTag);

        var value = pseudo.Get("nav.device.label");
        var source = english.Get("nav.device.label");
        Assert.StartsWith("[", value);
        Assert.EndsWith("]", value);
        Assert.True(value.Length >= 2 * source.Length, $"x-pseudo-200 length {value.Length} < 2x en length {source.Length}.");
    }

    [Theory]
    [InlineData("Nav.Device")]
    public void A12_Pseudo200_Page_AtMinWindowSize_NoClipOverlapOrHScroll(string navId)
    {
        var loc = CreateLoc("x-pseudo-200");
        Assert.Equal("x-pseudo-200", loc.ResolvedTag);

        using var ui = new UiSession();
        var main = ShowMain(ui, loc, 1.0);
        Navigate(ui, main, navId);
        var report = ui.Invoke(() => LayoutChecker.Check(main, checkTargets: false));
        AssertLayout(report, $"A12 {navId} x-pseudo-200 @1140x800");
    }

    [Theory]
    [InlineData("Dlg.Confirm")]
    [InlineData("Dlg.Error")]
    public void A12_Pseudo200_Dialog_AtMinWindowSize_NoClipOverlapOrHScroll(string dialogId)
    {
        var loc = CreateLoc("x-pseudo-200");
        Assert.Equal("x-pseudo-200", loc.ResolvedTag);

        using var ui = new UiSession();
        var dialog = ShowDialog(ui, dialogId, loc, 1.0);
        var report = ui.Invoke(() => LayoutChecker.Check(dialog, checkTargets: false));
        AssertLayout(report, $"A12 {dialogId} x-pseudo-200 @min");
    }

    // ---- S09 A13: DPI sweep 100/125/150/175/200 %, real en pack ----

    [Theory]
    [MemberData(nameof(DpiPageCases))]
    public void A13_Dpi_Page_NoClipOverlapHScroll_TargetsAtLeast24Dip(double scale, string navId)
    {
        var loc = CreateLoc("en");
        Assert.Equal("en", loc.ResolvedTag);

        using var ui = new UiSession();
        var main = ShowMain(ui, loc, scale);
        Navigate(ui, main, navId);
        var report = ui.Invoke(() => LayoutChecker.Check(main, checkTargets: true));
        AssertLayout(report, $"A13 {navId} @{scale * 100:F0}%");
    }

    [Theory]
    [MemberData(nameof(DpiDialogCases))]
    public void A13_Dpi_Dialog_NoClipOverlapHScroll_TargetsAtLeast24Dip(double scale, string dialogId)
    {
        var loc = CreateLoc("en");
        Assert.Equal("en", loc.ResolvedTag);

        using var ui = new UiSession();
        var dialog = ShowDialog(ui, dialogId, loc, scale);
        var report = ui.Invoke(() => LayoutChecker.Check(dialog, checkTargets: true));
        AssertLayout(report, $"A13 {dialogId} @{scale * 100:F0}%");
    }

    // ---- helpers ----

    private static void AssertLayout(LayoutReport report, string label)
    {
        Assert.True(report.Checked > 0, $"{label}: no registered visible elements were checked (vacuous run).");
        Assert.True(report.Violations.Count == 0, $"{label}: {LayoutChecker.Describe(report.Violations)}");
    }

    private static Window ShowMain(UiSession ui, LocalizationService loc, double scale) =>
        ui.ShowOffscreen(() =>
        {
            var none = Array.Empty<DeviceInfo>();
            var window = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(none), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(none), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
                loc);
            ApplyDpi(window, scale);
            return window;
        });

    private static Window ShowDialog(UiSession ui, string dialogId, LocalizationService loc, double scale) =>
        ui.ShowOffscreen(() =>
        {
            var window = DialogWindow.Create(new ConfirmRequest(dialogId, TitleKey, MessageKey, DialogButton.Ok), loc);
            ApplyDpi(window, scale);
            return window;
        });

    // Window size in DIP (MainWindow: fixed 1140x800; dialogs: MinWidth/MinHeight); scale > 1 grows the window and its finite MaxWidth/MaxHeight caps (as real DPI scaling does) and applies LayoutTransform to the root content.
    private static void ApplyDpi(Window window, double scale)
    {
        if (scale != 1.0)
        {
            // Caps first, so that Width/Height below are not clamped.
            if (!double.IsInfinity(window.MaxWidth)) window.MaxWidth *= scale;
            if (!double.IsInfinity(window.MaxHeight)) window.MaxHeight *= scale;
        }

        if (window is MainWindow)
        {
            window.Width = 1140 * scale;
            window.Height = 800 * scale;
        }
        else if (window.SizeToContent == SizeToContent.Manual)
        {
            if (window.MinWidth > 0) window.Width = window.MinWidth * scale;
            if (window.MinHeight > 0) window.Height = window.MinHeight * scale;
        }

        if (scale != 1.0 && window.Content is FrameworkElement content)
        {
            content.LayoutTransform = new ScaleTransform(scale, scale);
        }
    }

    private static void Navigate(UiSession ui, Window main, string navId)
    {
        UiNavigation.InvokeControl(ui, main, navId);
        ui.Invoke(() => { main.UpdateLayout(); return true; });
    }

    private static void Run(UiSession ui, Action work) =>
        ui.Invoke(() =>
        {
            work();
            return true;
        });

    private static T WithId<T>(T element, string id) where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(element, id);
        return element;
    }

    private static LocalizationService CreateLoc(string setting) =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = setting, AllowPseudo = setting.StartsWith("x-pseudo", StringComparison.Ordinal) });

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "lang", "en.json");
            if (File.Exists(candidate))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    // ---- T21 iteration 2 (SettingsView.xaml lines 123-152): checkbox crop + XAML-default guard ----
    private static List<T> FindAll<T>(DependencyObject root, Func<T, bool> pick) where T : DependencyObject
    {
        var found = new List<T>();
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is T t && pick(t)) found.Add(t);
            var n = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(node) : 0;
            for (var i = 0; i < n; i++) stack.Push(VisualTreeHelper.GetChild(node, i));
        }

        return found;
    }

    private static string IdOf(DependencyObject d) => AutomationProperties.GetAutomationId(d);

    public static IEnumerable<object[]> ShippedLanguages() =>
        Directory.GetFiles(FindRepoLangDir(), "*.json").Select(Path.GetFileNameWithoutExtension)
            .Where(t => !t!.StartsWith("x-", StringComparison.Ordinal)).Select(t => new object[] { t! });

    // Settings has fixed-width columns: every shipped language must fit, an artificial 200 % text need not.
    [Theory]
    [MemberData(nameof(ShippedLanguages))]
    public void A12_Settings_EveryLanguage_FitsAtMinWindowSize_AndCheckBoxesAreNotCropped(string tag)
    {
        var loc = CreateLoc(tag);
        Assert.Equal(tag, loc.ResolvedTag);
        using var ui = new UiSession();
        var main = ShowMain(ui, loc, 1.0);
        Navigate(ui, main, "Nav.Settings");
        AssertLayout(ui.Invoke(() => LayoutChecker.Check(main, checkTargets: false)), $"A12 Nav.Settings {tag} @1140x800");
        var problems = ui.Invoke(() =>
        {
            var list = new List<string>();
            var boxes = FindAll<CheckBox>(main, c => IdOf(c).Length > 0 && c.IsVisible);
            Assert.True(boxes.Count >= 6, $"Expected >= 6 Settings checkboxes, found {boxes.Count}.");
            foreach (var cb in boxes)
            {
                foreach (var tb in FindAll<TextBlock>(cb, _ => true))
                {
                    // ActualWidth is rounded to whole pixels: without 1 px more a one-line text wraps here only.
                    tb.Measure(new Size(tb.ActualWidth + tb.Margin.Left + tb.Margin.Right + 1, double.PositiveInfinity));
                    if (tb.DesiredSize.Height > cb.ActualHeight + 0.5)
                        list.Add($"{IdOf(cb)}: content {tb.DesiredSize.Height:F1} > checkbox {cb.ActualHeight:F1} (MaxHeight={cb.MaxHeight}, Clip={cb.ClipToBounds})");
                    if (tb.TextTrimming != TextTrimming.None && !string.Equals(tb.ToolTip as string, tb.Text, StringComparison.Ordinal))
                        list.Add($"{IdOf(cb)}: trimmed TextBlock without ToolTip == full text");
                }
            }

            return list;
        });
        Assert.True(problems.Count == 0, string.Join(" | ", problems));
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("en")]
    public void T21_Normal_Settings_ControlsKeepXamlDefaults(string tag)
    {
        var loc = CreateLoc(tag);
        using var ui = new UiSession();
        var main = ShowMain(ui, loc, 1.0);
        Navigate(ui, main, "Nav.Settings");
        var problems = ui.Invoke(() =>
        {
            var list = new List<string>();
            TextBlock Tb(string id) => FindAll<TextBlock>(main, t => IdOf(t) == id).Single();
            CheckBox Cb(string id) => FindAll<CheckBox>(main, t => IdOf(t) == id).Single();
            void Expect(string what, object? actual, object? expected)
            {
                if (!Equals(actual, expected)) list.Add($"{what}: actual {actual} expected {expected}");
            }

            foreach (var id in new[] { "Set.Weather.CityInput.Label", "Set.Weather.CitySelect.Label", "Set.Weather.CityCurrent.Label" })
            {
                var t = Tb(id); // xaml 123/125/127: S21.Lbl only
                Expect(id + " Width", double.IsNaN(t.Width), true);
                Expect(id + " TextTrimming", t.TextTrimming, TextTrimming.None);
                Expect(id + " TextWrapping", t.TextWrapping, TextWrapping.NoWrap);
            }

            var d = Tb("Set.General.AutostartDelay.Label"); // xaml 136
            Expect("AutostartDelay.Label Width", d.Width, 190d);
            Expect("AutostartDelay.Label TextTrimming", d.TextTrimming, TextTrimming.None);
            Expect("AutostartDelay.Label TextWrapping", d.TextWrapping, TextWrapping.NoWrap);

            var r = Tb("Set.RestartNote"); // xaml 152
            Expect("RestartNote Width", r.Width, 298d);
            Expect("RestartNote TextTrimming", r.TextTrimming, TextTrimming.None);
            Expect("RestartNote TextWrapping", r.TextWrapping, TextWrapping.NoWrap);

            // xaml 130-135: MaxHeight=50, ClipToBounds, MaxWidth 192 (left column) / 176 (right column)
            var widths = new Dictionary<string, double>
            {
                ["Set.General.Autostart"] = 192, ["Set.General.Compat"] = 192, ["Set.Sensors.HideDisks"] = 192,
                ["Set.General.MsgOnBoot"] = 176, ["Set.Display.ShortNames"] = 176, ["Set.Display.Units"] = 176,
            };
            foreach (var (id, w) in widths)
            {
                var c = Cb(id);
                Expect(id + " MaxHeight", c.MaxHeight, 50d);
                Expect(id + " MaxWidth", c.MaxWidth, w);
                Expect(id + " ClipToBounds", c.ClipToBounds, true);
                foreach (var tb in FindAll<TextBlock>(c, _ => true))
                {
                    Expect(id + " inner TextTrimming", tb.TextTrimming, TextTrimming.None);
                    Expect(id + " inner ToolTip", tb.ToolTip, null);
                }
            }

            return list;
        });
        Assert.True(problems.Count == 0, $"{tag}: " + string.Join(" | ", problems));
    }
}
