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

// T516 (S50 E06): Add > StatusBar through the real EditorWindow via peers.
// OLD behaviour (ThemeStudio ItemOps.cs:44, MainViewModel.Items.cs:239-274, GraphStatuBar.cs:196-210): 1 undo step, selected,
// bound CPUCLOCK_G, 200x30, direction ltr, purple fill, BLACK track, segmented 10/2, centred in theme after add.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E06AddStatusBarE2ETests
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
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E06", Canvas = new OpenCanvas { Width = 1920, Height = 480 }, Background = "#FF101010" }, new FixedClock());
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

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E06"), name);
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
            var invoke = (IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)Logical(w, "Edt.Tb.Add.StatusBar"))!.GetPattern(PatternInterface.Invoke);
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

    // The combo shows translated texts; its items are in the order of PropertyFieldSpec.Bar "direction".
    private static readonly string[] DirectionCodes = { "ltr", "rtl", "ttb", "btt" };

    // Direction combo (Edt.Prop.direction): select through the ComboBox selection (raises the product SelectionChanged -> Run).
    private static string DirectionShown(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var c = (ComboBox)(EditorE2EKit.FindById(w, "Edt.Prop.direction") ?? throw new InvalidOperationException("Edt.Prop.direction"));
            Assert.Equal(DirectionCodes.Length, c.Items.Count);
            return DirectionCodes[c.SelectedIndex];
        });

    private static void SetDirection(UiSession ui, EditorWindow w, string dir) =>
        ui.Invoke(() =>
        {
            var c = (ComboBox)(EditorE2EKit.FindById(w, "Edt.Prop.direction") ?? throw new InvalidOperationException("Edt.Prop.direction"));
            c.SelectedIndex = Array.IndexOf(DirectionCodes, dir);
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });

    [Fact]
    public void E06_AddStatusBar_Adds_Selected_Bound_Bar_One_Undo_Step()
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
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E06-after-add.png"));
            EditorE2EKit.CapturePng(ui, ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas")!), Shot("E06-canvas.png"));
            Assert.True(File.Exists(Shot("E06-after-add.png")) && File.Exists(Shot("E06-canvas.png")));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E06_Default_Size_And_Direction_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            var el = Top(ui, w);
            Assert.Equal((200, 30, "ltr"), (el.Length, el.Thickness, el.Direction));
            Assert.Equal((1, 0), (el.BorderWidth, el.CornerRadius));
            Assert.True(el.TrackVisible && el.TrackFilled);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E06_Direction_Prop_Combo_Changes_Direction()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            int d1 = UndoDepth(ui, w);
            Assert.Equal("ltr", DirectionShown(ui, w));
            var (l, t, r, b) = BoundsOf(ui, Top(ui, w));
            Assert.Equal((200.0, 30.0), (r - l, b - t));
            SetDirection(ui, w, "ttb");
            Assert.Equal("ttb", Top(ui, w).Direction);
            var (l2, t2, r2, b2) = BoundsOf(ui, Top(ui, w));
            Assert.Equal((30.0, 200.0), (r2 - l2, b2 - t2));
            Assert.Equal(d1 + 1, UndoDepth(ui, w));
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal("ltr", Top(ui, w).Direction);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E06_Binding_Pick_Shows_Cpuclock_G()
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
    public void E06_Default_Fill_Colour_Is_Purple()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            Assert.Equal("#800080", Top(ui, w).FillColor, ignoreCase: true);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    // PARITY defect: OLD BackColor Black (GraphStatuBar.cs:203); ours loader default #D3D3D3 (OpenThemeLoader.cs:283).
    [Fact]
    public void E06_Default_Track_Colour_Is_Black_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            Assert.Equal("#000000", Top(ui, w).TrackColor, ignoreCase: true);
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    // PARITY defect: OLD useSubsection true, block 10 / blank 2 (GraphStatuBar.cs:143,151,209); ours Segments null.
    [Fact]
    public void E06_Default_Is_Segmented_Like_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        try
        {
            AddBar(ui, w);
            var seg = Top(ui, w).Segments;
            Assert.NotNull(seg);
            Assert.Equal((10, 2), (seg!.Length, seg.Gap));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    // PARITY: OLD CenterItem after add (Items.cs:274); ours Add.StatusBar uses AddCentred.
    [Fact]
    public void E06_New_Bar_Is_Centred_In_Theme_Like_Original()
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

    [Fact]
    public void E06_Undo_Redo()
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
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E06-after-undo.png"));
            Assert.True(File.Exists(Shot("E06-after-undo.png")));
            EditorE2EKit.Invoke(ui, w, "Edt.Redo");
            Assert.Equal(n0 + 1, Count(ui, w));
            Assert.Equal(id, ui.Invoke(() => w.Document!.Elements.Last().Id));
            Assert.Equal(("bar", "CPUCLOCK_G", "ltr"), (Top(ui, w).Kind, Top(ui, w).Binding?.Key, Top(ui, w).Direction));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E06_Save_Reopen_Keeps_Kind_Bind_Colour_Direction()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, TwoFixture());
        var dir = EditorE2EKit.TempDir();
        try
        {
            AddBar(ui, w);
            SetDirection(ui, w, "rtl");
            var before = Top(ui, w);
            var path = Path.Combine(dir, "e06.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            using (var zip = ZipFile.OpenRead(path))
            {
                using var sr = new StreamReader(zip.GetEntry("theme.json")!.Open());
                var json = sr.ReadToEnd();
                Assert.Contains("\"bar\"", json);
                Assert.Contains("\"rtl\"", json);
                Assert.Contains("\"binding\"", json);
                Assert.Contains("\"fillColor\"", json);
                Assert.Contains("\"trackColor\"", json);
            }
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                var after = (OpenBarElement)ui.Invoke(() => doc2.Elements.Single(e => e.Id == before.Id));
                Assert.Equal("bar", after.Kind);
                Assert.Equal((before.X, before.Y), (after.X, after.Y));
                Assert.Equal((before.Binding!.Key, before.Binding.Sub), (after.Binding!.Key, after.Binding.Sub));
                Assert.Equal("rtl", after.Direction);
                Assert.Equal((before.Length, before.Thickness), (after.Length, after.Thickness));
                Assert.Equal(before.FillColor, after.FillColor, ignoreCase: true);
                Assert.Equal(before.TrackColor, after.TrackColor, ignoreCase: true);
                Assert.Equal((before.Segments?.Length, before.Segments?.Gap), (after.Segments?.Length, after.Segments?.Gap));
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
    public void E06_Add_Twice_Two_Steps()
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
    public void E06_Add_StatusBar_On_Blank_Doc_Save_Is_Gated()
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
