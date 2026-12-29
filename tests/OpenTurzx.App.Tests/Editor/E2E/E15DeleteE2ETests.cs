// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T525 (S50 E15): delete on the real EditorWindow through the Edit dropdown: the previous layer gets selected,
// undo restores, the saved file lacks the element. No status-line text (PARITY A-118, UD:33).
// Document order is bottom -> top; the layer list shows it reversed (top row = front).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E15DeleteE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Three()
    {
        var elements = new[] { "a", "b", "c" }.Select((id, i) =>
        {
            var el = OpenThemeLoader.CreateDefault("chart", id) ?? throw new InvalidOperationException("no default for chart");
            el.X = 10 + 20 * i;
            el.Y = 10 + 20 * i;
            return el;
        }).ToArray();
        return new EditorDocument(new OpenThemeDocument
        {
            Name = "E2E15",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = new Dictionary<string, byte[]>(),
            Elements = elements,
        }, new FixedClock());
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E15"), name);

    private static void Drain(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static void Do(UiSession ui, EditorWindow w, Action work)
    {
        ui.Invoke(() => { work(); return true; });
        Drain(ui, w);
    }

    private static void WithEditor(EditorDocument doc, Action<UiSession, EditorWindow> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, doc);
        try
        {
            Do(ui, w, () => doc.Selection.Clear());
            body(ui, w);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
        }
    }

    private static string[] Order(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.Elements.Select(e => e.Id).ToArray());

    private static string[] Selected(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.Selection.Ids.ToArray());

    private static int UndoDepth(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.History.UndoDepth);

    // Element ids of the layer rows, top row first.
    private static string[] Rows(UiSession ui, EditorWindow w) => ui.Invoke(() =>
        ((ListBox)EditorE2EKit.FindById(w, "Edt.Layers")!).Items.OfType<ListBoxItem>().Select(i => (string)i.Tag).ToArray());

    private static string[] SelectedRows(UiSession ui, EditorWindow w) => ui.Invoke(() =>
        ((ListBox)EditorE2EKit.FindById(w, "Edt.Layers")!).SelectedItems.OfType<ListBoxItem>().Select(i => (string)i.Tag).ToArray());

    private static string Message(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => ((TextBlock)EditorE2EKit.FindById(w, "Edt.Status.Message")!).Text);

    // Selects layer rows through the ListBox (the row container has no standalone SelectionItem peer).
    private static void Pick(UiSession ui, EditorWindow w, EditorDocument doc, params string[] ids)
    {
        Do(ui, w, () =>
        {
            var list = (ListBox)EditorE2EKit.FindById(w, "Edt.Layers")!;
            list.UnselectAll();
            foreach (var id in ids) list.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag == id).IsSelected = true;
        });
        Assert.Equal(ids, Selected(ui, doc));
    }

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    // Opens the Edit dropdown and returns its Delete button (popup content is only in the logical tree).
    private static FrameworkElement OpenDelete(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Edit");
        Drain(ui, w);
        return ui.Invoke(() => FindLogical(w, "Edt.Tb.Edit.Delete") ?? throw new InvalidOperationException("no Edit item Delete"));
    }

    private static void Delete(UiSession ui, EditorWindow w)
    {
        var button = OpenDelete(ui, w);
        Do(ui, w, () => ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(button)!.GetPattern(PatternInterface.Invoke)).Invoke());
    }

    // Runs a menu command through the view model so the layer list refreshes (History.Undo bypasses it).
    private static void Menu(UiSession ui, EditorWindow w, string key)
    {
        Do(ui, w, () =>
        {
            var command = EditorE2EKit.Vm(w).MenuCommands[key]!;
            Assert.True(command.CanExecute(null), $"{key} not executable");
            command.Execute(null);
        });
    }

    // Canvas pixels, painted through a VisualBrush so that the canvas layout offset does not shift it out of the bitmap.
    private static byte[] CanvasPng(UiSession ui, EditorWindow w, string? path = null) => ui.Invoke(() =>
    {
        var canvas = EditorE2EKit.FindById(w, "Edt.Canvas")!;
        int width = (int)Math.Ceiling(canvas.ActualWidth), height = (int)Math.Ceiling(canvas.ActualHeight);
        Assert.True(width > 0 && height > 0, $"zero-size canvas {width}x{height}");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(canvas), null, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        var bytes = stream.ToArray();
        if (path is not null) File.WriteAllBytes(path, bytes);
        return bytes;
    });

    // One single delete: remaining order, previous (or first) layer selected, one undo step, no status text.
    private static void CheckSingle(string deleted, string[] expected, string selected)
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            Pick(ui, w, doc, deleted);
            var depth = UndoDepth(ui, doc);

            Delete(ui, w);

            Assert.Equal(expected, Order(ui, doc));
            Assert.Equal(new[] { selected }, Selected(ui, doc));
            Assert.Equal(expected.Reverse().ToArray(), Rows(ui, w));
            Assert.Equal(new[] { selected }, SelectedRows(ui, w));
            Assert.Equal(depth + 1, UndoDepth(ui, doc));
            Assert.Equal(string.Empty, Message(ui, w));
        });
    }

    [Fact]
    public void E15_Delete_Middle_Selects_Previous_One_Undo_Step() => CheckSingle("b", new[] { "a", "c" }, "a");

    [Fact]
    public void E15_Delete_First_Selects_New_First() => CheckSingle("a", new[] { "b", "c" }, "b");

    [Fact]
    public void E15_Delete_Last_Selects_Previous() => CheckSingle("c", new[] { "a", "b" }, "b");

    [Fact]
    public void E15_MultiDelete_Clears_Selection_One_Undo_Step()
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            Pick(ui, w, doc, "a", "b");
            var depth = UndoDepth(ui, doc);

            Delete(ui, w);

            Assert.Equal(new[] { "c" }, Order(ui, doc));
            Assert.Empty(Selected(ui, doc));
            Assert.Equal(new[] { "c" }, Rows(ui, w));
            Assert.Empty(SelectedRows(ui, w));
            Assert.Equal(depth + 1, UndoDepth(ui, doc));
            Assert.Equal(string.Empty, Message(ui, w));

            Menu(ui, w, "History.Undo");
            Assert.Equal(new[] { "a", "b", "c" }, Order(ui, doc));
        });
    }

    [Fact]
    public void E15_Delete_NoSelection_NoOp()
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            var depth = UndoDepth(ui, doc);
            var button = OpenDelete(ui, w);

            Assert.False(ui.Invoke(() => button.IsEnabled));
            Assert.False(ui.Invoke(() => EditorE2EKit.Vm(w).MenuCommands["Edit.Delete"]!.CanExecute(null)));
            Assert.Equal(new[] { "a", "b", "c" }, Order(ui, doc));
            Assert.Equal(new[] { "c", "b", "a" }, Rows(ui, w));
            Assert.Equal(depth, UndoDepth(ui, doc));
        });
    }

    [Fact]
    public void E15_Undo_Restores_Element_And_Selection()
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            Pick(ui, w, doc, "b");
            var depth = UndoDepth(ui, doc);
            Delete(ui, w);
            Assert.Equal(new[] { "a", "c" }, Order(ui, doc));

            Menu(ui, w, "History.Undo");

            Assert.Equal(new[] { "a", "b", "c" }, Order(ui, doc));
            Assert.Equal(new[] { "c", "b", "a" }, Rows(ui, w));
            Assert.Equal(new[] { "b" }, Selected(ui, doc));
            Assert.Equal(new[] { "b" }, SelectedRows(ui, w));
            Assert.Equal(depth, UndoDepth(ui, doc));

            Menu(ui, w, "History.Redo");

            Assert.Equal(new[] { "a", "c" }, Order(ui, doc));
            Assert.Equal(new[] { "c", "a" }, Rows(ui, w));
            Assert.Equal(depth + 1, UndoDepth(ui, doc));
        });
    }

    [Fact]
    public void E15_Save_Reopen_Lacks_Deleted_Element()
    {
        var doc = Three();
        var dir = EditorE2EKit.TempDir();
        try
        {
            WithEditor(doc, (ui, w) =>
            {
                Pick(ui, w, doc, "b");
                Delete(ui, w);

                var path = Path.Combine(dir, "e15.ottheme");
                EditorE2EKit.SaveTo(ui, w, path);
                var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
                try
                {
                    Drain(ui, w2);
                    Assert.Equal(new[] { "a", "c" }, Order(ui, doc2));
                    Assert.Equal(new[] { "c", "a" }, Rows(ui, w2));
                    Assert.False(string.IsNullOrWhiteSpace(ui.Invoke(() => ((TextBlock)EditorE2EKit.FindById(w2, "Edt.Layers.0.Kind")!).Text)));
                    EditorE2EKit.CaptureWindowPng(ui, w2, Shot("E15-reopen.png"));
                }
                finally
                {
                    Do(ui, w2, () => w2.Close());
                }
            });
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    [Fact]
    public void E15_Delete_Canvas_And_Layer_Refresh()
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            Pick(ui, w, doc, "c");
            // The chart kind draws nothing without data, so the canvas alone cannot show the removal;
            // the whole-window PNG (layer list, selection adorner, status) is the discriminating capture.
            var beforePath = EditorE2EKit.CaptureWindowPng(ui, w, Shot("E15-before-delete.png"));
            var canvasBefore = CanvasPng(ui, w);

            Delete(ui, w);

            Assert.Equal(new[] { "b", "a" }, Rows(ui, w));
            var afterPath = EditorE2EKit.CaptureWindowPng(ui, w, Shot("E15-after-delete.png"));
            CanvasPng(ui, w, Shot("E15-canvas.png"));
            Assert.NotEqual(File.ReadAllBytes(beforePath), File.ReadAllBytes(afterPath));
        });
    }
}
