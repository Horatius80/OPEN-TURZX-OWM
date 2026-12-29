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
using System.Windows.Media;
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

// T518 (S50 E08): Add > ArcBar (ring) through the real EditorWindow via peers.
// OLD behaviour (ThemeStudio ItemOps.cs:47, MainViewModel.Items.cs:239-274, GraphArchBar.cs:222-237, Items.cs:274 CenterItem):
// 1 undo step, selected, bound CPUCLOCK_G, diameter 200, archWidth 20, start 0, sweep 360, Purple/LightGray, useBlock 15/4,
// centred after add, rate 0.042 -> 15 deg fill (one block), sweep 400 clamps 360, saved angles equal after reopen.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E08AddArchBarE2ETests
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
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E08", Canvas = new OpenCanvas { Width = 1920, Height = 480 }, Background = "#FF101010" }, new FixedClock());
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

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E08"), name);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static int Count(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Elements.Count);
    private static int LayerCount(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => ((ItemsControl)(EditorE2EKit.FindById(w, "Edt.Layers") ?? throw new InvalidOperationException("Edt.Layers"))).Items.Count);
    // T1085: the layer row shows the translated kind.
    private static string KindName(UiSession ui, EditorWindow w, string kind) => ui.Invoke(() =>
    {
        var text = w.Loc!.Get("edt.kind." + kind);
        Assert.NotEqual("[!edt.kind." + kind + "]", text);
        return text;
    });

    private static string Text(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() => ((TextBlock)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException(id))).Text);
    private static bool LayerSelected(UiSession ui, EditorWindow w, int n) =>
        ui.Invoke(() => ((ListBoxItem)(EditorE2EKit.FindById(w, "Edt.Layers." + n) ?? throw new InvalidOperationException("layer " + n))).IsSelected);
    private static ToggleState AddState(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)Logical(w, "Edt.Tb.Add"))!
            .GetPattern(PatternInterface.Toggle)).ToggleState);
    private static OpenRingElement TopRing(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => (OpenRingElement)w.Document!.Elements.Last());
    private static OpenRingElement ById(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() => (OpenRingElement)w.Document!.Elements.Single(e => e.Id == id));

    private static void AddRing(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Add");
        ui.Invoke(() =>
        {
            var invoke = (IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)Logical(w, "Edt.Tb.Add.ArcBar"))!.GetPattern(PatternInterface.Invoke);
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

    // Property text box (Edt.Prop.<row>): set the value through the ValueProvider, then commit like the user's Enter key
    // (synthetic routed KeyDown on the TextBox; no OS input, no focus).
    private static void CommitField(UiSession ui, EditorWindow w, string id, string value)
    {
        EditorE2EKit.SetValue(ui, w, id, value);
        ui.Invoke(() =>
        {
            var tb = (TextBox)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException(id));
            var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(tb) ?? throw new InvalidOperationException("no PresentationSource"), 0, System.Windows.Input.Key.Enter)
            { RoutedEvent = UIElement.KeyDownEvent };
            tb.RaiseEvent(args);
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static string FieldText(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() => ((TextBox)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException(id))).Text);

    private static bool FieldChecked(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() => ((CheckBox)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException(id))).IsChecked == true);

    private static (int W, int H, byte[] Px) ReadPng(string path)
    {
        using var fs = File.OpenRead(path);
        var f = BitmapFrame.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bgra = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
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
    [Trait("Category", "E2E")]
    public void E08_AddArcBar_Adds_Selected_Bound_Ring_One_Undo_Step()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
            Assert.Equal(n0, LayerCount(ui, w));
            AddRing(ui, w);
            Assert.Equal(n0 + 1, Count(ui, w));
            Assert.Equal("ring", ui.Invoke(() => w.Document!.Elements.Last().Kind));
            Assert.Equal(n0 + 1, LayerCount(ui, w));
            Assert.Equal(KindName(ui, w, "ring"), Text(ui, w, "Edt.Layers.0.Kind"));
            Assert.True(LayerSelected(ui, w, 0));
            var id = ui.Invoke(() => w.Document!.Elements.Last().Id);
            Assert.Equal(new[] { id }, ui.Invoke(() => w.Document!.Selection.Ids.ToArray()));
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
            Assert.Equal(ToggleState.Off, AddState(ui, w));
            Assert.False(ui.Invoke(() => w.Document!.History.IsAtSavedPoint));
            Assert.Equal("CPUCLOCK_G", TopRing(ui, w).Binding?.Key);
            Assert.Equal(string.Empty, TopRing(ui, w).Binding?.Sub);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E08-after-add.png"));
            Canvas(ui, w, "E08-canvas.png");
            Assert.True(File.Exists(Shot("E08-after-add.png")) && File.Exists(Shot("E08-canvas.png")));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Default_Geometry_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddRing(ui, w);
            var ring = TopRing(ui, w);
            Assert.Equal(200, ring.Diameter);
            Assert.Equal(20, ring.Thickness);
            Assert.Equal(0, ring.StartAngle);
            Assert.Equal(360, ring.Sweep);
            Assert.True(ring.TrackVisible);
            Assert.Equal("#800080", ring.FillColor, ignoreCase: true);
            Assert.Equal("#D3D3D3", ring.TrackColor, ignoreCase: true);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Default_Segments_Blocks_15_4_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddRing(ui, w);
            var seg = TopRing(ui, w).Segments;
            // OLD GraphArchBar.cs:232-237: useBlock true, SplitBlockWidth 15, SplitBlankWidth 4.
            Assert.NotNull(seg);
            Assert.Equal(15.0, seg!.Arc);
            Assert.Equal(4.0, seg.Gap);
            Assert.True(FieldChecked(ui, w, "Edt.Prop.segments"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_New_Ring_Is_Centred_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddRing(ui, w);
            // OLD MainViewModel.Items.cs:274 CenterItem: the new element is centred in the 1920x480 theme.
            var (l, t, r, b) = BoundsOf(ui, TopRing(ui, w));
            Assert.InRange((l + r) / 2, 959, 961);
            Assert.InRange((t + b) / 2, 239, 241);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Sample_Slider_Drives_Ring_Fill()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddRing(ui, w);
            var bind = TopRing(ui, w).Binding!;
            // Click event (not the Toggle peer) so the editor wires the sample panel Changed -> canvas refresh.
            ui.Invoke(() => { ((ButtonBase)EditorE2EKit.FindById(w, "Edt.Tb.Data.SamplePanel")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); return true; });
            ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
            int d = UndoDepth(ui, w);
            SetSlider(ui, w, 0);
            var p0 = Canvas(ui, w, "E08-fill-0.png");
            SetSlider(ui, w, 4.2);
            var pd = Canvas(ui, w, "E08-fill-default.png");
            SetSlider(ui, w, 6);
            var p6 = Canvas(ui, w, "E08-fill-6.png");
            Assert.Equal(d, UndoDepth(ui, w));
            // OLD rate 4.2/100 -> one 15 deg block; slider 6 -> trunc(360*0.06)=21 deg. Ours: Binding.Max 0 -> rate 0 (RED).
            Assert.True(bind.Max > 0, $"Binding.Max={bind.Max} (rate undefined, span 0)");
            int fillDefault = MaxRowDiff(p0, pd), fill6 = MaxRowDiff(p0, p6);
            Assert.True(fillDefault >= 10, $"default fill row-diff {fillDefault} < 10 px (OLD one 15 deg block)");
            Assert.True(fill6 > fillDefault, $"slider 6 row-diff {fill6} not larger than default {fillDefault}");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Binding_Pick_Shows_Cpuclock_G()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddRing(ui, w);
            Assert.Equal(DataNames.Of("CPUCLOCK_G"), PickText(ui, w));
            Assert.True(ui.Invoke(() => ((ComboBox)EditorE2EKit.FindById(w, "Edt.Binding.Pick")!).IsEnabled));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Sweep_400_Clamps_360_Undo()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddRing(ui, w);
            var id = TopRing(ui, w).Id;
            int d = UndoDepth(ui, w);
            // PropertyFieldSpec.cs:40 range 0..360: 400 clamps to 360 (= default), box redisplays "360", no value change.
            CommitField(ui, w, "Edt.Prop.sweep", "400");
            Assert.Equal(360, ById(ui, w, id).Sweep);
            Assert.Equal("360", FieldText(ui, w, "Edt.Prop.sweep"));
            Assert.Equal(d, UndoDepth(ui, w));
            // A real change is one undo step and undo restores the prior value.
            CommitField(ui, w, "Edt.Prop.sweep", "270");
            Assert.Equal(270, ById(ui, w, id).Sweep);
            Assert.Equal(d + 1, UndoDepth(ui, w));
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal(360, ById(ui, w, id).Sweep);
            Assert.Equal(d, UndoDepth(ui, w));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Angle_Fields_Clamp_To_Range()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddRing(ui, w);
            var id = TopRing(ui, w).Id;
            CommitField(ui, w, "Edt.Prop.startAngle", "400");
            Assert.Equal(356.4, ById(ui, w, id).StartAngle, precision: 6);
            CommitField(ui, w, "Edt.Prop.sweep", "-5");
            Assert.Equal(0, ById(ui, w, id).Sweep);
            Assert.Equal("0", FieldText(ui, w, "Edt.Prop.sweep"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Undo_Redo()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
            AddRing(ui, w);
            var id = TopRing(ui, w).Id;
            CommitField(ui, w, "Edt.Prop.thickness", "30");
            Assert.Equal(d0 + 2, UndoDepth(ui, w));
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal(20, ById(ui, w, id).Thickness);
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal(n0, Count(ui, w));
            Assert.Equal(d0, UndoDepth(ui, w));
            EditorE2EKit.Invoke(ui, w, "Edt.Redo");
            Assert.Equal(n0 + 1, Count(ui, w));
            Assert.Equal(20, ById(ui, w, id).Thickness);
            EditorE2EKit.Invoke(ui, w, "Edt.Redo");
            Assert.Equal(30, ById(ui, w, id).Thickness);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E08-after-undo.png"));
            Assert.True(File.Exists(Shot("E08-after-undo.png")));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Save_Reopen_Keeps_Angles()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        var dir = EditorE2EKit.TempDir();
        try
        {
            AddRing(ui, w);
            CommitField(ui, w, "Edt.Prop.startAngle", "90");
            CommitField(ui, w, "Edt.Prop.sweep", "270");
            CommitField(ui, w, "Edt.Prop.thickness", "30");
            var before = TopRing(ui, w);
            var path = Path.Combine(dir, "e08.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            using (var zip = ZipFile.OpenRead(path))
            {
                using var sr = new StreamReader(zip.GetEntry("theme.json")!.Open());
                var json = sr.ReadToEnd().Replace(" ", "");
                Assert.Contains("\"ring\"", json);
                Assert.Contains("\"startAngle\":90", json);
                Assert.Contains("\"sweep\":270", json);
            }
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                var after = (OpenRingElement)ui.Invoke(() => doc2.Elements.Single(e => e.Id == before.Id));
                Assert.Equal("ring", after.Kind);
                Assert.Equal((before.X, before.Y), (after.X, after.Y));
                Assert.Equal((before.Binding!.Key, before.Binding.Sub, before.Binding.Max), (after.Binding!.Key, after.Binding.Sub, after.Binding.Max));
                Assert.Equal((before.Diameter, before.Thickness, before.StartAngle, before.Sweep), (after.Diameter, after.Thickness, after.StartAngle, after.Sweep));
                Assert.Equal(before.FillColor, after.FillColor, ignoreCase: true);
                Assert.Equal(before.TrackColor, after.TrackColor, ignoreCase: true);
                Assert.Equal(KindName(ui, w2, "ring"), Text(ui, w2, "Edt.Layers.0.Kind"));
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
    [Trait("Category", "E2E")]
    public void E08_Add_Twice_Two_Steps()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int d0 = UndoDepth(ui, w);
            AddRing(ui, w);
            var first = ui.Invoke(() => w.Document!.Elements.Last().Id);
            AddRing(ui, w);
            var second = ui.Invoke(() => w.Document!.Elements.Last().Id);
            Assert.NotEqual(first, second);
            Assert.Equal(d0 + 2, UndoDepth(ui, w));
            Assert.True(LayerSelected(ui, w, 0));
            Assert.False(LayerSelected(ui, w, 1));
            Assert.Equal(second, ui.Invoke(() => w.Document!.Selection.Ids.Single()));
            Assert.Equal(KindName(ui, w, "ring"), Text(ui, w, "Edt.Layers.0.Kind"));
            Assert.Equal(second, TopRing(ui, w).Id);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E08_Add_ArcBar_On_Blank_Doc_Save_Is_Gated()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        try
        {
            AddRing(ui, w);
            Assert.Equal(1, Count(ui, w));
            Assert.Equal("CPUCLOCK_G", TopRing(ui, w).Binding?.Key);
            Assert.Equal("edt.msg.save.firstitem", ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }
}
