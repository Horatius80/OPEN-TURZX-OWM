// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenTurzx.App.Editor;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

// S15 P12 on-demand renderer for the real EditorWindow (excluded from tools\test.ps1 via Category!=Screenshots).
// Landscape 1920x480 (8.8" panel) and portrait 480x1920 themes are built with ElementFactory and the sample source.
// Windows are off-screen and non-activating; every frame is captured through RenderTargetBitmap (no screen copy, no input).
// Usage: set OPENTURZX_SCREENSHOT_DIR=<absolute dir> and run dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class EditorScreenshotsP12Tests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string SampleKey = "cpu.temp";

    private sealed class ShotClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public void Landscape_light_with_ring_selected_and_sample_panel() =>
        Run("landscape-light", ThemeMode.Light, Landscape(), (ui, w, d) => { SelectOne(ui, w, d, "ring"); ToggleSample(ui, w); });

    [Fact]
    public void Landscape_dark_with_ring_selected_and_sample_panel() =>
        Run("landscape-dark", ThemeMode.Dark, Landscape(), (ui, w, d) => { SelectOne(ui, w, d, "ring"); ToggleSample(ui, w); });

    [Fact]
    public void Portrait_light_multiselect_group_frame_and_statusbar() =>
        Run("portrait-light-multiselect", ThemeMode.Light, Portrait(), (ui, w, d) => SelectTwo(ui, w, d, "bar", "ring"));

    [Fact]
    public void Portrait_high_contrast_multiselect() =>
        Run("portrait-highcontrast-multiselect", ThemeMode.HighContrast, Portrait(), (ui, w, d) => SelectTwo(ui, w, d, "bar", "ring"));

    [Fact]
    public void Landscape_preview_window_light()
    {
        var dir = ShotDir();
        using var ui = new UiSession();
        var doc = Landscape();
        var w = OpenEditor(ui, doc, ThemeMode.Light);
        try
        {
            UiNavigation.InvokeControl(ui, w, "Edt.Tb.Data.Preview");
            var preview = ui.Invoke(() => w.OwnedWindows.OfType<Window>().FirstOrDefault(x => x.GetType().Name == "PreviewWindow"));
            Assert.NotNull(preview);
            ui.Invoke(() =>
            {
                preview!.Left = StudioTestHost.OffscreenCoord;
                preview.Top = StudioTestHost.OffscreenCoord;
                Settle(preview);
                Assert.True(preview.ActualWidth > 0 && preview.ActualHeight > 0, "preview: zero-size window.");
                var root = preview.Content as FrameworkElement;
                Assert.NotNull(root);
                root!.UpdateLayout();
                Assert.True(root.ActualWidth > 0 && root.ActualHeight > 0, "preview: zero-size content element.");
                WritePng(root, root.ActualWidth, root.ActualHeight, Path.Combine(dir, "landscape-preview-light.png"), "preview");
                preview.Close();
                return true;
            });
        }
        finally
        {
            ui.Invoke(() => { w.Close(); return true; });
        }
        AssertPngs(dir, "landscape-preview-light.png");
    }

    [Fact]
    public void Landscape_binding_picker_dropdown_grouped_light()
    {
        var dir = ShotDir();
        using var ui = new UiSession();
        var doc = Landscape();
        var w = OpenEditor(ui, doc, ThemeMode.Light);
        try
        {
            SelectOne(ui, w, doc, "label");
            ui.Invoke(() =>
            {
                var box = (ComboBox)FindId(w, "Edt.Binding.Pick")!;
                Assert.True(box.IsEnabled, "binding picker must be enabled with one element selected.");
                box.IsDropDownOpen = true;
                Settle(w);
                var groups = box.Items.OfType<ComboBoxItem>().Count(i => !i.IsEnabled);
                Assert.True(groups >= 1, "binding picker must list grouped (disabled header) names.");
                var pop = FindFirst<Popup>(box);
                Assert.NotNull(pop);
                Assert.True(pop!.IsOpen, "binding picker popup did not open.");
                var child = (FrameworkElement)pop.Child;
                child.UpdateLayout();
                WritePng(child, child.ActualWidth, child.ActualHeight, Path.Combine(dir, "landscape-binding-picker-open-light.png"), "binding picker");
                box.IsDropDownOpen = false;
                return true;
            });
        }
        finally
        {
            ui.Invoke(() => { w.Close(); return true; });
        }
        AssertPngs(dir, "landscape-binding-picker-open-light.png");
    }

    // T692 (T383 follow-up): VISUAL evidence for the SubBox (disk sub picker) next to BindingBox, dark + light.
    [Fact]
    public void Landscape_subbox_disk_binding_dark_and_light()
    {
        var dir = ShotDir();
        foreach (var (name, mode) in new[] { ("landscape-subbox-dark", ThemeMode.Dark), ("landscape-subbox-light", ThemeMode.Light) })
        {
            using var ui = new UiSession();
            var doc = Landscape();
            var ring = doc.Elements.First(e => e.Kind == "ring");
            ring.Binding = new OpenBinding { Key = "disk.volume.used", Sub = "E", Min = 0, Max = 100 };
            var w = OpenEditor(ui, doc, mode);
            try
            {
                SelectOne(ui, w, doc, "ring");
                ui.Invoke(() =>
                {
                    Settle(w);
                    var sub = (ComboBox)FindId(w, "Edt.Binding.Sub")!;
                    var pick = (ComboBox)FindId(w, "Edt.Binding.Pick")!;
                    Assert.Equal(Visibility.Visible, sub.Visibility);
                    Assert.True(sub.ActualWidth > 0 && sub.ActualHeight > 0, "SubBox has no rendered size.");
                    Assert.Equal("E", sub.SelectedValue);
                    // The inspector is a ScrollViewer; scroll the binding row into view so the shot shows BindingBox + SubBox together.
                    ScrollViewer? scroller = null;
                    for (var d = System.Windows.Media.VisualTreeHelper.GetParent(pick); d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
                        if (d is ScrollViewer sv) { scroller = sv; break; }
                    Assert.NotNull(scroller);
                    scroller!.ScrollToVerticalOffset(scroller.ScrollableHeight);
                    sub.BringIntoView();
                    Settle(w);
                    Assert.True(scroller.VerticalOffset > 0, $"inspector did not scroll (offset {scroller.VerticalOffset}, extent {scroller.ExtentHeight}, viewport {scroller.ViewportHeight}).");
                    // Alignment check: SubBox sits directly under BindingBox in the inspector stack.
                    var subTop = sub.TransformToVisual(w).Transform(new Point(0, 0)).Y;
                    var pickTop = pick.TransformToVisual(w).Transform(new Point(0, 0)).Y;
                    Assert.True(subTop > pickTop, $"SubBox ({subTop}) must render below BindingBox ({pickTop}).");
                    var rtb = WriteWindowPng(w, Path.Combine(dir, name + ".png"), name);
                    AssertBottomRowIsStatusBar(rtb, ((SolidColorBrush)w.FindResource("Studio.Surface")).Color, name);
                    return true;
                });
            }
            finally
            {
                ui.Invoke(() => { w.Close(); return true; });
            }
            AssertPngs(dir, name + ".png");
        }
    }

    [Fact]
    public void Landscape_lang_popup_open_german_live_relocalised()
    {
        var dir = ShotDir();
        using var ui = new UiSession();
        var w = OpenEditor(ui, Landscape(), ThemeMode.Light);
        try
        {
            // Live relocalisation: pick German through the status-bar item (same routed Click a user would raise).
            ui.Invoke(() =>
            {
                ((ToggleButton)FindId(w, "Edt.Status.Lang")!).IsChecked = true;
                Settle(w);
                var item = (Button)FindId(w, "Edt.Status.Lang.Item.de")!;
                Assert.NotNull(item);
                item.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Settle(w);
                Assert.NotNull(w.Loc);
                Assert.Contains("de", w.Loc!.LoadedTags);
                Assert.Equal("de", w.Loc.ResolvedTag);
                return true;
            });
            ui.Invoke(() =>
            {
                ((ToggleButton)FindId(w, "Edt.Status.Lang")!).IsChecked = true;
                Settle(w);
                var pop = (Popup?)FindId(w, "Edt.Status.Lang.Popup") ?? FindFirst<Popup>(FindId(w, "Edt.Status.Lang"));
                Assert.NotNull(pop);
                Assert.True(pop!.IsOpen, "lang popup did not open.");
                var child = (FrameworkElement)pop.Child;
                child.UpdateLayout();
                WritePng(child, child.ActualWidth, child.ActualHeight, Path.Combine(dir, "landscape-lang-popup-de.png"), "lang popup");
                WriteWindowPng(w, Path.Combine(dir, "landscape-lang-de.png"), "lang window");
                ((ToggleButton)FindId(w, "Edt.Status.Lang")!).IsChecked = false;
                return true;
            });
        }
        finally
        {
            ui.Invoke(() => { w.Close(); return true; });
        }
        AssertPngs(dir, "landscape-lang-popup-de.png", "landscape-lang-de.png");
    }

    // ---- scenario runner -----------------------------------------------------------------------

    private static void Run(string name, ThemeMode mode, EditorDocument doc, Action<UiSession, EditorWindow, EditorDocument> arrange)
    {
        var dir = ShotDir();
        using var ui = new UiSession();
        var w = OpenEditor(ui, doc, mode);
        try
        {
            arrange(ui, w, doc);
            ui.Invoke(() =>
            {
                Settle(w);
                Assert.True(w.ActualWidth > 0 && w.ActualHeight > 0, $"{name}: zero-size editor ({w.ActualWidth}x{w.ActualHeight}).");
                WriteWindowPng(w, Path.Combine(dir, name + ".png"), name);
                return true;
            });
        }
        finally
        {
            ui.Invoke(() => { w.Close(); return true; });
        }
        AssertPngs(dir, name + ".png");
    }

    private static EditorWindow OpenEditor(UiSession ui, EditorDocument doc, ThemeMode mode)
    {
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Single();
        ui.Invoke(() =>
        {
            w.Left = StudioTestHost.OffscreenCoord;
            w.Top = StudioTestHost.OffscreenCoord;
            ThemeManager.Apply(mode, w.Resources);
            Settle(w);
            return true;
        });
        return w;
    }

    // ---- themes (ElementFactory + sample source only) -------------------------------------------

    private static EditorDocument Landscape() => BuildTheme(1920, 480, new (string Kind, int X, int Y)[]
    {
        ("label", 40, 60), ("bar", 320, 60), ("ring", 620, 40), ("chart", 920, 40), ("datetime", 1320, 60), ("weather", 1620, 40),
    });

    private static EditorDocument Portrait() => BuildTheme(480, 1920, new (string Kind, int X, int Y)[]
    {
        ("label", 40, 60), ("bar", 40, 300), ("ring", 240, 300), ("chart", 40, 700), ("datetime", 40, 1200), ("weather", 40, 1500),
    });

    private static EditorDocument BuildTheme(int width, int height, (string Kind, int X, int Y)[] layout)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "P12 shot", Canvas = new OpenCanvas { Width = width, Height = height } }, new ShotClock());
        foreach (var (kind, x, y) in layout)
        {
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException($"ElementFactory returned null for {kind}.");
            el.X = x;
            el.Y = y;
            el.Visible = true;
            el.Binding ??= new OpenBinding { Key = SampleKey, Sub = string.Empty, Min = 0, Max = 100 };
            el.Binding.Key = SampleKey;
            doc.Execute(new AddElementCommand(el));
        }
        return doc;
    }

    // ---- interaction (programmatic only: selection model, routed Click, ComboBox/ToggleButton state) ----

    private static string IdOf(EditorDocument doc, string kind) => doc.Elements.First(e => e.Kind == kind).Id;

    private static void SelectOne(UiSession ui, EditorWindow w, EditorDocument doc, string kind) =>
        ui.Invoke(() =>
        {
            ClickAt(w, doc, kind, ModifierKeys.None);
            Assert.True(doc.Selection.Ids.SequenceEqual(new[] { IdOf(doc, kind) }), $"select {kind}: got [{string.Join(",", doc.Selection.Ids)}] want {IdOf(doc, kind)}; box {ElementGeometry.BoxSize(doc.Find(IdOf(doc, kind))!)} org {ElementGeometry.Origin(doc.Find(IdOf(doc, kind))!)} vis {doc.Find(IdOf(doc, kind))!.Visible}; elems {string.Join(",", doc.Elements.Select(e => e.Id + "@" + e.X + "," + e.Y))}");
            return true;
        });

    private static void SelectTwo(UiSession ui, EditorWindow w, EditorDocument doc, string a, string b) =>
        ui.Invoke(() =>
        {
            ClickAt(w, doc, a, ModifierKeys.None);
            ClickAt(w, doc, b, ModifierKeys.Shift);
            Assert.Equal(2, doc.Selection.Ids.Count);
            return true;
        });

    private static void ClickAt(EditorWindow w, EditorDocument doc, string kind, ModifierKeys mods)
    {
        var (x, y) = ElementGeometry.Origin(doc.Find(IdOf(doc, kind))!);
        var (bw, bh) = ElementGeometry.BoxSize(doc.Find(IdOf(doc, kind))!);
        var id = IdOf(doc, kind);
        // Rings are hollow and arc-hit-tested by the window context: probe the centre, then points around the ring, and
        // keep the first probe where the product CanvasInput actually selects this element.
        var probes = new List<(double, double)> { (bw / 2, bh / 2) };
        for (int deg = 0; deg < 360; deg += 30)
        {
            var rad = deg * Math.PI / 180;
            foreach (var f in new[] { 0.5, 0.45, 0.4 })
                probes.Add((bw / 2 + Math.Cos(rad) * bw * f, bh / 2 + Math.Sin(rad) * bh * f));
        }
        probes.Add((12, 12));
        foreach (var (px, py) in probes)
        {
            var p = new Point(x + px, y + py);
            w.CanvasInput.PointerDown(p, MouseButton.Left, mods);
            w.CanvasInput.PointerUp(p, mods);
            if (doc.Selection.Ids.Contains(id)) return;
        }
    }

    private static void ToggleSample(UiSession ui, EditorWindow w)
    {
        ui.Invoke(() =>
        {
            // The toolbar button exposes no UIA Invoke pattern; raise the same routed Click the button handler listens to.
            var b = (ButtonBase)FindId(w, "Edt.Tb.Data.SamplePanel")!;
            b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Settle(w);
            var panel = FindId(w, "Edt.Sample.Panel");
            Assert.NotNull(panel);
            Assert.Equal(Visibility.Visible, panel!.Visibility);
            return true;
        });
    }

    private static string ShotDir()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Screenshot renderer is on-demand only: set {EnvVar} to an absolute output directory.");
        Assert.True(Path.IsPathRooted(dir), $"{EnvVar} must be an absolute path.");
        Directory.CreateDirectory(dir!);
        return dir!;
    }

    private static void AssertPngs(string dir, params string[] names)
    {
        foreach (var n in names)
        {
            var file = Path.Combine(dir, n);
            Assert.True(File.Exists(file) && new FileInfo(file).Length > 0, $"{file} not written.");
            using var fs = File.OpenRead(file);
            var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Assert.True(frame.PixelWidth > 0 && frame.PixelHeight > 0, $"{file} decodes to an empty image.");
        }
    }

    private static void Settle(Window w)
    {
        w.UpdateLayout();
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
    }

    private static FrameworkElement? FindId(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && System.Windows.Automation.AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var h = FindId(c, id);
            if (h is not null) return h;
        }
        return null;
    }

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

    // T694: the status bar (Studio.Surface) must be the last pixel row - no unpainted band below it.
    private static void AssertBottomRowIsStatusBar(RenderTargetBitmap rtb, Color expected, string label)
    {
        int w = rtb.PixelWidth, h = rtb.PixelHeight;
        Assert.True(w > 0 && h > 1, $"{label}: render too small ({w}x{h}).");
        var row = new byte[w * 4];
        rtb.CopyPixels(new Int32Rect(0, h - 1, w, 1), row, w * 4, 0);
        for (int o = 0; o < row.Length; o += 4) // Pbgra32: B,G,R,A
            Assert.True(row[o + 3] == 255 && row[o + 2] == expected.R && row[o + 1] == expected.G && row[o] == expected.B,
                $"{label}: bottom row px {o / 4} is BGRA({row[o]},{row[o + 1]},{row[o + 2]},{row[o + 3]}), expected status bar #{expected.R:X2}{expected.G:X2}{expected.B:X2}.");
    }

    // Render the content element at its own size: the Window visual leaves an unpainted non-client strip (T240/T694).
    private static RenderTargetBitmap WriteWindowPng(Window w, string file, string label)
    {
        var content = (FrameworkElement)w.Content;
        return WritePng(content, content.ActualWidth, content.ActualHeight, file, label);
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
}
