// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

[Collection("Views")]
public class EditorRawKeyTests
{
    [Theory]
    [InlineData("cs")]
    [InlineData("en")]
    public void Editor_has_no_raw_bracket_keys_in_status_or_labels(string lang)
    {
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => StudioDialogsScreenshotTests.ShotDoc(), () => StudioDialogsScreenshotTests.ShotDoc(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Single();
        ui.Invoke(() =>
        {
            w.Left = StudioTestHost.OffscreenCoord;
            w.Top = StudioTestHost.OffscreenCoord;
            typeof(EditorWindow).GetMethod("OnLanguagePicked", C2Flags)!.Invoke(w, new object[] { lang });
            StudioDialogsScreenshotTests.Settle(w);
            return true;
        });
        var texts = ui.Invoke(() => StudioDialogsScreenshotTests.CollectTexts(w));
        var stateText = ui.Invoke(() => ((TextBlock)typeof(EditorWindow).GetField("StateText", C2Flags)!.GetValue(w)!).Text);
        Assert.NotEmpty(texts);
        Assert.False(string.IsNullOrWhiteSpace(stateText));
        Assert.DoesNotContain("[!", stateText);
        Assert.DoesNotContain(texts, t => t.Contains("[!", StringComparison.Ordinal));
    }

    // T1344: a theme saved with the raw key as layer name is repaired when it is opened; a user's own name stays.
    [Fact]
    public void T1344_Saved_raw_layer_name_is_repaired_and_a_user_name_is_kept()
    {
        using var ui = new UiSession();
        var doc = StudioDialogsScreenshotTests.ShotDoc();
        doc.Model.Layers = new List<OpenLayer>
        {
            new() { Id = "bg", Name = "[!edt.layer.background]", IsBackground = true },
            new() { Id = "l1", Name = "[!edt.layer.default]" },
            new() { Id = "l2", Name = "My layer" },
        };
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Single();
        ui.Invoke(() => { typeof(EditorWindow).GetMethod("OnLanguagePicked", C2Flags)!.Invoke(w, new object[] { "en" }); return true; });
        var names = ui.Invoke(() => doc.Model.Layers.Select(l => l.Name).ToList());
        Assert.Equal(3, names.Count);
        Assert.DoesNotContain(names, n => n.StartsWith("[!", StringComparison.Ordinal));
        Assert.Contains("Layer 1", names);
        Assert.Contains("My layer", names);
    }

    private const System.Reflection.BindingFlags C2Flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
}

// On-demand renderer for the Studio dialogs and pickers (excluded from tools\test.ps1 via Category!=Screenshots).
// Each Window is rendered whole (its own visual, so the content Margin shows) through RenderTargetBitmap, off-screen, light and dark.
// Each picker popup (pick-color, bgcolor, pick-font) is opened and its Popup.Child rendered separately as studio-<name>-popup-<mode>.png.
// Usage: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class StudioDialogsScreenshotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private static readonly string[] PopupTargets = { "pick-color", "bgcolor", "pick-font" };

    [Fact]
    public void Render_studio_dialogs_dark() => RenderAll(ThemeMode.Dark, "dark");

    [Fact]
    public void Render_studio_dialogs_light() => RenderAll(ThemeMode.Light, "light");

    private static IEnumerable<(string Name, Func<Window> Make)> Targets()
    {
        yield return ("newtheme", () => new NewThemeDialog());
        yield return ("savechoice", () => new SaveChoiceDialog());
        yield return ("unsaved", () => new UnsavedPromptDialog());
        yield return ("textprompt", () => new TextPromptDialog());
        yield return ("bgcolor", () => new BgColorDialog());
        yield return ("pick-color", () => StudioTestHost.HostControl(new ColorPickerControl { Value = Colors.Black }, "Edt.Pick.Color"));
        yield return ("pick-font", () => StudioTestHost.HostControl(
            new FontPickerControl { DataContext = new StudioTestHost.FakeFontEdit() }, "Edt.Pick.Font"));
    }

    private static void RenderAll(ThemeMode mode, string modeName)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);

        var files = new List<string>();
        using var ui = new UiSession();
        foreach (var (name, make) in Targets())
        {
            var file = Path.Combine(dir!, $"studio-{name}-{modeName}.png");
            var popupFile = Path.Combine(dir!, $"studio-{name}-popup-{modeName}.png");
            bool hasPopup = Array.IndexOf(PopupTargets, name) >= 0;
            ui.Invoke(() =>
            {
                var w = make();
                w.Left = StudioTestHost.OffscreenCoord;
                w.Top = StudioTestHost.OffscreenCoord;
                ThemeManager.Apply(mode, w.Resources);
                w.Show();
                try
                {
                    Settle(w);
                    Assert.True(w.ActualWidth > 0 && w.ActualHeight > 0,
                        $"{name}: zero-size window ({w.ActualWidth}x{w.ActualHeight}).");
                    // Whole client area: render the Window's own visual so the content Margin (e.g. 18 px) is included.
                    WritePng(w, w.ActualWidth, w.ActualHeight, file, name);

                    if (hasPopup)
                    {
                        var (open, pop) = ResolvePopup(w, name);
                        Assert.NotNull(pop);
                        open();
                        Settle(w);
                        Assert.True(pop!.IsOpen, $"{name}: picker popup did not open.");
                        var child = (FrameworkElement)pop.Child;
                        child.UpdateLayout();
                        Assert.True(child.ActualWidth >= 200 && child.ActualHeight >= 100,
                            $"{name}: popup too small ({child.ActualWidth}x{child.ActualHeight}).");
                        WritePng(child, child.ActualWidth, child.ActualHeight, popupFile, name + " popup");
                        pop.IsOpen = false;
                    }
                }
                finally
                {
                    w.Close();
                }
                return true;
            });
            files.Add(file);
            if (hasPopup) files.Add(popupFile);
        }

        // Read back every PNG: it must decode and have a non-zero size.
        foreach (var file in files)
        {
            Assert.True(File.Exists(file) && new FileInfo(file).Length > 0, $"{file} not written.");
            using var fs = File.OpenRead(file);
            var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Assert.True(frame.PixelWidth > 0 && frame.PixelHeight > 0, $"{file} decodes to an empty image.");
        }
        Assert.Equal(Targets().Count() + PopupTargets.Length, files.Count);
    }

    // Returns the picker's open action and its Popup for the given target (Popup null for non-popup targets).
    private static (Action Open, Popup? Pop) ResolvePopup(Window w, string name)
    {
        switch (name)
        {
            case "pick-color":
            {
                var c = (ColorPickerControl)w.Content;
                return (c.OpenPopup, (Popup?)c.FindName("Pop"));
            }
            case "bgcolor":
            {
                var c = FindFirst<ColorPickerControl>(w);
                Assert.NotNull(c);
                return (c!.OpenPopup, (Popup?)c.FindName("Pop"));
            }
            case "pick-font":
            {
                var f = (FontPickerControl)w.Content;
                var combo = (DependencyObject)f.FindName("Combo");
                return (f.OpenDropDown, FindFirst<Popup>(combo));
            }
            default:
                return (() => { }, null);
        }
    }

    [Fact]
    public void Render_studio_editor_light() => RenderEditor(ThemeMode.Light, "light");

    [Fact]
    public void Render_studio_editor_dark() => RenderEditor(ThemeMode.Dark, "dark");

    internal static List<string> CollectTexts(DependencyObject root)
    {
        var acc = new List<string>();
        WalkTexts(root, acc);
        return acc;
    }

    private static void WalkTexts(DependencyObject d, List<string> acc)
    {
        if (d is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) acc.Add(tb.Text);
        if (d is ContentControl cc && cc.Content is string s && s.Length > 0) acc.Add(s);
        if (d is FrameworkElement fe && ToolTipService.GetToolTip(fe) is string tip && tip.Length > 0) acc.Add(tip);
        foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) WalkTexts(c, acc);
    }

    private sealed class ShotClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    internal static EditorDocument ShotDoc() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new ShotClock());

    private static FrameworkElement? FindId(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var h = FindId(c, id);
            if (h is not null) return h;
        }
        return null;
    }

    private static void RenderEditor(ThemeMode mode, string modeName)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Set {EnvVar}.");
        Directory.CreateDirectory(dir!);
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => ShotDoc(), () => ShotDoc(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Single();
        ui.Invoke(() =>
        {
            w.Left = StudioTestHost.OffscreenCoord;
            w.Top = StudioTestHost.OffscreenCoord;
            ThemeManager.Apply(mode, w.Resources);
            Settle(w);
            // Render the content element at its own size: the Window visual leaves an unpainted strip (T190).
            var content = (FrameworkElement)w.Content;
            var rtb = WritePng(content, content.ActualWidth, content.ActualHeight, Path.Combine(dir!, $"editor-{modeName}.png"), "editor");
            if (mode == ThemeMode.Dark) AssertBottomRowIsStatusBar(rtb, Color.FromRgb(0x2B, 0x2B, 0x2B), "editor-dark");
            if (FindId(w, "Edt.Tb.Add") is { } t)
            {
                if (t is ToggleButton tb) tb.IsChecked = true;
                else if (FrameworkElementAutomationPeer.FromElement(t)?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider ex0) ex0.Expand();
                Settle(w);
                var pop = FindFirst<Popup>(t) ?? FindFirst<Popup>(w);
                if (pop is { IsOpen: true, Child: FrameworkElement child })
                {
                    child.UpdateLayout();
                    WritePng(child, child.ActualWidth, child.ActualHeight, Path.Combine(dir!, $"editor-add-dropdown-{modeName}.png"), "add dropdown");
                }
                if (t is ToggleButton tb2) tb2.IsChecked = false;
            }
            w.Close();
            return true;
        });
    }

    internal static void Settle(Window w)
    {
        w.UpdateLayout();
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
    }

    // Walks the visual and logical trees (a Popup may be reachable through either) and returns the first T.
    private static T? FindFirst<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null) return null;
        if (root is T hit) return hit;
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++)
        {
            var r = FindFirst<T>(VisualTreeHelper.GetChild(root, i));
            if (r is not null) return r;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dob)
            {
                var r = FindFirst<T>(dob);
                if (r is not null) return r;
            }
        }
        return null;
    }

    private static RenderTargetBitmap WritePng(Visual v, double widthDip, double heightDip, string file, string label)
    {
        int pw = (int)Math.Ceiling(widthDip), ph = (int)Math.Ceiling(heightDip);
        Assert.True(pw > 0 && ph > 0, $"{label}: zero-size render ({pw}x{ph}).");
        var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
        return rtb;
    }

    // Bottom pixel row must be the status bar fill (no unpainted band). Fully opaque, exact colour.
    private static void AssertBottomRowIsStatusBar(RenderTargetBitmap rtb, Color expected, string label)
    {
        int w = rtb.PixelWidth, h = rtb.PixelHeight;
        Assert.True(w > 0 && h > 1, $"{label}: render too small ({w}x{h}).");
        int stride = w * 4;
        var row = new byte[stride];
        rtb.CopyPixels(new Int32Rect(0, h - 1, w, 1), row, stride, 0);
        int checkedPx = 0;
        for (int x = 0; x < w; x++)
        {
            int o = x * 4; // Pbgra32: B,G,R,A
            Assert.True(row[o + 3] == 255 && row[o + 2] == expected.R && row[o + 1] == expected.G && row[o] == expected.B,
                $"{label}: bottom row px {x} is BGRA({row[o]},{row[o + 1]},{row[o + 2]},{row[o + 3]}), expected status bar #{expected.R:X2}{expected.G:X2}{expected.B:X2}.");
            checkedPx++;
        }
        Assert.True(checkedPx == w, $"{label}: checked {checkedPx} of {w} bottom pixels.");
    }
}
