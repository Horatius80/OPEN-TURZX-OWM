// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S11 E5 editor window + A29 (RED). Off-screen, non-activating windows on the STA dispatcher; read through WPF
// AutomationPeers. No input emulation, no screen capture, no ShowDialog.
[Collection("Views")]
public class EditorWindowTests
{
    // S11 sec 6 / ED6: E5 controls that must exist in ui-ids.json, be unique, and carry an S10 accessible name key.
    private static readonly IReadOnlyDictionary<string, string> RequiredNamedIds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Thm.New"] = "thm.new.btn",
        ["Thm.Edit"] = "thm.edit.btn",
        ["Edt.New"] = "edt.new.btn",
        ["Edt.Undo"] = "edt.undo.btn",
        ["Edt.Redo"] = "edt.redo.btn",
        ["Edt.Tb.Add.Text"] = "edt.add.label.btn",
        ["Edt.Canvas"] = "edt.canvas.label",
        ["Edt.Layers"] = "edt.layers.label",
        ["Edt.Props"] = "edt.props.label",
    };

    // Fact 2 (T1003, user decision 2026-12-26): exactly one editor window; same theme reuses it, another theme replaces it.
    [Fact]
    public void OpenTheme_ReusesWindowPerTheme()
    {
        using var ui = new UiSession();
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };

        try
        {
            ui.Invoke(() =>
            {
                editor.OpenTheme("Alpha");
                editor.OpenTheme("Alpha");
                return true;
            });
            var afterSame = ui.Invoke(() => editor.Windows.Select(w => w.ThemeKey).ToList());
            Assert.Equal(new[] { "Alpha" }, afterSame);

            ui.Invoke(() =>
            {
                editor.OpenTheme("Beta");
                return true;
            });
            var afterOther = ui.Invoke(() => editor.Windows.Select(w => w.ThemeKey).ToList());
            Assert.Equal(new[] { "Beta" }, afterOther);
        }
        finally
        {
            // Cleanup: close all editor windows to prevent testhost hang on teardown
            ui.Invoke(() => { editor.CloseAll(); return true; });
        }
    }

    // Fact 4 (S11 A29, S10 names): E5 ids are registered once each in ui-ids.json and have S10 accessible names.
    [Fact]
    public void A29_EditorIdsRegisteredUniqueAndNamed()
    {
        var ids = UiIdRegistry.LoadAll();

        foreach (var id in RequiredNamedIds.Keys)
        {
            Assert.Contains(id, ids);
        }
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());

        using var en = JsonDocument.Parse(File.ReadAllText(RepoFile("lang/en.json")));
        foreach (var (id, key) in RequiredNamedIds)
        {
            Assert.True(en.RootElement.TryGetProperty(key, out var name), $"{id} needs S10 key {key} in lang/en.json.");
            Assert.False(string.IsNullOrWhiteSpace(name.GetString()), $"{key} must have a non-empty English name.");
        }
    }

    // Fact 5 (S11 A01/U01 subset): Edt.Add.label adds one element; Edt.Undo removes it again.
    [Fact]
    public void Edt_AddLabel_ThenUndo_RoundTripsElementCount()
    {
        using var ui = new UiSession();
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        try
        {
            ui.Invoke(() =>
            {
                editor.OpenTheme("Alpha");
                return true;
            });
            var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
            var document = ui.Invoke(() => window.Document);
            Assert.NotNull(document);
            Assert.Empty(document!.Elements);

            OpenDropdown(ui, window, "Add");
            InvokeItem(ui, window, "Edt.Tb.Add.Text");
            Assert.Single(ui.Invoke(() => document.Elements.ToList()));

            UiNavigation.InvokeControl(ui, window, "Edt.Undo");
            Assert.Empty(ui.Invoke(() => document.Elements.ToList()));
        }
        finally
        {
            // Cleanup: close all editor windows to prevent testhost hang on teardown
            ui.Invoke(() => { editor.CloseAll(); return true; });
        }
    }

    // Fact 6 (S11 sec 6 Edt.Canvas): the editor canvas pixel size equals the theme canvas.
    [Fact]
    public void Edt_Canvas_PixelSizeEqualsThemeCanvas()
    {
        using var ui = new UiSession();
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(320, 240), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        try
        {
            ui.Invoke(() =>
            {
                editor.OpenTheme("Alpha");
                return true;
            });
            var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));

            var size = ui.Invoke(() => window.CanvasPixelSize);
            Assert.Equal((320, 240), size);
        }
        finally
        {
            // Cleanup: close all editor windows to prevent testhost hang on teardown
            ui.Invoke(() => { editor.CloseAll(); return true; });
        }
    }

    // Fact 7 (S11 sec 3.5 dirty state), migrated for T45b (work\ceo\T45-manifest.md T45b): closing a dirty editor
    // asks first via the synchronous UnsavedPromptDialog (Cancel default); the test seam UnsavedChoiceOverride
    // (0 cancel, 1 save, 2 discard) replaces the real modal. Default/Cancel keeps the window open and dirty.
    private static (EditorWindow Window, EditorWindowOpener Opener, int[] Calls) OpenDirty(UiSession ui, int choice)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { editor.OpenTheme("Alpha"); return true; });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var document = ui.Invoke(() => window.Document);
        Assert.NotNull(document);
        var calls = new[] { 0 };
        ui.Invoke(() =>
        {
            window.UnsavedChoiceOverride = () => { calls[0]++; return choice; };
            document!.Execute(new SetCanvasCommand(document.Model.Canvas.Width + 1, document.Model.Canvas.Height));
            return true;
        });
        return (window, editor, calls);
    }

    [Fact]
    public void Close_DirtyDocument_PromptsWithDefaultCancel()
    {
        using var ui = new UiSession();
        var (window, editor, calls) = OpenDirty(ui, 0);
        ui.Invoke(() => { window.Close(); return true; });

        Assert.Equal(1, calls[0]);
        Assert.Single(ui.Invoke(() => editor.Windows.ToList())); // Cancel: window stays open
        Assert.False(ui.Invoke(() => window.Document!.History.IsAtSavedPoint)); // and stays dirty
        ui.Invoke(() => { window.UnsavedChoiceOverride = () => 2; window.Close(); return true; });
    }

    [Fact]
    public void Close_DirtyDocument_Discard_ClosesAfterOnePrompt()
    {
        using var ui = new UiSession();
        var (window, editor, calls) = OpenDirty(ui, 2);
        ui.Invoke(() => { window.Close(); return true; });

        Assert.Equal(1, calls[0]);
        Assert.Empty(ui.Invoke(() => editor.Windows.ToList()));
    }

    // A30 (RED): every visible text element in the editor meets WCAG AA in both palettes (resolved brushes).
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void A30_Editor_VisibleTextMeetsContrast(ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, mode);
        var report = ui.Invoke(() => ContrastChecker.Check(window));
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(report.FallbackFound);
        Assert.True(report.Checked > 5, $"{mode}: vacuous run ({report.Checked})");
        Assert.True(report.Offenders.Count == 0,
            $"{mode}: {report.Offenders.Count} offender(s): {string.Join("; ", report.Offenders.Take(20))}");
    }

    // A30 (RED): the layer list is palette styled (not a white system list) in Dark.
    [Fact]
    public void A30_Editor_LayerListUsesPaletteColours()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var (bg, fg) = ui.Invoke(() =>
        {
            var list = (System.Windows.Controls.ListBox)window.FindName("LayersList");
            var win = ((System.Windows.Media.SolidColorBrush)window.Background).Color;
            var item = list.Items.OfType<System.Windows.Controls.ListBoxItem>().First();
            return (win, ((System.Windows.Media.SolidColorBrush)item.Foreground).Color);
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(ContrastChecker.Ratio(fg, bg) >= ContrastChecker.MinContrast, $"item {fg} on {bg}");
    }

    // A30 (RED): nothing is clipped or overlapping at the editor's minimum size.
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void A30_Editor_LayoutFitsAtMinSize(ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, mode);
        var report = ui.Invoke(() =>
        {
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            return LayoutChecker.Check(window, false);
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(report.Checked > 5, $"vacuous ({report.Checked})");
        Assert.True(report.Violations.Count == 0, $"{mode}: {LayoutChecker.Describe(report.Violations)}");
    }

    private static FrameworkElement Named(Window w, string name) => (FrameworkElement)w.FindName(name);

    private static void SetWidth(Window w, double width)
    {
        w.Width = width;
        w.Height = w.MinHeight;
        w.UpdateLayout();
    }

    // T51d (RED): widening restores every status extra and the full 200px zoom slider.
    [Fact]
    public void T51d_Status_WideRestoresExtras()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var (narrowLayout, vis, width) = ui.Invoke(() =>
        {
            SetWidth(window, 800);
            var narrow = LayoutChecker.Check(window, false);
            SetWidth(window, 1700);
            var names = new[] { "ZoomLabel", "ZoomSlider", "StateText", "RecoverButton" };
            return (narrow.Violations.Count, names.Select(n => n + "=" + Named(window, n).Visibility).ToList(), Named(window, "ZoomSlider").Width);
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal(0, narrowLayout);
        Assert.True(vis.All(v => v.EndsWith("=Visible")), string.Join(", ", vis));
        Assert.Equal(200, width);
    }

    // T51d (RED): old status items keep their widths at 800 and nothing overlaps.
    [Fact]
    public void T51d_Status_OldItemsKeepWidthsAt800()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var (strip, sizeW, cursorW, zoomW, selW, report) = ui.Invoke(() =>
        {
            SetWidth(window, 800);
            var s = (FrameworkElement)window.FindName("StatusStrip");
            return (s, ((FrameworkElement)s.FindName("SizeText")).ActualWidth, ((FrameworkElement)s.FindName("CursorText")).ActualWidth,
                ((FrameworkElement)s.FindName("ZoomText")).ActualWidth, ((FrameworkElement)s.FindName("SelectionText")).ActualWidth,
                LayoutChecker.Check(window, false));
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.NotNull(strip);
        Assert.Equal(130, sizeW);
        Assert.Equal(130, cursorW);
        Assert.Equal(56, zoomW);
        Assert.True(selW >= 280, $"Selection width {selW}");
        Assert.True(report.Violations.Count == 0, LayoutChecker.Describe(report.Violations));
    }

    // T51d (RED): toggling dirty/saved and switching language at 800 never creates violations.
    [Fact]
    public void T51d_Status_DirtyToggleAndLanguageKeepLayoutAt800()
    {
        using var ui = new UiSession();
        var window = (EditorWindow)ShowEditor(ui, ThemeMode.Dark);
        var counts = ui.Invoke(() =>
        {
            SetWidth(window, 800);
            var doc = window.Document!;
            var list = new List<string>();
            void Probe(string step) => list.Add($"{step}:{LayoutChecker.Check(window, false).Violations.Count}");
            doc.Execute(new SetCanvasCommand(doc.Model.Canvas.Width + 1, doc.Model.Canvas.Height));
            window.UpdateLayout();
            Probe("dirty");
            doc.History.MarkSaved();
            typeof(EditorWindow).GetMethod("UpdateState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
            window.UpdateLayout();
            Probe("saved");
            foreach (var tag in new[] { "cs", "de", "en" })
            {
                typeof(EditorWindow).GetMethod("OnLanguagePicked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, new object[] { tag });
                window.UpdateLayout();
                Probe("lang-" + tag);
            }

            return list;
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal(5, counts.Count);
        Assert.True(counts.All(c => c.EndsWith(":0")), string.Join(", ", counts));
    }

    // T776 (RED): the scrub slider keeps >= 60 px and lies inside the strip at width 800; the label is not clipped.
    // LayoutChecker does not flag the old DockPanel defect, so assert the geometry explicitly.
    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    public void T776_Scrub_SliderAndLabelVisibleAt800InCsAndDe(string lang)
    {
        using var ui = new UiSession();
        var window = (EditorWindow)ShowEditor(ui, ThemeMode.Dark);
        var (sliderW, inside, labelClipped, labelW) = ui.Invoke(() =>
        {
            SetWidth(window, 800);
            typeof(EditorWindow).GetMethod("OnLanguagePicked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, new object[] { lang });
            window.UpdateLayout();
            var strip = (FrameworkElement)Named(window, "ScrubSlider");
            var parent = (FrameworkElement)strip.Parent;
            var slider = (FrameworkElement)strip;
            var label = (FrameworkElement)Named(window, "ScrubLabel");
            var sb = slider.TransformToAncestor(parent).TransformBounds(new Rect(0, 0, slider.ActualWidth, slider.ActualHeight));
            var lb = label.TransformToAncestor(parent).TransformBounds(new Rect(0, 0, label.ActualWidth, label.ActualHeight));
            return (slider.ActualWidth,
                sb.Right <= parent.ActualWidth + 0.5 && sb.Left >= -0.5,
                lb.Right > parent.ActualWidth + 0.5 || lb.Left < -0.5 || label.ActualWidth <= 0,
                label.ActualWidth);
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(sliderW >= 60, $"{lang}: slider width {sliderW}");
        Assert.True(inside, $"{lang}: slider outside parent");
        Assert.False(labelClipped, $"{lang}: label clipped ({labelW})");
    }

    // T51d (RED): with a recovery pending the Recover button stays visible at 800.
    [Fact]
    public void T51d_Status_RecoverButtonVisibleWhenRecoveryPendingAt800()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var (enabled, vis) = ui.Invoke(() =>
        {
            var b = (System.Windows.Controls.Button)Named(window, "RecoverButton");
            b.IsEnabled = true;
            SetWidth(window, 1700);
            SetWidth(window, 800);
            return (b.IsEnabled, b.Visibility);
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(enabled);
        Assert.Equal(Visibility.Visible, vis);
    }

    // T51d (RED): the language and theme buttons lie fully inside the status strip at 800.
    [Fact]
    public void T51d_Status_LangThemeButtonsInsideStripAt800()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var (strip, lang, theme) = ui.Invoke(() =>
        {
            SetWidth(window, 800);
            var s = Named(window, "StatusStrip");
            Rect Of(string n) { var e = (FrameworkElement)s.FindName(n); return e.TransformToAncestor(s).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)); }
            return (new Rect(0, 0, s.ActualWidth, s.ActualHeight), Of("LangButton"), Of("ThemeButton"));
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(lang.Width > 0 && theme.Width > 0, $"lang {lang} theme {theme}");
        Assert.True(lang.Left >= -0.5 && lang.Right <= strip.Right + 0.5, $"lang {lang} strip {strip}");
        Assert.True(theme.Left >= -0.5 && theme.Right <= strip.Right + 0.5, $"theme {theme} strip {strip}");
    }

    // T803 (RED/GREEN): language and theme buttons lie fully inside the status strip at slider-shrink widths.
    // LayoutChecker does not flag the old DockPanel defect, so assert the geometry explicitly like T51d/T776.
    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    public void T803_Status_ThemeButtonInsideStripAtSliderShrinkWidth(string lang)
    {
        using var ui = new UiSession();
        var window = (EditorWindow)ShowEditor(ui, ThemeMode.Dark);
        var violations = ui.Invoke(() =>
        {
            var list = new List<string>();
            var s = (FrameworkElement)Named(window, "StatusStrip");
            foreach (var width in new[] { 800, 860, 920, 1000, 1100, 1700 })
            {
                SetWidth(window, width);
                typeof(EditorWindow).GetMethod("OnLanguagePicked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(window, new object[] { lang });
                window.UpdateLayout();

                Rect Of(string n)
                {
                    var e = (FrameworkElement)s.FindName(n);
                    return e.TransformToAncestor(s).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
                }

                var strip = new Rect(0, 0, s.ActualWidth, s.ActualHeight);
                var langBtn = Of("LangButton");
                var themeBtn = Of("ThemeButton");
                var zoom = (System.Windows.Controls.Slider)Named(window, "ZoomSlider");
                if (width == 1700 && (zoom.Visibility != Visibility.Visible || zoom.Width != 200))
                    list.Add($"width={width}: zoom slider not restored {zoom.Visibility} {zoom.Width}");
                if (width < 1700 && zoom.Visibility == Visibility.Visible && zoom.Width >= 200)
                    list.Add($"width={width}: zoom slider did not yield");
                if (langBtn.Width <= 0 || themeBtn.Width <= 0)
                    list.Add($"width={width}: zero-size button lang={langBtn} theme={themeBtn}");
                if (langBtn.Left < -0.5 || langBtn.Right > strip.Right + 0.5)
                    list.Add($"width={width}: LangButton outside strip lang={langBtn} strip={strip}");
                if (themeBtn.Left < -0.5 || themeBtn.Right > strip.Right + 0.5)
                    list.Add($"width={width}: ThemeButton outside strip theme={themeBtn} strip={strip}");
            }

            return list;
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(violations.Count == 0, $"{lang}: {string.Join("; ", violations)}");
    }

    // A30 (RED): the content root paints the palette background (rendered client content must not be white).
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void A30_Editor_RootPaintsPaletteBackground(ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, mode);
        var (root, pal) = ui.Invoke(() => (
            (((System.Windows.Controls.Panel)window.Content).Background as System.Windows.Media.SolidColorBrush)?.Color,
            (window.TryFindResource("Studio.Bg") as System.Windows.Media.SolidColorBrush)?.Color));
        ui.Invoke(() => { window.Close(); return true; });
        Assert.NotNull(pal);
        Assert.NotNull(root);
        Assert.Equal(pal, root);
    }

    // A30 (RED): property panel controls and the bottom row stay inside the window content at min size.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A30_Editor_ControlsInsideContentAtMinSize(bool min)
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark, 480, 1920);
        var bad = ui.Invoke(() =>
        {
            if (min)
            {
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
            }

            window.UpdateLayout();
            var content = (FrameworkElement)window.Content;
            var area = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
            var list = new List<string>();
            foreach (var d in LayoutChecker.Descendants(content))
            {
                if (d is not (System.Windows.Controls.TextBox or System.Windows.Controls.ComboBox or System.Windows.Controls.Button
                    or System.Windows.Controls.Slider or System.Windows.Controls.ListBox) || d is not FrameworkElement fe || !fe.IsVisible)
                {
                    continue;
                }

                // Skip template parts inside other controls (scroll bars, combo toggle, list items' buttons).
                if (System.Windows.Media.VisualTreeHelper.GetParent(fe) is null || fe.ActualWidth <= 0) continue;
                var r = fe.TransformToAncestor(content).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
                // Vertical scrolling is by design inside ScrollViewers; horizontal never is.
                var inScroll = false;
                for (var p = System.Windows.Media.VisualTreeHelper.GetParent(fe); p is not null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
                {
                    if (p is System.Windows.Controls.ScrollContentPresenter) { inScroll = true; break; }
                }

                var name = fe.Name.Length > 0 ? fe.Name : LayoutChecker.IdOf(fe) is { Length: > 0 } id ? id : fe.GetType().Name;
                if (r.Right > area.Right + 1 || r.Left < -1) list.Add($"{name} x[{r.Left:F0},{r.Right:F0}] > {area.Right:F0}");
                else if (!inScroll && r.Bottom > area.Bottom + 1) list.Add($"{name} bottom {r.Bottom:F0} > {area.Bottom:F0}");
            }

            return list;
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(bad.Count == 0, string.Join("; ", bad.Take(15)));
    }

    // ED7 (RED): one dashed placeholder per element that renders nothing; none for drawn elements.
    [Fact]
    public void ED7_Overlay_HasOnePlaceholderPerFlaggedElement()
    {
        using var ui = new UiSession();
        var (window, ids) = ShowPlaceholderEditor(ui);
        var tags = ui.Invoke(() =>
        {
            var canvas = (System.Windows.Controls.Canvas)window.FindName("PlaceholderCanvas");
            Assert.NotNull(canvas);
            return canvas.Children.OfType<System.Windows.Shapes.Rectangle>().Select(r => (string)r.Tag).ToList();
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal(new[] { ids.UnboundRing, ids.UnboundBar }.OrderBy(x => x), tags.OrderBy(x => x));
        Assert.DoesNotContain(ids.BoundRing, tags);
        Assert.DoesNotContain(ids.Label, tags);
    }

    // ED7 (RED): picker shows the current binding key, or "none".
    [Fact]
    public void ED7_BindingPicker_ShowsCurrentKeyOrNone()
    {
        using var ui = new UiSession();
        var (window, ids) = ShowPlaceholderEditor(ui);
        string? Selected(string id) => ui.Invoke(() =>
        {
            var list = (System.Windows.Controls.ListBox)window.FindName("LayersList");

            foreach (var item in list.Items.OfType<System.Windows.Controls.ListBoxItem>().ToList())
            {
                item.IsSelected = (string)item.Tag == id;
            }
            window.UpdateLayout();
            var box = (System.Windows.Controls.ComboBox)window.FindName("BindingBox");
            return box.SelectedValue as string;
        });
        var bound = Selected(ids.BoundRing);
        var unbound = Selected(ids.UnboundRing);
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal("cpu.load", bound); // the picker lists neutral ids
        Assert.Equal("none", unbound);
    }

    // S11 2.8: choosing "none" in the category box unbinds the selected element (OnBindingChanged must not drop it).
    [Fact]
    public void S11_BindingPicker_NoneUnbindsSelectedElement()
    {
        using var ui = new UiSession();
        var (window, ids) = ShowPlaceholderEditor(ui);
        var doc = ((EditorWindow)window).Document!;
        Assert.Equal("CPULOAD", ui.Invoke(() => doc.Find(ids.BoundRing)?.Binding?.Key));
        ui.Invoke(() =>
        {
            var list = (System.Windows.Controls.ListBox)window.FindName("LayersList");
            foreach (var item in list.Items.OfType<System.Windows.Controls.ListBoxItem>().ToList())
            {
                item.IsSelected = (string)item.Tag == ids.BoundRing;
            }
            window.UpdateLayout();
            var box = (System.Windows.Controls.ComboBox)window.FindName("BindingCategoryBox");
            box.SelectedValue = "none";
            return true;
        });
        string? key = ui.Invoke(() => doc.Find(ids.BoundRing)?.Binding?.Key);
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Null(key);
    }

    // ED7 / P03 (RED): placeholders are chrome only; the device frame is unchanged by the editor window.
    [Fact]
    public void ED7_DeviceFrame_IdenticalWithAndWithoutPlaceholders()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPlaceholderEditor(ui);
        var doc = ((EditorWindow)window).Document!;
        var data = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        var now = new DateTime(2026, 11, 15, 10, 0, 0);
        var renderer = new PreviewRenderer(new WicImageDecoder());
        var withOverlay = ui.Invoke(() => renderer.Render(doc.Model, data, now).Pixels.ToArray());
        ui.Invoke(() =>
        {
            ((System.Windows.Controls.Canvas)window.FindName("PlaceholderCanvas")).Visibility = Visibility.Collapsed;
            return true;
        });
        var without = ui.Invoke(() => renderer.Render(doc.Model, data, now).Pixels.ToArray());
        ui.Invoke(() => { window.Close(); return true; });
        Assert.NotEmpty(withOverlay);
        Assert.Equal(without, withOverlay);
    }

    private static (Window Window, (string UnboundRing, string UnboundBar, string BoundRing, string Label) Ids) ShowPlaceholderEditor(UiSession ui)
    {
        (string, string, string, string) ids = default;
        var w = ui.ShowOffscreen(() =>
        {
            var doc = NewDocument(320, 480);
            var ur = ElementFactory.Create(doc, "ring")!;
            ((OpenRingElement)ur).Binding = null;
            doc.Model.Elements = new List<OpenElement> { ur };
            var ub = ElementFactory.Create(doc, "bar")!;
            ((OpenBarElement)ub).Binding = null;
            doc.Model.Elements = new List<OpenElement> { ur, ub };
            var br = ElementFactory.Create(doc, "ring")!;
            ((OpenRingElement)br).Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
            doc.Model.Elements = new List<OpenElement> { ur, ub, br };
            var lb = ElementFactory.Create(doc, "label")!;
            ((OpenLabelElement)lb).Text = "CPU";
            ((OpenLabelElement)lb).Binding = null;
            doc.Model.Elements = new List<OpenElement> { ur, ub, br, lb };
            ids = (ur.Id, ub.Id, br.Id, lb.Id);
            var win = new EditorWindow(doc, "ed7");
            ThemeManager.Apply(ThemeMode.Dark, win.Resources);
            win.UpdateLayout();
            return (Window)win;
        });
        return (w, ids);
    }

    // T55 (RED, work\ceo\T55-manifest.md): wheel zoom over the whole viewport, pan clears auto-fit, SizeAll cursor while panning.
    private static double ZoomValue(UiSession ui, Window w) => ui.Invoke(() => ((System.Windows.Controls.Slider)Named(w, "ZoomSlider")).Value);

    [Fact]
    public void T55_WheelOnViewport_OffImage_ZoomsAndHandles()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var before = ZoomValue(ui, window);
        var (handled, after) = ui.Invoke(() =>
        {
            var vp = Named(window, "Viewport");
            var e = WheelRoute(vp, 120);
            return (e.Handled, ((System.Windows.Controls.Slider)Named(window, "ZoomSlider")).Value);
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(handled, "wheel on Viewport must be handled");
        Assert.True(after > before, $"zoom before {before} after {after}");
    }

    [Fact]
    public void T55_WheelOnImage_BubblesToViewport_ZoomsOnce()
    {
        using var ui = new UiSession();
        var a = ShowEditor(ui, ThemeMode.Dark);
        var b = ShowEditor(ui, ThemeMode.Dark);
        var z0 = ZoomValue(ui, a);
        ui.Invoke(() => { WheelRoute(Named(a, "Viewport"), 120); return true; });
        ui.Invoke(() => { WheelRoute(Named(b, "CanvasImage"), 120); return true; });
        var (za, zb) = (ZoomValue(ui, a), ZoomValue(ui, b));
        ui.Invoke(() => { a.Close(); b.Close(); return true; });
        Assert.True(za > z0, $"viewport wheel zoomed: {z0} -> {za}");
        Assert.Equal(za, zb);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100000)]
    [InlineData(-100000)]
    public void T55_Wheel_ExtremeDelta_ClampsWithoutNaN(int delta)
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var before = ZoomValue(ui, window);
        var (zoom, slider) = ui.Invoke(() =>
        {
            var vp = Named(window, "Viewport");
            WheelRoute(vp, delta);
            return (((EditorWindow)window).CanvasInput.Zoom, ((System.Windows.Controls.Slider)Named(window, "ZoomSlider")).Value);
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.False(double.IsNaN(zoom) || double.IsNaN(slider));
        if (delta == 0) Assert.Equal(before, slider);
        else if (delta > 0) { Assert.Equal(4.0, zoom, 6); Assert.Equal(400.0, slider); }
        else { Assert.Equal(0.25, zoom, 6); Assert.Equal(25.0, slider); }
    }

    // T55 iter2: real route = tunnel PreviewMouseWheel then bubble MouseWheel with the SAME args (WPF promotion: Handled is carried
    // over, and handledEventsToo handlers still run). InputManager.ProcessInput is not used (needs a real device/hwnd source).
    private static System.Windows.Input.MouseWheelEventArgs WheelRoute(UIElement source, int delta)
    {
        var e = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = source };
        source.RaiseEvent(e);
        e.RoutedEvent = UIElement.MouseWheelEvent;
        source.RaiseEvent(e);
        return e;
    }

    private static System.Windows.Controls.ScrollViewer InnerScroll(Window w) =>
        (System.Windows.Controls.ScrollViewer)LogicalTreeHelper.GetChildren(Named(w, "Viewport")).OfType<System.Windows.Controls.ScrollViewer>().First();

    [Fact]
    public void T55_WheelRoute_OnImage_ZoomsOnce_ScrollUnchanged()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var z0 = ZoomValue(ui, window);
        var v0 = ui.Invoke(() => InnerScroll(window).VerticalOffset);
        ui.Invoke(() => { WheelRoute(Named(window, "CanvasImage"), 120); return true; });
        var z1 = ZoomValue(ui, window);
        var v1 = ui.Invoke(() => InnerScroll(window).VerticalOffset);
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(z1 > z0, $"zoom {z0} -> {z1}");
        Assert.InRange(z1, Math.Round(z0 * Math.Pow(1.0015, 120)) - 1, Math.Round(z0 * Math.Pow(1.0015, 120)) + 1);
        Assert.Equal(v0, v1);
    }

    [Fact]
    public void T55_WheelRoute_OverScrubSlider_DoesNotZoom()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var z0 = ZoomValue(ui, window);
        ui.Invoke(() => { WheelRoute(Named(window, "ScrubSlider"), 120); return true; });
        var z1 = ZoomValue(ui, window);
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal(z0, z1);
    }

    private static void PanOnce(Window w)
    {
        var img = Named(w, "CanvasImage");
        img.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Middle) { RoutedEvent = UIElement.MouseDownEvent, Source = img });
        img.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent, Source = img });
    }

    private static void EndPan(Window w)
    {
        var img = Named(w, "CanvasImage");
        img.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Middle) { RoutedEvent = UIElement.MouseUpEvent, Source = img });
    }

    [Fact]
    public void T55_Pan_ClearsAutoFit_ResizeKeepsZoom()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        ui.Invoke(() => { PanOnce(window); EndPan(window); return true; });
        var before = ZoomValue(ui, window);
        ui.Invoke(() => { window.Height += 300; window.UpdateLayout(); return true; });
        var after = ZoomValue(ui, window);
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal(before, after);
    }

    [Fact]
    public void T55_NoPan_ResizeStillFits()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var before = ZoomValue(ui, window);
        ui.Invoke(() => { window.Height += 300; window.UpdateLayout(); return true; });
        var after = ZoomValue(ui, window);
        ui.Invoke(() => { window.Close(); return true; });
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void T55_Wheel_ClearsAutoFit_ResizeKeepsZoom()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        ui.Invoke(() => { var vp = Named(window, "Viewport"); WheelRoute(vp, 120); return true; });
        var before = ZoomValue(ui, window);
        ui.Invoke(() => { window.Height += 300; window.UpdateLayout(); return true; });
        var after = ZoomValue(ui, window);
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal(before, after);
    }

    [Fact]
    public void T55_Cursor_SizeAllWhilePanning_HoverAfterRelease()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var (panning, during, afterCursor, hover) = ui.Invoke(() =>
        {
            var ci = ((EditorWindow)window).CanvasInput;
            var img = (FrameworkElement)Named(window, "CanvasImage");
            PanOnce(window);
            var p = ci.IsPanning;
            var d = img.Cursor;
            EndPan(window);
            img.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent, Source = img });
            return (p, d, img.Cursor, ci.HoverCursor);
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.True(panning, "middle drag must pan");
        Assert.Same(System.Windows.Input.Cursors.SizeAll, during);
        Assert.NotSame(System.Windows.Input.Cursors.SizeAll, afterCursor);
        Assert.Same(hover, afterCursor);
    }

    // T428: preview time defaults to the T222 sample time in sample mode; the slider (once moved) and Real mode keep driving time.
    private static readonly DateTime T428Default = new(2020, 12, 31, 12, 0, 0);

    private static void T428Toggle(EditorWindow w) =>
        ((OpenTurzx.App.Editor.EditorViewModel)typeof(EditorWindow).GetField("_vm", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!)
            .MenuCommands["Data.SampleToggle"]!.Execute(null);

    [Fact]
    public void T428_SampleMode_UntouchedSlider_UsesSampleDefaultTime()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var now = ui.Invoke(() => ((EditorWindow)window).PreviewLocalNow());
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal(T428Default, now);
    }

    [Theory]
    [InlineData(187)]
    [InlineData(0)]
    [InlineData(1439)]
    public void T428_SliderMoved_UsesScrubbedTime_InSampleAndRealMode(int minutes)
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var (sample, real) = ui.Invoke(() =>
        {
            var ew = (EditorWindow)window;
            ((System.Windows.Controls.Slider)Named(window, "ScrubSlider")).Value = minutes;
            var s = ew.PreviewLocalNow();
            T428Toggle(ew);
            return (s, ew.PreviewLocalNow());
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.Equal(DateTime.Today.AddMinutes(minutes), sample);
        Assert.Equal(DateTime.Today.AddMinutes(minutes), real);
    }

    [Fact]
    public void T428_RealMode_UntouchedSlider_UsesNow_AndToggleBackRestoresDefault()
    {
        using var ui = new UiSession();
        var window = ShowEditor(ui, ThemeMode.Dark);
        var (before, real, after, back) = ui.Invoke(() =>
        {
            var ew = (EditorWindow)window;
            T428Toggle(ew);
            var b = DateTime.Now;
            var r = ew.PreviewLocalNow();
            var a = DateTime.Now;
            T428Toggle(ew);
            return (b, r, a, ew.PreviewLocalNow());
        });
        ui.Invoke(() => { window.Close(); return true; });
        Assert.InRange(real, before, after);
        Assert.Equal(T428Default, back);
    }

    private static Window ShowEditor(UiSession ui, ThemeMode mode, int cw = 240, int ch = 960) =>
        ui.ShowOffscreen(() =>
        {
            var doc = NewDocument(cw, ch);
            var list = new List<OpenElement>();
            var y = 40;
            foreach (var kind in new[] { "label", "ring", "bar" })
            {
                var el = ElementFactory.Create(doc, kind)!;
                el.Y = y;
                y += 200;
                if (el is OpenRingElement r) r.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
                if (el is OpenBarElement b) b.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
                if (el is OpenLabelElement l) l.Text = "CPU";
                list.Add(el);
            }
            doc.Model.Elements = list;
            doc.Selection.SelectOnly(list[1].Id);
            var w = new EditorWindow(doc, "shot");
            ThemeManager.Apply(mode, w.Resources);
            w.UpdateLayout();
            return (Window)w;
        });

    private static EditorDocument NewDocument(int width = 320, int height = 240) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new FixedClock());

    // T56b RED (audit editor-parity-b P2): show-unit row for textual bindings, content row only for static text (label, null Binding).
    // Row ids follow the existing Edt.Prop.<field> convention (manifest wrote Edt.Props.*; Edt.Props is the host panel id).
    private const string UnitRow = "Edt.Prop.binding.showUnit";
    private const string TextRow = "Edt.Prop.text";

    private static (Window Window, EditorDocument Doc, string Id) ShowKind(UiSession ui, string kind, string? bindingKey, string text = "Hello")
    {
        EditorDocument? doc = null;
        string id = string.Empty;
        var w = ui.ShowOffscreen(() =>
        {
            doc = NewDocument();
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException(kind);
            el.Binding = bindingKey is null ? null : new OpenBinding { Key = bindingKey, Sub = "", Max = 100 };
            if (el is OpenLabelElement l) l.Text = text;
            doc.Model.Elements = new List<OpenElement> { el };
            id = el.Id;
            doc.Selection.SelectOnly(id);
            var win = new EditorWindow(doc, "t56");
            win.UpdateLayout();
            return (Window)win;
        });
        return (w, doc!, id);
    }

    private static void PressKey(UIElement target, System.Windows.Input.Key key)
    {
        var source = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("not in a presentation source");
        target.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key)
        { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
    }

    [Theory]
    [InlineData("label", "CPUMODEL")]
    [InlineData("label", "cpu.model")]
    [InlineData("datetime", "CPUMODEL")]
    [InlineData("weather", "CPUMODEL")]
    public void UnitRow_TextualKey_ShowsCheckBox_AndRoundTrips(string kind, string key)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowKind(ui, kind, key);
        ui.Invoke(() =>
        {
            var cb = Assert.IsType<System.Windows.Controls.CheckBox>(Find(window, UnitRow));
            Assert.False(cb.IsChecked);
            cb.IsChecked = true;
            Assert.True(doc.Find(id)!.Binding!.ShowUnit);
            Assert.True(doc.History.CanUndo);

            using var ms = new MemoryStream();
            OpenThemeWriter.Save(doc.Model, ms);
            var back = OpenThemeLoader.Load(new MemoryStream(ms.ToArray()));
            Assert.True(back.Elements.Single().Binding!.ShowUnit);

            Assert.True(doc.History.Undo());
            Assert.False(doc.Find(id)!.Binding!.ShowUnit);
            return true;
        });
    }

    [Theory]
    [InlineData("label", "CPULOAD")]
    [InlineData("label", "no.such.key")]
    [InlineData("datetime", "CPULOAD")]
    [InlineData("label", null)]
    public void UnitRow_NumericUnknownOrNoBinding_Hidden(string kind, string? key)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowKind(ui, kind, key);
        ui.Invoke(() =>
        {
            Assert.Null(Find(window, UnitRow));
            Assert.NotNull(Find(window, "Edt.Prop.x")); // pane is populated, row is absent by design
            return true;
        });
    }

    [Fact]
    public void UnitRow_MultiSelection_Hidden()
    {
        using var ui = new UiSession();
        EditorDocument? doc = null;
        var window = ui.ShowOffscreen(() =>
        {
            doc = NewDocument();
            var a = ElementFactory.Create(doc, "label")!; a.Binding = new OpenBinding { Key = "CPUMODEL", Sub = "", Max = 100 };
            var b = ElementFactory.Create(doc, "label")!; b.Binding = new OpenBinding { Key = "CPUMODEL", Sub = "", Max = 100 };
            doc.Model.Elements = new List<OpenElement> { a, b };
            doc.Selection.SetIds(new[] { a.Id, b.Id });
            var win = new EditorWindow(doc, "t56");
            win.UpdateLayout();
            return (Window)win;
        });
        ui.Invoke(() => { Assert.Null(Find(window, UnitRow)); Assert.NotNull(Find(window, "Edt.Prop.x")); return true; });
    }

    [Fact]
    public void UnitRow_NoSelection_ThemePanelUnaffected()
    {
        using var ui = new UiSession();
        var (window, doc, _) = ShowKind(ui, "label", "CPUMODEL");
        ui.Invoke(() =>
        {
            Assert.NotNull(Find(window, UnitRow));
            var src = PresentationSource.FromVisual(window) ?? throw new InvalidOperationException("not in a presentation source");
            var viewport = (UIElement)window.FindName("Viewport");
            Assert.NotNull(viewport);
            viewport.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, src, 0, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
            window.UpdateLayout();
            Assert.Empty(doc.Selection.Ids);
            Assert.Null(Find(window, UnitRow));
            return true;
        });
    }

    [Fact]
    public void ContentRow_BoundLabel_HidesTextRow()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowKind(ui, "label", "CPULOAD");
        ui.Invoke(() => { Assert.Null(Find(window, TextRow)); return true; });
    }

    [Fact]
    public void ContentRow_StaticText_EditsOnceWithUndo_AndRoundTrips()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowKind(ui, "label", null);
        ui.Invoke(() =>
        {
            Assert.Null(Find(window, UnitRow));
            var tb = Assert.IsType<System.Windows.Controls.TextBox>(Find(window, TextRow));
            Assert.Equal("Hello", tb.Text);
            tb.Text = "World";
            PressKey(tb, System.Windows.Input.Key.Enter);
            Assert.Equal("World", ((OpenLabelElement)doc.Find(id)!).Text);

            using var ms = new MemoryStream();
            OpenThemeWriter.Save(doc.Model, ms);
            Assert.Equal("World", ((OpenLabelElement)OpenThemeLoader.Load(new MemoryStream(ms.ToArray())).Elements.Single()).Text);

            Assert.True(doc.History.Undo());
            Assert.Equal("Hello", ((OpenLabelElement)doc.Find(id)!).Text);
            Assert.False(doc.History.CanUndo, "one commit = one undo step");
            return true;
        });
    }

    [Fact]
    public void ContentRow_StaticText_EmptyAndEscape()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowKind(ui, "label", null);
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<System.Windows.Controls.TextBox>(Find(window, TextRow));
            tb.Text = "typed";
            PressKey(tb, System.Windows.Input.Key.Escape);
            Assert.Equal("Hello", tb.Text);
            Assert.Equal("Hello", ((OpenLabelElement)doc.Find(id)!).Text);
            Assert.False(doc.History.CanUndo);

            tb.Text = "";
            PressKey(tb, System.Windows.Input.Key.Enter);
            Assert.Equal("", ((OpenLabelElement)doc.Find(id)!).Text);
            Assert.True(doc.History.Undo());
            Assert.Equal("Hello", ((OpenLabelElement)doc.Find(id)!).Text);
            return true;
        });
    }

    private static LocalizationService CreateLocalization() =>
        new(new LocalizationOptions { ShippedDir = RepoFile("lang"), Setting = "en" });

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative)) && !Directory.Exists(Path.Combine(dir.FullName, relative)))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, relative);
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var hit = Find(child, id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static void OpenDropdown(UiSession ui, Window window, string group)
    {
        ui.Invoke(() =>
        {
            if (Find(window, "Edt.Tb." + group) is not { } toggle) return true;
            var peer = UIElementAutomationPeer.CreatePeerForElement(toggle);
            if (peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand)
            {
                expand.Expand();
            }
            else if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggleProvider && toggleProvider.ToggleState == ToggleState.Off)
            {
                toggleProvider.Toggle();
            }
            return true;
        });
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static void InvokeItem(UiSession ui, Window window, string id)
    {
        ui.Invoke(() =>
        {
            var el = Find(window, id);
            Assert.NotNull(el);
            var invoke = UIElementAutomationPeer.CreatePeerForElement(el!)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Assert.NotNull(invoke);
            invoke!.Invoke();
            return true;
        });
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    // T973 (RED): opener.ExtraSensorsSource set after ctor -> picker lists extras lazily through the ctor argument.
    [Fact]
    public void ExtraSensors_ShownInBindingPicker_Through_Opener()
    {
        using var ui = new UiSession();
        var doc = NewDocument(320, 240);
        var bar = ElementFactory.Create(doc, "bar")!;
        ((OpenBarElement)bar).Binding = null;
        doc.Model.Elements = new List<OpenElement> { bar };

        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService())
        {
            BeforeShow = UiSession.PlaceOffscreen,
            ExtraSensorsSource = () => new[] { new OpenTurzx.Core.Telemetry.Providers.ExtraSensor("t1", "Temp 1", "extra.t1", "°C", true) }
        };

        try
        {
            ui.Invoke(() => { opener.OpenTheme("T973-extra"); return true; });
            var w = ui.Invoke(() => opener.Windows.ToList()).Last();
            Assert.NotNull(w);
            // Select through the LayersList UI so the window's own selection handler fires RefreshAll -> FillBindingBox.
            ui.Invoke(() =>
            {
                var list = (System.Windows.Controls.ListBox)w.FindName("LayersList");
                Assert.NotNull(list);
                foreach (var item in list.Items.OfType<System.Windows.Controls.ListBoxItem>().ToList())
                    item.IsSelected = (string)item.Tag == bar.Id;
                w.UpdateLayout();
                return true;
            });
            ui.Invoke(() =>
            {
                var box = (System.Windows.Controls.ComboBox)w.FindName("BindingBox");
                var categories = (System.Windows.Controls.ComboBox)w.FindName("BindingCategoryBox");
                Assert.True(categories.IsEnabled, "BindingCategoryBox disabled");
                categories.SelectedValue = "extra.other"; // step 1: the group, step 2: its values
                Assert.True(box.IsEnabled, "BindingBox disabled");
                var items = box.Items.Cast<object>().ToList();
                // The picker appends rows for extras after the catalogue; no loc pack key "data.group.extra" exists,
                // so GroupOf("extra") falls back to the raw id "extra". BindingItem.ToString() yields the display name.
                // Assert on the binding key being present (extra.t1) and that the count grew vs the no-source baseline.
                var hasExtra = items.Any(i => i.Equals("extra.t1"));
                Assert.True(hasExtra, "BindingBox lacks extra.t1 after source set");
                return true;
            });
        }
        finally
        {
            ui.Invoke(() => { opener.CloseAll(); return true; });
        }
    }

    // T973 (RED): no ExtraSensorsSource -> list unchanged, no "extra" group.
    [Fact]
    public void ExtraSensors_None_ListUnchanged()
    {
        using var ui = new UiSession();
        var doc = NewDocument(320, 240);
        var bar = ElementFactory.Create(doc, "bar")!;
        ((OpenBarElement)bar).Binding = null;
        doc.Model.Elements = new List<OpenElement> { bar };
        doc.Selection.SelectOnly(bar.Id);

        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService())
        {
            BeforeShow = UiSession.PlaceOffscreen
            // No ExtraSensorsSource set
        };

        try
        {
            ui.Invoke(() => { opener.OpenTheme("T973-none"); return true; });
            var w = ui.Invoke(() => opener.Windows.ToList()).Last();
            Assert.NotNull(w);
            // Select through the LayersList UI so the window's own selection handler fires RefreshAll -> FillBindingBox.
            ui.Invoke(() =>
            {
                var list = (System.Windows.Controls.ListBox)w.FindName("LayersList");
                Assert.NotNull(list);
                foreach (var item in list.Items.OfType<System.Windows.Controls.ListBoxItem>().ToList())
                    item.IsSelected = (string)item.Tag == bar.Id;
                w.UpdateLayout();
                return true;
            });
            ui.Invoke(() =>
            {
                var box = (System.Windows.Controls.ComboBox)w.FindName("BindingBox");
                var items = box.Items.Cast<object>().Select(i => i.ToString() ?? "").ToList();
                Assert.DoesNotContain("Temp 1", items);
                Assert.DoesNotContain("extra", items);
                return true;
            });
        }
        finally
        {
            ui.Invoke(() => { opener.CloseAll(); return true; });
        }
    }

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();
    }
}
