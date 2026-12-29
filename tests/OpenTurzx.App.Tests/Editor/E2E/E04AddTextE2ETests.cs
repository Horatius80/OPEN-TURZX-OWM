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
using System.Windows.Threading;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T514 (S50 E04): Add > Text through the real EditorWindow via peers.
// OLD behaviour (ThemeStudio MainViewModel.Items.cs:239-262, ItemOps.cs:29-38): 1 undo step, selected, text "Input Text",
// alignment centre, item centred in the theme after add.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E04AddTextE2ETests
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
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E04", Canvas = new OpenCanvas { Width = 1920, Height = 480 }, Background = "#FF101010" }, new FixedClock());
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

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E04"), name);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static int LayerCount(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => ((ItemsControl)(EditorE2EKit.FindById(w, "Edt.Layers") ?? throw new InvalidOperationException("Edt.Layers"))).Items.Count);
    // T1085: the layer row shows the translated kind.
    private static string KindName(UiSession ui, EditorWindow w, string kind) => ui.Invoke(() =>
    {
        // A reopened window relabels in its queued Loaded pass; let it run before reading.
        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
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
    private static OpenLabelElement Top(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => (OpenLabelElement)w.Document!.Elements.Last());

    private static void AddText(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Add");
        ui.Invoke(() =>
        {
            var invoke = (IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)Logical(w, "Edt.Tb.Add.Text"))!.GetPattern(PatternInterface.Invoke);
            invoke.Invoke();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    [Fact]
    public void E04_AddText_Adds_Selected_Label_One_Undo_Step()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int n0 = ui.Invoke(() => w.Document!.Elements.Count), d0 = UndoDepth(ui, w);
            Assert.Equal(n0, LayerCount(ui, w));
            AddText(ui, w);
            Assert.Equal(n0 + 1, ui.Invoke(() => w.Document!.Elements.Count));
            Assert.Equal("label", ui.Invoke(() => w.Document!.Elements.Last().Kind));
            Assert.Equal(n0 + 1, LayerCount(ui, w));
            Assert.Equal(KindName(ui, w, "label"), Text(ui, w, "Edt.Layers.0.Kind"));
            Assert.True(LayerSelected(ui, w, 0));
            var id = ui.Invoke(() => w.Document!.Elements.Last().Id);
            Assert.Equal(new[] { id }, ui.Invoke(() => w.Document!.Selection.Ids.ToArray()));
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
            Assert.Equal(ToggleState.Off, AddState(ui, w));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E04-after-add.png"));
            EditorE2EKit.CapturePng(ui, ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas")!), Shot("E04-canvas.png"));
            Assert.True(File.Exists(Shot("E04-after-add.png")) && File.Exists(Shot("E04-canvas.png")));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E04_Default_Text_Is_Input_Text_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddText(ui, w);
            Assert.Equal("Input Text", Top(ui, w).Text);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E04_Default_Alignment_Is_Centre_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddText(ui, w);
            Assert.Equal("center", Top(ui, w).Font.Align);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E04_New_Label_Is_Centred_In_Theme_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddText(ui, w);
            var el = Top(ui, w);
            Assert.True(Math.Abs(el.X + el.Width / 2.0 - 960) <= 1, $"centre x {el.X + el.Width / 2.0} != 960 (X={el.X}, Width={el.Width})");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E04_New_Label_Vertical_Centre_Matches_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddText(ui, w);
            var el = Top(ui, w);
            var (l, t, r, b) = ui.Invoke(() => ElementGeometry.Bounds(el, new RenderGeometryContext(new WpfTextRasterizer(), null, DateTime.Now)));
            double cx = (l + r) / 2.0, cy = (t + b) / 2.0;
            Assert.True(Math.Abs(cx - 960) <= 1 && Math.Abs(cy - 240) <= 1, $"centre ({cx}, {cy}) != (960, 240)");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E04_Undo_Redo()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int n0 = ui.Invoke(() => w.Document!.Elements.Count), d0 = UndoDepth(ui, w);
            AddText(ui, w);
            var id = ui.Invoke(() => w.Document!.Elements.Last().Id);
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal(n0, ui.Invoke(() => w.Document!.Elements.Count));
            Assert.DoesNotContain(id, ui.Invoke(() => w.Document!.Elements.Select(e => e.Id).ToArray()));
            Assert.Equal(d0, UndoDepth(ui, w));
            Assert.Equal(n0, LayerCount(ui, w));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E04-after-undo.png"));
            Assert.True(File.Exists(Shot("E04-after-undo.png")));
            EditorE2EKit.Invoke(ui, w, "Edt.Redo");
            Assert.Equal(n0 + 1, ui.Invoke(() => w.Document!.Elements.Count));
            Assert.Equal(id, ui.Invoke(() => w.Document!.Elements.Last().Id));
            Assert.Equal(n0 + 1, LayerCount(ui, w));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E04_Save_Reopen_Keeps_Label()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        var dir = EditorE2EKit.TempDir();
        try
        {
            AddText(ui, w);
            var before = Top(ui, w);
            var path = Path.Combine(dir, "e04.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            using (var zip = ZipFile.OpenRead(path))
            {
                using var sr = new StreamReader(zip.GetEntry("theme.json")!.Open());
                Assert.Contains("\"text\"", sr.ReadToEnd());
            }
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                var after = (OpenLabelElement)ui.Invoke(() => doc2.Elements.Single(e => e.Id == before.Id));
                Assert.Equal("label", after.Kind);
                Assert.Equal((before.X, before.Y), (after.X, after.Y));
                Assert.Equal(before.Text, after.Text);
                Assert.Equal((before.Font.Size, before.Font.Align, before.Font.Color), (after.Font.Size, after.Font.Align, after.Font.Color));
                Assert.Equal(LayerCount(ui, w), LayerCount(ui, w2));
                Assert.Equal(KindName(ui, w2, "label"), Text(ui, w2, "Edt.Layers.0.Kind"));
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
    public void E04_Add_Twice_Two_Steps()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            int d0 = UndoDepth(ui, w);
            AddText(ui, w);
            var first = ui.Invoke(() => w.Document!.Elements.Last().Id);
            AddText(ui, w);
            var second = ui.Invoke(() => w.Document!.Elements.Last().Id);
            Assert.NotEqual(first, second);
            Assert.Equal(d0 + 2, UndoDepth(ui, w));
            Assert.Equal(new[] { second }, ui.Invoke(() => w.Document!.Selection.Ids.ToArray()));
            Assert.True(LayerSelected(ui, w, 0));
            Assert.False(LayerSelected(ui, w, 1));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E04_Add_Text_On_Blank_Doc_Save_Is_Gated()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        try
        {
            AddText(ui, w);
            Assert.Equal(1, ui.Invoke(() => w.Document!.Elements.Count));
            Assert.Equal(1, LayerCount(ui, w));
            Assert.Equal("edt.msg.save.firstitem", ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }
}
