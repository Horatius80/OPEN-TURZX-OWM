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

// T515 (S50 E05): Add > Data through the real EditorWindow via peers.
// OLD behaviour (ThemeStudio MainViewModel.Items.cs:239-273, ItemOps.cs:29-38): 1 undo step, selected, bound CPUCLOCK_G,
// preview "4.80", alignment centre, item centred in the theme after add.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E05AddDataE2ETests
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
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E05", Canvas = new OpenCanvas { Width = 1920, Height = 480 }, Background = "#FF101010" }, new FixedClock());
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

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E05"), name);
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
    private static OpenLabelElement Top(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => (OpenLabelElement)w.Document!.Elements.Last());

    private static void AddData(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Add");
        ui.Invoke(() =>
        {
            var invoke = (IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)Logical(w, "Edt.Tb.Add.Data"))!.GetPattern(PatternInterface.Invoke);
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
            // ComboBoxAutomationPeer exposes Value only when editable; BindingItem is private, read its display text.
            return box.SelectedItem?.ToString() ?? string.Empty;
        });

    private static bool HasNonBackgroundPixel(string png, uint bgra)
    {
        BitmapSource src;
        using (var fs = File.OpenRead(png))
            src = new FormatConvertedBitmap(BitmapFrame.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        int stride = src.PixelWidth * 4;
        var px = new byte[stride * src.PixelHeight];
        src.CopyPixels(px, stride, 0);
        for (int i = 0; i < px.Length; i += 4)
            if ((uint)(px[i + 3] << 24 | px[i + 2] << 16 | px[i + 1] << 8 | px[i]) != bgra) return true;
        return false;
    }

    private static string TextOfLabel(UiSession ui, OpenLabelElement el) =>
        ui.Invoke(() => RenderGeometry.TextOf(el, new RenderGeometryContext(new WpfTextRasterizer(), new TelemetrySampleSource(TelemetrySourceMode.Fake), DateTime.Now))!);

    [Fact]
    public void E05_AddData_Adds_Selected_Bound_Label_One_Undo_Step()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
            Assert.Equal(n0, LayerCount(ui, w));
            AddData(ui, w);
            Assert.Equal(n0 + 1, Count(ui, w));
            Assert.Equal("label", ui.Invoke(() => w.Document!.Elements.Last().Kind));
            Assert.Equal(n0 + 1, LayerCount(ui, w));
            Assert.Equal(EditorE2EKit.KindName(ui, w, "label"), Text(ui, w, "Edt.Layers.0.Kind"));
            Assert.True(LayerSelected(ui, w, 0));
            var id = ui.Invoke(() => w.Document!.Elements.Last().Id);
            Assert.Equal(new[] { id }, ui.Invoke(() => w.Document!.Selection.Ids.ToArray()));
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
            Assert.Equal(ToggleState.Off, AddState(ui, w));
            Assert.False(ui.Invoke(() => w.Document!.History.IsAtSavedPoint));
            Assert.Equal("CPUCLOCK_G", Top(ui, w).Binding?.Key);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E05-after-add.png"));
            EditorE2EKit.CapturePng(ui, ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas")!), Shot("E05-canvas.png"));
            Assert.True(File.Exists(Shot("E05-after-add.png")) && File.Exists(Shot("E05-canvas.png")));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E05_Binding_Pick_Shows_Cpuclock_G()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddData(ui, w);
            Assert.True(ui.Invoke(() => ((ComboBox)EditorE2EKit.FindById(w, "Edt.Binding.Pick")!).IsEnabled));
            var shown = PickText(ui, w);
            Assert.Equal(DataNames.Of("CPUCLOCK_G"), shown);
            Assert.NotEqual("none", shown);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E05_Preview_Text_Is_Sample_Value()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddData(ui, w);
            var el = Top(ui, w);
            var src = new TelemetrySampleSource(TelemetrySourceMode.Fake);
            Assert.Equal(ValueFormatter.Format(src.GetValue("CPUCLOCK_G"), 2, "G", false, false), TextOfLabel(ui, el));
            EditorE2EKit.CapturePng(ui, ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas")!), Shot("E05-canvas.png"));
            Assert.True(HasNonBackgroundPixel(Shot("E05-canvas.png"), 0xFF101010), "canvas PNG is all background colour");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E05_Default_Text_Value_Matches_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddData(ui, w);
            Assert.Equal("4.80", TextOfLabel(ui, Top(ui, w)));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E05_Default_Alignment_Is_Centre_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddData(ui, w);
            Assert.Equal("center", Top(ui, w).Font.Align);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E05_New_Data_Label_Is_Centred_In_Theme_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddData(ui, w);
            var el = Top(ui, w);
            var (l, t, r, b) = ui.Invoke(() => ElementGeometry.Bounds(el, new RenderGeometryContext(new WpfTextRasterizer(), new TelemetrySampleSource(TelemetrySourceMode.Fake), DateTime.Now)));
            double cx = (l + r) / 2.0, cy = (t + b) / 2.0;
            Assert.True(Math.Abs(cx - 960) <= 1 && Math.Abs(cy - 240) <= 1, $"centre ({cx}, {cy}) != (960, 240); X={el.X} Y={el.Y}");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E05_Undo_Redo()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
            AddData(ui, w);
            var id = ui.Invoke(() => w.Document!.Elements.Last().Id);
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal(n0, Count(ui, w));
            Assert.DoesNotContain(id, ui.Invoke(() => w.Document!.Elements.Select(e => e.Id).ToArray()));
            Assert.Equal(d0, UndoDepth(ui, w));
            Assert.Equal(n0, LayerCount(ui, w));
            Assert.Equal(ToggleState.Off, AddState(ui, w));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E05-after-undo.png"));
            Assert.True(File.Exists(Shot("E05-after-undo.png")));
            EditorE2EKit.Invoke(ui, w, "Edt.Redo");
            Assert.Equal(n0 + 1, Count(ui, w));
            Assert.Equal(id, ui.Invoke(() => w.Document!.Elements.Last().Id));
            Assert.Equal("CPUCLOCK_G", Top(ui, w).Binding?.Key);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E05_Save_Reopen_Keeps_Binding()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        var dir = EditorE2EKit.TempDir();
        try
        {
            AddData(ui, w);
            var before = Top(ui, w);
            var path = Path.Combine(dir, "e05.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            using (var zip = ZipFile.OpenRead(path))
            {
                using var sr = new StreamReader(zip.GetEntry("theme.json")!.Open());
                Assert.Contains("\"binding\"", sr.ReadToEnd());
            }
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                var after = (OpenLabelElement)ui.Invoke(() => doc2.Elements.Single(e => e.Id == before.Id));
                Assert.Equal("label", after.Kind);
                Assert.Equal((before.X, before.Y), (after.X, after.Y));
                Assert.Equal((before.Binding!.Key, before.Binding.Sub, before.Binding.ShowUnit, before.Binding.Decimals, before.Binding.Unit),
                    (after.Binding!.Key, after.Binding.Sub, after.Binding.ShowUnit, after.Binding.Decimals, after.Binding.Unit));
                Assert.Equal("center", after.Font.Align);
                Assert.Equal(EditorE2EKit.KindName(ui, w2, "label"), Text(ui, w2, "Edt.Layers.0.Kind"));
                ui.Invoke(() => { ((ListBoxItem)EditorE2EKit.FindById(w2, "Edt.Layers.0")!).IsSelected = true; return true; }); // no SelectionItem peer on detached item
                Assert.Equal(PickText(ui, w), PickText(ui, w2));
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
    public void E05_Add_Twice_Two_Steps()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int d0 = UndoDepth(ui, w);
            AddData(ui, w);
            var first = ui.Invoke(() => w.Document!.Elements.Last().Id);
            AddData(ui, w);
            var second = ui.Invoke(() => w.Document!.Elements.Last().Id);
            Assert.NotEqual(first, second);
            Assert.Equal(d0 + 2, UndoDepth(ui, w));
            Assert.True(LayerSelected(ui, w, 0));
            Assert.False(LayerSelected(ui, w, 1));
            Assert.Equal(second, ui.Invoke(() => w.Document!.Selection.Ids.Single()));
            Assert.Equal(EditorE2EKit.KindName(ui, w, "label"), Text(ui, w, "Edt.Layers.0.Kind"));
            Assert.Equal(("label", "CPUCLOCK_G"), (Top(ui, w).Kind, Top(ui, w).Binding?.Key));
            Assert.Equal(second, Top(ui, w).Id);
            Assert.All(ui.Invoke(() => w.Document!.Elements.Where(e => e.Id == first || e.Id == second).ToArray()),
                e => Assert.Equal("CPUCLOCK_G", e.Binding?.Key));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E05_Add_Data_On_Blank_Doc_Save_Is_Gated()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        try
        {
            AddData(ui, w);
            Assert.Equal(1, Count(ui, w));
            Assert.Equal("CPUCLOCK_G", Top(ui, w).Binding?.Key);
            Assert.Equal("edt.msg.save.firstitem", ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }
}
