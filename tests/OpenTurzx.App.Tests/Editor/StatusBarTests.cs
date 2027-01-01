// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Reflection;
using System.Windows.Input;
using System.Windows.Threading;
using System.IO;
using System.Text.Json;
using OpenTurzx.App;
using OpenTurzx.App.Editor;
using OpenTurzx.Core.Localization;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

// S15 P10 RED: status bar (spec sec 1 "Status bar", line 22; P10 line 102) and C16 cursor readout
// (S15-gap-analysis C16). Gestures go through EditorWindow.CanvasInput; status text is read via UIA
// (UIElementAutomationPeer.CreatePeerForElement(...).GetName()). No SendInput, mouse_event, SetCursorPos,
// keyboard state or screen capture. Ids proposed here: Edt.Status (bar), Edt.Status.Size, Edt.Status.Selection,
// Edt.Status.Zoom, Edt.Status.Cursor, Edt.Status.Hint, Edt.Status.Lang, Edt.Status.Settings, Edt.Status.Theme.
[Collection("Views")]
public class StatusBarTests
{
    private const string BarId = "Edt.Status";
    private const string SizeId = "Edt.Status.Size";
    private const string SelectionId = "Edt.Status.Selection";
    private const string ZoomId = "Edt.Status.Zoom";
    private const string CursorId = "Edt.Status.Cursor";
    private const string HintId = "Edt.Status.Hint";

    // ---- T51 RED: Message field, old position and widths ----

    [Fact]
    public void T51_MessageField_RightOfCursor_Trims()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var r = ui.Invoke(() =>
        {
            var msg = Find(window, "Edt.Status.Message") as TextBlock;
            var cur = Find(window, CursorId);
            return (Missing: msg is null, Trim: msg?.TextTrimming,
                Dx: msg is null || cur is null ? -1.0 : msg.TranslatePoint(new Point(0, 0), window).X - cur.TranslatePoint(new Point(0, 0), window).X);
        });
        Assert.False(r.Missing, "Edt.Status.Message missing");
        Assert.Equal(TextTrimming.CharacterEllipsis, r.Trim);
        Assert.True(r.Dx > 0, "Message must sit right of Cursor (old order)");
    }

    [Fact]
    public void T51_OldFieldWidths_Size130_Zoom56_Cursor130_Selection280_Hint420()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var w = ui.Invoke(() => new[] { SizeId, ZoomId, CursorId }.Select(id => Find(window, id)?.Width ?? -1).ToArray());
        Assert.Equal(new double[] { 130, 56, 130 }, w);
        Assert.Equal(280, ui.Invoke(() => Find(window, SelectionId)!.MinWidth));
        Assert.Equal(420, ui.Invoke(() => Find(window, HintId)!.MaxWidth));
    }

    [Fact]
    public void T51_SetMessage_LongTrimsWithoutGrowing_NameEqualsText_EmptyAllowed()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var set = typeof(OpenTurzx.App.Editor.Views.StatusBar).GetMethod("SetMessage", new[] { typeof(string) });
        Assert.NotNull(set);
        var sb = ui.Invoke(() => (OpenTurzx.App.Editor.Views.StatusBar)window.FindName("StatusStrip"));
        var longText = new string('x', 3000);
        var before = ui.Invoke(() => sb.ActualWidth);
        ui.Invoke(() => { set!.Invoke(sb, new object[] { longText }); window.UpdateLayout(); return true; });
        Assert.Equal(longText, ReadText(ui, window, "Edt.Status.Message"));
        Assert.Equal(before, ui.Invoke(() => sb.ActualWidth));
        ui.Invoke(() => { set!.Invoke(sb, new object[] { "" }); return true; });
        Assert.Equal(string.Empty, ReadText(ui, window, "Edt.Status.Message"));
    }

    // ---- T805 RED: Message tooltip carries the full text -----------------------------------------

    [Fact]
    public void T805_SetMessage_ToolTip_FullText_AndEmptyClears()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var set = typeof(OpenTurzx.App.Editor.Views.StatusBar).GetMethod("SetMessage", new[] { typeof(string) });
        Assert.NotNull(set);
        var sb = ui.Invoke(() => (OpenTurzx.App.Editor.Views.StatusBar)window.FindName("StatusStrip"));
        var longText = new string('x', 3000);
        ui.Invoke(() => { set!.Invoke(sb, new object[] { longText }); return true; });
        var tip = ui.Invoke(() => (sb.MessageText.ToolTip as string) ?? sb.MessageText.ToolTip?.ToString());
        Assert.Equal(longText, tip);
        ui.Invoke(() => { set!.Invoke(sb, new object[] { "" }); return true; });
        var emptyTip = ui.Invoke(() => sb.MessageText.ToolTip);
        Assert.Null(emptyTip);
    }

    // ---- T1093 RED: 16 px between the zoom slider and the canvas size ------------------------------

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("ja")]
    public void T1093_Status_GapBetweenSliderAndSizeText_Is16px(string tag)
    {
        using var ui = new UiSession();
        var previousTranslate = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        try
        {
            var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(FindRepoRoot(), "lang"), Setting = tag });
            var (window, _, _) = OpenStudioWindowWithOpener(ui, 1920, 480, loc);
            var gap = ui.Invoke(() =>
            {
                window.UpdateLayout();
                var slider = Find(window, "Edt.Zoom")!;
                var size = Find(window, SizeId)!;
                return size.TranslatePoint(new Point(0, 0), window).X - slider.TranslatePoint(new Point(slider.ActualWidth, 0), window).X;
            });
            Assert.Equal(16.0, gap, 1);
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previousTranslate;
        }
    }

    [Fact]
    public void T1093_Status_Gap_CutsNoStatusText_AnyLanguage_MinAndDefaultWidth()
    {
        var langDir = Path.Combine(FindRepoRoot(), "lang");
        var tags = Directory.GetFiles(langDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).OrderBy(t => t, StringComparer.Ordinal).ToList();
        Assert.Equal(13, tags.Count);
        using var ui = new UiSession();
        var previousTranslate = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        var problems = new List<string>();
        try
        {
            foreach (var tag in tags)
            {
                var loc = new LocalizationService(new LocalizationOptions { ShippedDir = langDir, Setting = tag });
                var (window, _, _) = OpenStudioWindowWithOpener(ui, 1920, 480, loc);
                var defaultWidth = ui.Invoke(() => window.Width);
                foreach (var width in new[] { ui.Invoke(() => window.MinWidth), defaultWidth })
                {
                    problems.AddRange(ui.Invoke(() =>
                    {
                        window.Width = width;
                        window.UpdateLayout();
                        var slider = (Slider)window.FindName("ZoomSlider");
                        var with = CutStatusTexts(window);
                        var margin = slider.Margin;
                        slider.Margin = new Thickness(0);
                        var without = CutStatusTexts(window);
                        slider.Margin = margin;
                        return with.Except(without).Select(c => $"{tag} @{width}: {c}").ToList();
                    }));
                }
                ui.Invoke(() => { window.Close(); return true; });
            }
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previousTranslate;
        }

        Assert.Empty(problems);
    }

    // Visible status-row texts that are trimmed, or end outside the row.
    private static List<string> CutStatusTexts(EditorWindow window)
    {
        typeof(EditorWindow).GetMethod("FitStatusExtras", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        window.UpdateLayout();
        var row = (FrameworkElement)window.FindName("StatusRow");
        var cut = new List<string>();
        var pending = new Stack<DependencyObject>();
        pending.Push(row);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++) pending.Push(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
            if (node is not TextBlock { IsVisible: true, Text.Length: > 0 } text) continue;
            var natural = new System.Windows.Media.FormattedText(text.Text, System.Globalization.CultureInfo.CurrentUICulture, text.FlowDirection,
                new System.Windows.Media.Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize,
                System.Windows.Media.Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
            var name = text.Name.Length > 0 ? text.Name : text.Text;
            if (natural > text.ActualWidth + 1) cut.Add(name + " trimmed");
            if (text.TranslatePoint(new Point(text.ActualWidth, 0), row).X > row.ActualWidth + 0.5) cut.Add(name + " outside row");
        }

        return cut;
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData("cs", ThemeMode.Dark)]
    [InlineData("ja", ThemeMode.Light)]
    public void Shot_T1093_EditorWindow(string tag, ThemeMode mode)
    {
        using var ui = new UiSession();
        var previousTranslate = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        try
        {
            var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(FindRepoRoot(), "lang"), Setting = tag });
            var (window, _, _) = OpenStudioWindowWithOpener(ui, 480, 320, loc);
            ui.Invoke(() =>
            {
                ThemeManager.Apply(mode, window.Resources);
                window.UpdateLayout();
                var root = (FrameworkElement)window.Content;
                var width = (int)Math.Ceiling(root.ActualWidth);
                var height = (int)Math.Ceiling(root.ActualHeight);
                var back = new System.Windows.Media.DrawingVisual();
                using (var dc = back.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(back);
                bmp.Render(root);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "openturzx-shots");
                Directory.CreateDirectory(dir);
                using var file = File.Create(Path.Combine(dir, $"T1093-{tag}-{mode.ToString().ToLowerInvariant()}.png"));
                png.Save(file);
                return true;
            });
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previousTranslate;
        }
    }

    [Fact]
    public void T1107_ThemeGlyph_UsesIdealTextFormatting_SoMoonDoesNotSnapToAngle()
    {
        using var ui = new UiSession();
        var (window, _, _) = OpenStudioWindowWithOpener(ui, 480, 320);
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            var themeBtn = Find(window, "Edt.Status.Theme") as ToggleButton;
            Assert.NotNull(themeBtn);
            var glyph = CollectElements(themeBtn!).OfType<TextBlock>().FirstOrDefault();
            Assert.NotNull(glyph);
            Assert.Equal("\uE708", glyph!.Text);
            Assert.Equal(System.Windows.Media.TextFormattingMode.Ideal, System.Windows.Media.TextOptions.GetTextFormattingMode(glyph));
            Assert.Equal(System.Windows.Media.TextRenderingMode.Grayscale, System.Windows.Media.TextOptions.GetTextRenderingMode(glyph));
            return true;
        });
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Shot_T1107_StatusBar(ThemeMode mode)
    {
        using var ui = new UiSession();
        var (window, _, _) = OpenStudioWindowWithOpener(ui, 480, 320);
        ui.Invoke(() =>
        {
            ThemeManager.Apply(mode, window.Resources);
            window.UpdateLayout();
            var bar = Find(window, "Edt.Status") as FrameworkElement;
            Assert.NotNull(bar);
            var root = (FrameworkElement)window.Content;
            var fullW = (int)Math.Ceiling(root.ActualWidth);
            var fullH = (int)Math.Ceiling(root.ActualHeight);
            var back = new System.Windows.Media.DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, fullW, fullH));
            var full = new System.Windows.Media.Imaging.RenderTargetBitmap(fullW, fullH, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            full.Render(back);
            full.Render(root);
            var at = bar!.TranslatePoint(new Point(0, 0), root);
            var rtb = new System.Windows.Media.Imaging.CroppedBitmap(full, new Int32Rect((int)at.X, (int)at.Y, (int)Math.Ceiling(bar.ActualWidth), (int)Math.Ceiling(bar.ActualHeight)));
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "openturzx-shots");
            Directory.CreateDirectory(dir);
            using var file = File.Create(Path.Combine(dir, $"T1107-{mode.ToString().ToLowerInvariant()}.png"));
            png.Save(file);
            return true;
        });
    }

    // ---- canvas size and hint strip -------------------------------------------------------------

    [Fact]
    public void CanvasSize_ShowsThemeResolution()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        var text = ReadText(ui, window, SizeId);

        Assert.NotNull(text);
        Assert.Equal("1920 x 480 px", text);
    }

    [Fact]
    public void HintStrip_IsPresentAndDescribesGestures()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        var text = ReadText(ui, window, HintId);

        Assert.NotNull(text);
        Assert.Contains("Ctrl+click: toggle", text);
        Assert.Contains("Drag: select area", text);
        Assert.Contains("Esc: cancel", text);
    }

    // ---- selection summary ----------------------------------------------------------------------

    [Fact]
    public void Selection_NothingSelected_ShowsNothingSelected()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui, 1920, 480);
        AddImage(ui, doc, "st-none", 10, 10, 100, 50);

        var text = ReadText(ui, window, SelectionId);

        Assert.NotNull(text);
        Assert.Equal("Nothing selected", text);
    }

    [Fact]
    public void Selection_OneItem_ShowsItsName()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui, 1920, 480);
        var a = AddImage(ui, doc, "st-one", 10, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));

        var text = ReadText(ui, window, SelectionId);

        Assert.NotNull(text);
        Assert.Equal("Image", text);
        Assert.DoesNotContain(a, text);
    }

    [Fact]
    public void Selection_ThreeItems_ShowsCount()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui, 1920, 480);
        var a = AddImage(ui, doc, "st-3a", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "st-3b", 200, 10, 100, 50);
        var c = AddImage(ui, doc, "st-3c", 400, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));
        Do(ui, () => Click(window, Inside(doc, b), ModifierKeys.Control));
        Do(ui, () => Click(window, Inside(doc, c), ModifierKeys.Control));

        var text = ReadText(ui, window, SelectionId);

        Assert.NotNull(text);
        Assert.Equal("Selected: 3", text);
    }

    // ---- zoom ------------------------------------------------------------------------------------

    [Fact]
    public void Zoom_FollowsZoomFrom100To50Percent()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        // Auto-fit: the editor opens at a fitted zoom (43 % in the fixture), so the status must mirror the slider.
        var autoFit = ReadText(ui, window, ZoomId);
        Assert.NotNull(autoFit);
        Assert.Matches(@"^\d+ ?%$", autoFit);
        var sliderValue = ui.Invoke(() => CollectElements(window).OfType<Slider>()
            .Single(s => AutomationProperties.GetAutomationId(s) == "Edt.Zoom").Value);
        var autoFitPercent = int.Parse(System.Text.RegularExpressions.Regex.Match(autoFit, @"\d+").Value);
        Assert.Equal((int)Math.Round(sliderValue), autoFitPercent);

        SetZoom(ui, window, 100);

        var initial = ReadText(ui, window, ZoomId);
        Assert.NotNull(initial);
        Assert.Matches(@"^100 ?%$", initial);

        SetZoom(ui, window, 50);

        var zoomed = ReadText(ui, window, ZoomId);
        Assert.NotNull(zoomed);
        Assert.Matches(@"^50 ?%$", zoomed);
    }

    // ---- C16 cursor readout ----------------------------------------------------------------------

    [Fact]
    public void Cursor_Hover_ShowsCanvasXY()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        Do(ui, () => window.CanvasInput.PointerMove(new Point(30, 40), ModifierKeys.None));

        var text = ReadText(ui, window, CursorId);
        Assert.NotNull(text);
        Assert.Equal("30 40", text);
    }

    [Fact]
    public void Cursor_DragOneItem_ShowsXYAndWxH()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui, 1920, 480);
        var a = AddImage(ui, doc, "cur-one", 10, 10, 100, 50);
        var from = Inside(doc, a);
        var to = new Point(from.X + 40, from.Y + 20);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(to, ModifierKeys.None);
        });

        var text = ReadText(ui, window, CursorId);
        Do(ui, () => window.CanvasInput.PointerUp(to, ModifierKeys.None));

        Assert.NotNull(text);
        Assert.Matches(@"^\d+ \d+  100 x 50$", text);
    }

    [Fact]
    public void Cursor_DragTwoItems_ShowsCountAndDelta()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui, 1920, 480);
        var a = AddImage(ui, doc, "cur-m-a", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "cur-m-b", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));
        Do(ui, () => Click(window, Inside(doc, b), ModifierKeys.Control));
        var from = Inside(doc, a);
        var to = new Point(from.X + 40, from.Y + 20);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(to, ModifierKeys.None);
        });

        var text = ReadText(ui, window, CursorId);
        Do(ui, () => window.CanvasInput.PointerUp(to, ModifierKeys.None));

        Assert.NotNull(text);
        Assert.Equal("2 items 40 20", text);
    }

    // ---- controls ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Edt.Status.Lang")]
    [InlineData("Edt.Status.Settings")]
    [InlineData("Edt.Status.Theme")]
    public void StatusBar_HasLanguageSettingsAndThemeControls(string id)
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        var found = ui.Invoke(() => Find(window, id));

        Assert.NotNull(found);
        Assert.IsAssignableFrom<ButtonBase>(found);
    }

    [Fact]
    public void StatusBar_RootIsPresent()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        var found = ui.Invoke(() => Find(window, BarId));

        Assert.NotNull(found);
    }

    // ---- S15 6.8 status-bar buttons (RED) -------------------------------------------------------
    // Ids proposed here: Edt.Status.Lang.Popup, Edt.Status.Lang.Item.<tag>, Edt.Status.Theme.Popup,
    // Edt.Status.Theme.Dark|Light|System. Writes go through IAppSettingsStore (Write/Read/WriteCount).
    // The editor has no settings-store, navigation or OS-theme seam yet: those tests probe the
    // intended member by reflection and fail with "seam missing" until the dev adds it.

    [Fact]
    public void Lang_OpensPopupListingInstalledLanguagePacks()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        ui.Invoke(() => { ((ToggleButton)Find(window, "Edt.Status.Lang")!).IsChecked = true; return true; });

        var popup = ui.Invoke(() => Find(window, "Edt.Status.Lang.Popup") as Popup);
        Assert.NotNull(popup);
        Assert.True(ui.Invoke(() => popup!.IsOpen));
        var items = ui.Invoke(() => CollectElements(window).Count(e => (AutomationProperties.GetAutomationId(e) ?? "").StartsWith("Edt.Status.Lang.Item.", StringComparison.Ordinal)));
        Assert.True(items >= 1, "Lang popup must list at least one installed language pack");
    }

    [Fact]
    public void Lang_PickWritesGlobalLanguageKeyOnceAndRelocalisesLive()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var store = new FakeSettingsStore();
        Assert.True(ui.Invoke(() => TrySetSeam(window, "SettingsStore", store)), "seam missing: EditorWindow.SettingsStore (IAppSettingsStore)");
        ui.Invoke(() => { ((ToggleButton)Find(window, "Edt.Status.Lang")!).IsChecked = true; return true; });

        var row = ui.Invoke(() => CollectElements(window).OfType<ButtonBase>()
            .FirstOrDefault(b => (AutomationProperties.GetAutomationId(b) ?? "").StartsWith("Edt.Status.Lang.Item.", StringComparison.Ordinal)));
        Assert.NotNull(row);
        var tag = ui.Invoke(() => AutomationProperties.GetAutomationId(row!)!["Edt.Status.Lang.Item.".Length..]);
        ClickAndPump(ui, window, row!);

        Assert.Equal(1, store.WriteCount);
        Assert.Equal(tag, store.Read("language"));
        Assert.Equal(tag, ui.Invoke(() => window.Loc?.ResolvedTag));
        var popup = ui.Invoke(() => Find(window, "Edt.Status.Lang.Popup") as Popup);
        Assert.NotNull(popup);
        Assert.False(ui.Invoke(() => popup!.IsOpen));
    }

    [Fact]
    public void Theme_PopupHasDarkLightSystemRows()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        ui.Invoke(() => { ((ToggleButton)Find(window, "Edt.Status.Theme")!).IsChecked = true; return true; });

        var popup = ui.Invoke(() => Find(window, "Edt.Status.Theme.Popup") as Popup);
        Assert.NotNull(popup);
        foreach (var row in new[] { "Edt.Status.Theme.Dark", "Edt.Status.Theme.Light", "Edt.Status.Theme.System" })
        {
            Assert.NotNull(ui.Invoke(() => Find(window, row)));
        }
    }

    [Fact]
    public void Theme_PickDarkWritesUiThemeKey()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var store = new FakeSettingsStore();
        Assert.True(ui.Invoke(() => TrySetSeam(window, "SettingsStore", store)), "seam missing: EditorWindow.SettingsStore (IAppSettingsStore)");
        ui.Invoke(() => { ((ToggleButton)Find(window, "Edt.Status.Theme")!).IsChecked = true; return true; });

        var dark = ui.Invoke(() => Find(window, "Edt.Status.Theme.Dark") as ButtonBase);
        Assert.NotNull(dark);
        ClickAndPump(ui, window, dark!);

        Assert.Equal(1, store.WriteCount);
        Assert.Equal("dark", store.Read("ui.theme"));
        Assert.Null(store.Read("language"));
    }

    [Fact]
    public void Theme_UnderOsHighContrast_ThemeRowsAreDisabled()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        var seam = typeof(EditorWindow).GetProperty("OsThemeSource", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(seam);
        ui.Invoke(() => { ((ToggleButton)Find(window, "Edt.Status.Theme")!).IsChecked = true; return true; });

        foreach (var row in new[] { "Edt.Status.Theme.Dark", "Edt.Status.Theme.Light", "Edt.Status.Theme.System" })
        {
            var el = ui.Invoke(() => Find(window, row));
            Assert.NotNull(el);
            Assert.False(ui.Invoke(() => el!.IsEnabled));
        }
    }

    [Fact]
    public void Settings_ButtonRaisesOpenSettingsRequest_WithoutNewWindow()
    {
        using var ui = new UiSession();
        var (window, _, editor) = OpenStudioWindowWithOpener(ui, 1920, 480);
        var ev = typeof(EditorWindow).GetEvent("SettingsRequested", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(ev);
        var raised = 0;
        ui.Invoke(() => { ev!.AddEventHandler(window, Delegate.CreateDelegate(ev.EventHandlerType!, new Counter(() => raised++), nameof(Counter.Invoke))); return true; });
        var windowsBefore = ui.Invoke(() => editor.Windows.Count);

        var btn = ui.Invoke(() => Find(window, "Edt.Status.Settings") as ButtonBase);
        Assert.NotNull(btn);
        ClickAndPump(ui, window, btn!);

        Assert.Equal(1, raised);
        Assert.Equal(windowsBefore, ui.Invoke(() => editor.Windows.Count));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void DisplayName_BlankTitleWithoutBinding_FallsBackToLocalisedKindName(string title)
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui, 1920, 480);
        var id = AddImage(ui, doc, "st-noname", 10, 10, 100, 50);
        ui.Invoke(() => { doc.Find(id)!.Title = title; return true; });

        var name = ui.Invoke(() => { var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!; return EditorViewModel.DisplayName(doc, id, vm.Lookup); });

        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.NotEqual(id, name);
        Assert.Equal("Image", name);
    }

    [Fact]
    public void DisplayName_NonBlankTitle_WinsOverKindName()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui, 1920, 480);
        var id = AddImage(ui, doc, "st-title", 10, 10, 100, 50);
        ui.Invoke(() => { doc.Find(id)!.Title = "Logo"; return true; });

        var name = ui.Invoke(() => { var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!; return EditorViewModel.DisplayName(doc, id, vm.Lookup); });

        Assert.Equal("Logo", name);
    }

    // ---- S15 6.8 production wiring and guards (RED) ---------------------------------------------

    [Fact]
    public void T1133_EditorOpener_HasOpenEditors_TracksWindows()
    {
        using var ui = new UiSession();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var dialogs = new FakeDialogService();
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(FindRepoRoot(), "lang"), Setting = "en" });
        var w = (MainWindow)ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(none, dialogs),
            new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            loc));
        ui.Invoke(() =>
        {
            w.BeforeEditorShow = UiSession.PlaceOffscreen;
            Assert.False(w.EditorOpener!.HasOpenEditors);
            w.EditorOpener.OpenNew("B3", 320, 240, "#FF202020");
            Assert.True(w.EditorOpener.HasOpenEditors);
            w.EditorOpener.CloseAll();
            Assert.False(w.EditorOpener.HasOpenEditors);
            return true;
        });
    }

    [Fact]
    public void T1130_MainWindow_HidesOnEditorOpen_AndRestoresOnLastClose()
    {
        using var ui = new UiSession();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var dialogs = new FakeDialogService();
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(FindRepoRoot(), "lang"), Setting = "en" });
        var w = ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(none, dialogs),
            new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            loc));
        ui.Invoke(() =>
        {
            var mw = (MainWindow)w;
            Assert.True(mw.IsVisible);
            mw.BeforeEditorShow = UiSession.PlaceOffscreen;
            mw.EditorOpener!.OpenNew("A2", 320, 240, "#FF202020");
            Assert.False(mw.IsVisible);
            mw.EditorOpener.CloseAll();
            Assert.True(mw.IsVisible);
            return true;
        });
    }

    [Fact]
    public void Shell_MainWindow_OwnsEditorOpenerWithStoreThemeAndSettingsHooks_SettingsRequestShowsSettingsPage()
    {
        using var ui = new UiSession();
        var main = BuildMainWindow(ui);

        var opener = ui.Invoke(() => FindOwnedOpener(main));
        Assert.True(opener is not null, "production wiring missing: MainWindow owns no EditorWindowOpener (none constructed in src)");
        Assert.NotNull(opener!.SettingsStore);
        Assert.NotNull(opener.OsThemeSource);
        Assert.NotNull(opener.SettingsRequested);

        ui.Invoke(() => { opener.SettingsRequested!(); return true; });

        Assert.Equal("Nav.Settings", ui.Invoke(() => ActiveNavOf(main)));
    }

    [Fact]
    public void DisplayName_KindFallbackKeys_AreLiteralsPresentInEnglishTable()
    {
        // EditorViewModel.DisplayName builds "edt.tb.add.<kind>" from Element.Kind; this guard lists the
        // loader-accepted kinds as literals and checks each one exists in lang/en.json.
        string[] kindKeys =
        {
            "edt.tb.add.image", "edt.tb.add.video", "edt.tb.add.label", "edt.tb.add.ring", "edt.tb.add.bar",
            "edt.tb.add.chart", "edt.tb.add.hand", "edt.tb.add.datetime", "edt.tb.add.weather",
        };
        // lang/en.json carries numeric "_meta.*" entries (e.g. "_meta.version": 1), so a flat
        // Dictionary<string,string> deserialize would throw. Read via JsonDocument and keep only
        // string-valued, non-"_meta." keys.
        var english = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), "lang", "en.json"))))
        {
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.StartsWith("_meta.", StringComparison.Ordinal)) continue;
                if (prop.Value.ValueKind == JsonValueKind.String)
                    english[prop.Name] = prop.Value.GetString()!;
            }
        }
        Assert.NotEmpty(english);

        var missing = kindKeys.Where(k => !english.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "kind-name keys missing from lang/en.json: " + string.Join(", ", missing));
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private sealed class Counter
    {
        private readonly Action _on;
        public Counter(Action on) => _on = on;
        public void Invoke() => _on();
    }

    private sealed class FakeSettingsStore : IAppSettingsStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public int WriteCount { get; private set; }
        public string? Read(string key) => _values.TryGetValue(key, out var v) ? v : null;
        public void Write(string key, string value) { _values[key] = value; WriteCount++; }
    }

    private static bool TrySetSeam(EditorWindow window, string name, object value)
    {
        var p = typeof(EditorWindow).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (p is null || !p.CanWrite) return false;
        p.SetValue(window, value);
        return true;
    }

    // ButtonAutomationPeer.Invoke defers the click at Input priority; a Background-priority flush after it
    // runs once that click has been dispatched, so the assertions see its effect.
    private static void ClickAndPump(UiSession ui, EditorWindow window, ButtonBase button) =>
        ui.Invoke(() =>
        {
            InvokeButton(button);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            return true;
        });

    private static MainWindow BuildMainWindow(UiSession ui)
    {
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var dialogs = new FakeDialogService();
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Alpha"), dialogs, new FakeAppSettingsStore(), null, null, null);
        var list = new DeviceListViewModel(devices, dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(FindRepoRoot(), "lang"), Setting = "en" });
        return (MainWindow)ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc));
    }

    // Production-owned opener: first property or field of MainWindow typed as the opener.
    private static EditorWindowOpener? FindOwnedOpener(MainWindow main)
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var p in typeof(MainWindow).GetProperties(All))
        {
            if (p.PropertyType == typeof(EditorWindowOpener)) return p.GetValue(main) as EditorWindowOpener;
        }
        foreach (var f in typeof(MainWindow).GetFields(All))
        {
            if (f.FieldType == typeof(EditorWindowOpener)) return f.GetValue(main) as EditorWindowOpener;
        }
        return null;
    }

    private static string? ActiveNavOf(MainWindow main)
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var rail = typeof(MainWindow).GetProperty("Rail", All)!.GetValue(main);
        return (string?)typeof(RailView).GetProperty("ActiveNav")!.GetValue(rail);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) dir = dir.Parent;
        return dir?.FullName ?? throw new FileNotFoundException("lang/en.json not found above " + AppContext.BaseDirectory);
    }

    private static void InvokeButton(ButtonBase button) =>
        ((IInvokeProvider)ButtonAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();

    private static string? ReadText(UiSession ui, EditorWindow window, string id) =>
        ui.Invoke(() =>
        {
            var el = Find(window, id);
            if (el is null) return null;
            return UIElementAutomationPeer.CreatePeerForElement(el)?.GetName();
        });

    private static FrameworkElement? Find(EditorWindow window, string id) =>
        CollectElements(window).FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static IEnumerable<FrameworkElement> CollectElements(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is FrameworkElement fe) yield return fe;
            foreach (var nested in CollectElements(child)) yield return nested;
        }
    }

    private static void SetZoom(UiSession ui, EditorWindow window, int percent)
    {
        ui.Invoke(() =>
        {
            var slider = CollectElements(window).OfType<Slider>()
                .Single(s => AutomationProperties.GetAutomationId(s) == "Edt.Zoom");
            slider.Value = percent;
            return true;
        });
        Assert.Equal(percent / 100.0, ui.Invoke(() => window.CanvasInput.Zoom), 6);
    }

    private static void Do(UiSession ui, Action work) => ui.Invoke(() => { work(); return true; });

    private static void Click(EditorWindow window, Point p, ModifierKeys mods = ModifierKeys.None)
    {
        window.CanvasInput.PointerDown(p, MouseButton.Left, mods);
        window.CanvasInput.PointerUp(p, mods);
    }

    // A point inside the element (top-left + 12 px), in canvas pixels.
    private static Point Inside(EditorDocument doc, string id)
    {
        var (x, y) = ElementGeometry.Origin(doc.Find(id)!);
        return new Point(x + 12, y + 12);
    }

    private static string AddImage(UiSession ui, EditorDocument doc, string id, int x, int y, int width, int height)
    {
        return ui.Invoke(() =>
        {
            doc.Model.Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["bg.png"] = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=")
            };
            var el = (OpenImageElement)ElementFactory.Create(doc, "image")!;
            el.Id = id;
            el.X = x;
            el.Y = y;
            el.Width = width;
            el.Height = height;
            el.Source = "bg.png";
            doc.Execute(new AddElementCommand(el));
            return id;
        });
    }

    private static (EditorWindow Window, EditorDocument Document) OpenStudioWindow(UiSession ui, int width, int height)
    {
        var (window, document, _) = OpenStudioWindowWithOpener(ui, width, height);
        return (window, document);
    }

    private static (EditorWindow Window, EditorDocument Document, EditorWindowOpener Opener) OpenStudioWindowWithOpener(UiSession ui, int width, int height, LocalizationService? loc = null)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(width, height), () => NewDocument(width, height), new FakeDialogService(), loc) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenTheme("Alpha");
            return true;
        });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var document = ui.Invoke(() => window.Document);
        Assert.NotNull(document);
        return (window, document!, editor);
    }

    private static EditorDocument NewDocument(int width, int height) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new FixedClock());

    [Fact]
    public void T1135_CreateEditorRecovery_UsesLocalizedStrings()
    {
        using var ui = new UiSession();
        var loc = ShellModel.LoadShipped();
        var at = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        ui.Invoke(() =>
        {
            var dlg = OpenTurzx.App.Dialogs.DialogWindow.CreateEditorRecovery(loc, "MyTheme", at);
            Assert.Equal("Dlg.EditorRecovery", AutomationProperties.GetAutomationId(dlg));
            Assert.Equal(loc.Get("edt.dlg.restore.title"), dlg.Title);
            dlg.Close();
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T1135_StartupRecovery_RestoresOrDiscardsEntry(bool restore)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t1135-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var clock = new FixedClock();
            var fs = new DiskEditorFileSystem();
            var autosave = new AutosaveService(fs, clock, dir);
            var doc = new EditorDocument(new OpenThemeDocument { Name = "CrashTheme", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, clock);
            doc.History.MarkUnsaved();
            Assert.True(autosave.Tick("CrashTheme", doc, dirty: true, force: true));
            Assert.Single(autosave.ListRecovery());

            using var ui = new UiSession();
            string? promptedName = null;
            var opener = new EditorWindowOpener(() => null, _ => NewDocument(320, 240), () => NewDocument(320, 240), new FakeDialogService())
            {
                BeforeShow = UiSession.PlaceOffscreen,
                RecoveryFolder = dir,
                RecoveryPrompt = (name, _) => { promptedName = name; return restore; },
            };
            ui.Invoke(() => opener.OpenNew());
            Assert.Equal("CrashTheme", promptedName);
            Assert.Empty(autosave.ListRecovery());
            var opened = ui.Invoke(() => opener.Windows.Single().Document!.Model.Name);
            Assert.Equal(restore ? "CrashTheme" : "Test", opened);
            ui.Invoke(() => opener.CloseAll());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class SteppingClock : IEditorClock
    {
        private DateTimeOffset _now = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow { get { _now = _now.AddSeconds(61); return _now; } }
    }

    // T1255: runs the body with an editor whose recovery folder is a plain file, so every write fails until it is deleted.
    private static string[] RunAutosaveFailure(Action<UiSession, EditorWindow, string, string> body, bool dirty)
    {
        var temp = Path.Combine(Path.GetTempPath(), "ot-t1255-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var blocked = Path.Combine(temp, "recovery");
            File.WriteAllText(blocked, "x");
            var logDir = Path.Combine(temp, "logs");
            using (var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir }))
            {
                using var ui = new UiSession();
                var loc = ShellModel.LoadShipped();
                var (window, _, _) = OpenStudioWindowWithOpener(ui, 320, 240, loc);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                Do(ui, () =>
                {
                    window.AppLog = log;
                    typeof(EditorWindow).GetField("_autosave", flags)!.SetValue(window,
                        new AutosaveService(new DiskEditorFileSystem(), new SteppingClock(), blocked));
                    var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", flags)!.GetValue(window)!;
                    if (dirty) vm.MenuCommands["Add.Text"]!.Execute(null);
                });
                body(ui, window, blocked, loc.Get("edt.msg.autosavefail"));
                Do(ui, () =>
                {
                    var tracker = typeof(EditorWindow).GetField("_dirty", flags)!.GetValue(window)!;
                    tracker.GetType().GetMethod("MarkSaved")!.Invoke(tracker, null);
                    window.Close();
                });
            }
            return Directory.GetFiles(logDir, "app-*.log")
                .SelectMany(File.ReadAllLines)
                .Where(l => l.Contains("autosave Safety copy could not be saved", StringComparison.Ordinal))
                .ToArray();
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    [Fact]
    public void T1255_WriteFailure_LogsOncePerRow_ShowsText_SuccessClears()
    {
        var lines = RunAutosaveFailure((ui, window, blocked, expected) =>
        {
            Do(ui, () => { window.AutosaveTick(); window.AutosaveTick(); window.AutosaveTick(); });
            Assert.Equal(expected, ReadText(ui, window, "Edt.Status.Message"));

            File.Delete(blocked);
            Do(ui, () => window.AutosaveTick());
            Assert.Equal("", ReadText(ui, window, "Edt.Status.Message"));

            Directory.Delete(blocked, true);
            File.WriteAllText(blocked, "x");
            Do(ui, () => window.AutosaveTick());
            Assert.Equal(expected, ReadText(ui, window, "Edt.Status.Message"));

            Do(ui, () => window.StatusStrip.SetMessage("other"));
            File.Delete(blocked);
            Do(ui, () => window.AutosaveTick());
            Assert.Equal("other", ReadText(ui, window, "Edt.Status.Message"));
        }, dirty: true);
        Assert.Equal(2, lines.Length);
    }

    [Fact]
    public void T1255_NothingToSave_NoTextNoLog()
    {
        var lines = RunAutosaveFailure((ui, window, _, expected) =>
        {
            Do(ui, () => { window.AutosaveTick(); window.AutosaveTick(); window.AutosaveTick(force: true); });
            Assert.NotEqual(expected, ReadText(ui, window, "Edt.Status.Message"));
        }, dirty: false);
        Assert.Empty(lines);
    }

    [Fact]
    public void T1255_ForceClose_WithFailingFolder_ClosesAndLogs()
    {
        var lines = RunAutosaveFailure((ui, window, _, _) =>
        {
            bool closed = false;
            Do(ui, () => { window.Closed += (_, _) => closed = true; window.ForceClose(); });
            Assert.True(closed);
        }, dirty: true);
        Assert.Single(lines);
    }
}
