// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T517 (S50 E07): Add > DynamicBar through the real EditorWindow via peers.
// OLD behaviour (ThemeStudio ItemOps.cs:45, MainViewModel.Items.cs:239-274, GraphDynamicBar.cs:75-113): 1 undo step, selected, bound CPUCLOCK_G,
// 200x8, radius 4, border 1, knob 20, ltr, Gray/Gray colours, centred after add, rate 0.042 -> 8% min fill (16 px), slider 0 -> no fill.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E07AddDynamicBarE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    private static FrameworkElement Logical(Window w, string id) =>
        FindLogical(w, id) ?? throw new InvalidOperationException($"AutomationId '{id}' not found in logical tree.");

    private static EditorDocument BuildDoc((string Kind, int X, int Y)[] layout)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E07", Canvas = new OpenCanvas { Width = 1920, Height = 480 }, Background = "#FF101010" }, new FixedClock());
        foreach (var (kind, x, y) in layout)
        {
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException($"ElementFactory returned null for {kind}.");
            el.X = x; el.Y = y; el.Visible = true;
            el.Binding ??= new OpenBinding { Key = "cpu.usage", Sub = string.Empty, Min = 0, Max = 100 };
            doc.Execute(new AddElementCommand(el));
        }
        return doc;
    }

    private static EditorDocument TwoFixture() => BuildDoc(new (string Kind, int X, int Y)[] { ("bar", 320, 60), ("ring", 620, 40) });

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E07"), name);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static int Count(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Elements.Count);
    private static int LayerCount(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => EditorE2EKit.ElementRowCount(w));
    private static string Text(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() => ((TextBlock)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException(id))).Text);
    private static bool LayerSelected(UiSession ui, EditorWindow w, int n) =>
        ui.Invoke(() => ((ListBoxItem)(EditorE2EKit.FindById(w, "Edt.Layers." + n) ?? throw new InvalidOperationException("layer " + n))).IsSelected);
    private static ToggleState AddState(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)Logical(w, "Edt.Tb.Add"))!
            .GetPattern(PatternInterface.Toggle)).ToggleState);
    private static OpenBarElement Top(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => (OpenBarElement)w.Document!.Elements.Last());

    private static void AddBar(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Add");
        ui.Invoke(() =>
        {
            var invoke = (IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)Logical(w, "Edt.Tb.Add.DynamicBar"))!.GetPattern(PatternInterface.Invoke);
            invoke.Invoke();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static string PickText(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var box = (ComboBox)(EditorE2EKit.FindById(w, "Edt.Binding.Pick") ?? throw new InvalidOperationException("Edt.Binding.Pick"));
            return box.SelectedItem?.ToString() ?? string.Empty;
        });

    private static RenderGeometryContext Ctx() => new(new WpfTextRasterizer(), new TelemetrySampleSource(TelemetrySourceMode.Fake), DateTime.Now);

    private static (double L, double T, double R, double B) BoundsOf(UiSession ui, OpenElement el) =>
        ui.Invoke(() => ElementGeometry.Bounds(el, Ctx()));

    // Direction combo (Edt.Prop.direction): select through the ComboBox selection (raises the product SelectionChanged -> Run).
    private static string DirectionShown(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var c = (ComboBox)(EditorE2EKit.FindById(w, "Edt.Prop.direction") ?? throw new InvalidOperationException("Edt.Prop.direction"));
            return (string)c.SelectedItem;
        });

    private static void SetDirection(UiSession ui, EditorWindow w, string dir) =>
        ui.Invoke(() =>
        {
            var c = (ComboBox)(EditorE2EKit.FindById(w, "Edt.Prop.direction") ?? throw new InvalidOperationException("Edt.Prop.direction"));
            string shown = w.Loc!.Get("edt.val.direction." + dir);
            Assert.Contains(shown, c.Items.Cast<string>());
            c.SelectedItem = shown;
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });


    private static (int W, int H, byte[] Px) ReadPng(string path)
    {
        using var fs = File.OpenRead(path);
        var f = BitmapFrame.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bgra = new FormatConvertedBitmap(f, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var px = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(px, stride, 0);
        return (bgra.PixelWidth, bgra.PixelHeight, px);
    }

    // Largest number of differing pixels on one canvas row between two PNGs (fill width in px at 1:1; 0 = identical images).
    private static int MaxRowDiff(string a, string b)
    {
        var (w, h, pa) = ReadPng(a);
        var (w2, h2, pb) = ReadPng(b);
        Assert.Equal((w, h), (w2, h2));
        int best = 0;
        for (int y = 0; y < h; y++)
        {
            int n = 0;
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                if (pa[i] != pb[i] || pa[i + 1] != pb[i + 1] || pa[i + 2] != pb[i + 2]) n++;
            }
            best = Math.Max(best, n);
        }
        return best;
    }

    private static void SetSlider(UiSession ui, EditorWindow w, double v) =>
        ui.Invoke(() =>
        {
            var s = (Slider)(EditorE2EKit.FindById(w, "Edt.Sample.Slider.CPUCLOCK_G") ?? throw new InvalidOperationException("slider"));
            s.Value = v;
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });

    // Native 1:1 canvas bitmap (not the zoomed element render) so row-diff counts render pixels.
    private static string Canvas(UiSession ui, EditorWindow w, string name) =>
        ui.Invoke(() =>
        {
            var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var fs = File.Create(Shot(name));
            enc.Save(fs);
            return Shot(name);
        });

    [Fact]
    public void E07_AddDynamicBar_Adds_Selected_Bound_Bar_One_Undo_Step()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
            Assert.Equal(n0, LayerCount(ui, w));
            AddBar(ui, w);
            Assert.Equal(n0 + 1, Count(ui, w));
            Assert.Equal("bar", ui.Invoke(() => w.Document!.Elements.Last().Kind));
            Assert.Equal(n0 + 1, LayerCount(ui, w));
            Assert.Equal(EditorE2EKit.KindName(ui, w, "bar"), Text(ui, w, "Edt.Layers.0.Kind"));
            Assert.True(LayerSelected(ui, w, 0));
            var id = ui.Invoke(() => w.Document!.Elements.Last().Id);
            Assert.Equal(new[] { id }, ui.Invoke(() => w.Document!.Selection.Ids.ToArray()));
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
            Assert.Equal(ToggleState.Off, AddState(ui, w));
            Assert.False(ui.Invoke(() => w.Document!.History.IsAtSavedPoint));
            Assert.Equal("CPUCLOCK_G", Top(ui, w).Binding?.Key);
            Assert.Equal(string.Empty, Top(ui, w).Binding?.Sub);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E07-after-add.png"));
            Canvas(ui, w, "E07-canvas.png");
            Assert.True(File.Exists(Shot("E07-after-add.png")) && File.Exists(Shot("E07-canvas.png")));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E07_Default_Geometry_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            var el = Top(ui, w);
            Assert.Equal((200, 8, 4, 1, 20, "ltr"), (el.Length, el.Thickness, el.CornerRadius, el.BorderWidth, el.KnobSize, el.Direction));
            Assert.True(el.TrackVisible);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    // PARITY: OLD FrontColor/BackColor Gray (GraphDynamicBar.cs:81-82).
    [Fact]
    public void E07_Default_Colours_Gray_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            var el = Top(ui, w);
            Assert.Equal(("#808080", "#808080"), (el.FillColor.ToUpperInvariant(), el.TrackColor.ToUpperInvariant()));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    // PARITY: OLD CenterItem after add (Items.cs:274); Add.DynamicBar uses AddCentred.
    [Fact]
    public void E07_New_Bar_Is_Centred_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            var el = Top(ui, w);
            var (l, t, r, b) = BoundsOf(ui, el);
            double cx = (l + r) / 2.0, cy = (t + b) / 2.0;
            Assert.True(Math.Abs(cx - 960) <= 1 && Math.Abs(cy - 240) <= 1, $"centre ({cx}, {cy}) != (960, 240); X={el.X} Y={el.Y}");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    // PARITY: OLD rate 4.2/100 -> 8% min = 16 px fill, slider 0 -> none (GraphDynamicBar.cs:110-113).
    [Fact]
    public void E07_Sample_Slider_Drives_Fill_In_Preview()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            var bind = Top(ui, w).Binding!;
            // Click event (not the Toggle peer) so the editor wires the sample panel Changed -> canvas refresh.
            ui.Invoke(() => { ((System.Windows.Controls.Primitives.ButtonBase)EditorE2EKit.FindById(w, "Edt.Tb.Data.SamplePanel")!).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return true; });
            ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
            int d = UndoDepth(ui, w);
            SetSlider(ui, w, 0);
            var p0 = Canvas(ui, w, "E07-fill-0.png");
            SetSlider(ui, w, 4.2);
            var pd = Canvas(ui, w, "E07-fill-default.png");
            SetSlider(ui, w, 6);
            var p6 = Canvas(ui, w, "E07-fill-6.png");
            Assert.Equal(d, UndoDepth(ui, w));
            int fillDefault = MaxRowDiff(p0, pd), fill6 = MaxRowDiff(p0, p6);
            Assert.True(bind.Max > 0, $"Binding.Max={bind.Max} (rate undefined, span 0)");
            Assert.True(fillDefault >= 16, $"default fill row-diff {fillDefault} < 16 px (OLD 8% min)");
            Assert.True(fill6 >= 16, $"slider 6 row-diff {fill6} < 16 px");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    // T608: opening the sample panel through the UIA Toggle peer only (never RaiseEvent(Click))
    // must still wire SamplePanel.Changed -> RefreshCanvas, so a slider move redraws the canvas.
    [Fact]
    public void E07_Sample_Panel_UIA_Toggle_Only_Slider_Refreshes_Canvas()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            // Toggle peer only: no ClickEvent, no IsChecked assignment by the test.
            ui.Invoke(() => { ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(
                (UIElement)EditorE2EKit.FindById(w, "Edt.Tb.Data.SamplePanel")!)!
                .GetPattern(PatternInterface.Toggle))!.Toggle();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return true; });
            Assert.Equal(ToggleState.On, ui.Invoke(() => ((ToggleButton)EditorE2EKit.FindById(w, "Edt.Tb.Data.SamplePanel")!).IsChecked == true ? ToggleState.On : ToggleState.Off));
            int d = UndoDepth(ui, w);
            SetSlider(ui, w, 0);
            var p0 = Canvas(ui, w, "E07-uia-toggle-0.png");
            SetSlider(ui, w, 6);
            var p6 = Canvas(ui, w, "E07-uia-toggle-6.png");
            Assert.Equal(d, UndoDepth(ui, w));
            int diff = MaxRowDiff(p0, p6);
            Assert.True(diff >= 16, $"UIA-toggle-only slider change did not refresh canvas (row-diff {diff} < 16 px)");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E07_Direction_Combo_Changes_Direction()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            int d1 = UndoDepth(ui, w);
            Assert.Equal(ui.Invoke(() => w.Loc!.Get("edt.val.direction.ltr")), DirectionShown(ui, w));
            var (l, t, r, b) = BoundsOf(ui, Top(ui, w));
            Assert.Equal((200.0, 8.0), (r - l, b - t));
            SetDirection(ui, w, "ttb");
            Assert.Equal("ttb", Top(ui, w).Direction);
            var (l2, t2, r2, b2) = BoundsOf(ui, Top(ui, w));
            Assert.Equal((8.0, 200.0), (r2 - l2, b2 - t2));
            Assert.Equal(d1 + 1, UndoDepth(ui, w));
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal("ltr", Top(ui, w).Direction);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E07_Binding_Pick_Shows_Cpuclock_G()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            Assert.True(ui.Invoke(() => ((ComboBox)EditorE2EKit.FindById(w, "Edt.Binding.Pick")!).IsEnabled));
            var shown = PickText(ui, w);
            Assert.Equal(DataNames.Of("CPUCLOCK_G"), shown);
            Assert.NotEqual("none", shown);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E07_Undo_Redo()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
            AddBar(ui, w);
            var id = ui.Invoke(() => w.Document!.Elements.Last().Id);
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal(n0, Count(ui, w));
            Assert.DoesNotContain(id, ui.Invoke(() => w.Document!.Elements.Select(e => e.Id).ToArray()));
            Assert.Equal(d0, UndoDepth(ui, w));
            Assert.Equal(n0, LayerCount(ui, w));
            Assert.False(ui.Invoke(() => ((ComboBox)EditorE2EKit.FindById(w, "Edt.Binding.Pick")!).IsEnabled));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E07-after-undo.png"));
            Assert.True(File.Exists(Shot("E07-after-undo.png")));
            EditorE2EKit.Invoke(ui, w, "Edt.Redo");
            Assert.Equal(n0 + 1, Count(ui, w));
            Assert.Equal(id, ui.Invoke(() => w.Document!.Elements.Last().Id));
            var el = Top(ui, w);
            Assert.Equal(("bar", "CPUCLOCK_G", "ltr", 200, 8), (el.Kind, el.Binding?.Key, el.Direction, el.Length, el.Thickness));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E07_Save_Reopen_Keeps_Kind_Bind_Props()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        var dir = EditorE2EKit.TempDir();
        try
        {
            AddBar(ui, w);
            SetDirection(ui, w, "rtl");
            var before = Top(ui, w);
            var path = Path.Combine(dir, "e07.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            using (var zip = ZipFile.OpenRead(path))
            {
                using var sr = new StreamReader(zip.GetEntry("theme.json")!.Open());
                var json = sr.ReadToEnd();
                Assert.Contains("\"bar\"", json);
                Assert.Contains("\"direction\":\"rtl\"", json.Replace(" ", ""));
                Assert.Contains("\"knobSize\":20", json.Replace(" ", ""));
                Assert.Contains("\"binding\"", json);
            }
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                var after = (OpenBarElement)ui.Invoke(() => doc2.Elements.Single(e => e.Id == before.Id));
                Assert.Equal("bar", after.Kind);
                Assert.Equal((before.X, before.Y), (after.X, after.Y));
                Assert.Equal((before.Binding!.Key, before.Binding.Sub, before.Binding.Max), (after.Binding!.Key, after.Binding.Sub, after.Binding.Max));
                Assert.Equal("rtl", after.Direction);
                Assert.Equal((before.Length, before.Thickness, before.CornerRadius, before.KnobSize, before.BorderWidth),
                    (after.Length, after.Thickness, after.CornerRadius, after.KnobSize, after.BorderWidth));
                Assert.Equal(before.FillColor, after.FillColor, ignoreCase: true);
                Assert.Equal(before.TrackColor, after.TrackColor, ignoreCase: true);
                Assert.Equal(EditorE2EKit.KindName(ui, w2, "bar"), Text(ui, w2, "Edt.Layers.0.Kind"));
            }
            finally { EditorE2EKit.CloseAll(ui, null, w2); }
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    [Fact]
    public void E07_Add_Twice_Two_Steps()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int d0 = UndoDepth(ui, w);
            AddBar(ui, w);
            var first = ui.Invoke(() => w.Document!.Elements.Last().Id);
            AddBar(ui, w);
            var second = ui.Invoke(() => w.Document!.Elements.Last().Id);
            Assert.NotEqual(first, second);
            Assert.Equal(d0 + 2, UndoDepth(ui, w));
            Assert.True(LayerSelected(ui, w, 0));
            Assert.False(LayerSelected(ui, w, 1));
            Assert.Equal(second, ui.Invoke(() => w.Document!.Selection.Ids.Single()));
            Assert.Equal(EditorE2EKit.KindName(ui, w, "bar"), Text(ui, w, "Edt.Layers.0.Kind"));
            Assert.Equal(second, Top(ui, w).Id);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E07_Add_DynamicBar_On_Blank_Doc_Save_Is_Gated()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        try
        {
            AddBar(ui, w);
            Assert.Equal(1, Count(ui, w));
            Assert.Equal("CPUCLOCK_G", Top(ui, w).Binding?.Key);
            Assert.Equal("edt.msg.save.firstitem", ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }
}
