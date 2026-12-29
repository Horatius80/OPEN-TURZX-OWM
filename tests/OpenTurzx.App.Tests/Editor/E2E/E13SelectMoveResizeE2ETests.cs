// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Automation;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T523 (S50 E13): select / move / resize / snap / multi-select band on the real EditorWindow canvas.
// OLD behaviour: ThemeStudio MainWindow.Canvas2.cs:47 click select, :94 drag move, :153 snap resize, :195 rubber band.
// Gestures go only through the CanvasInput API (canvas px). S: state + guides + Edt.Prop.*. F: reopen rect equal.
// Charts are used because they resize freely on both axes and need no asset.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E13SelectMoveResizeE2ETests
{
    private const string Ref = "e13-ref";
    private const string Mover = "e13-mover";
    private const string GuidePrefix = "Edt.Canvas.Guide.";

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Fixture()
    {
        var doc = new EditorDocument(new OpenThemeDocument
        {
            Name = "E2E13",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = new Dictionary<string, byte[]>(),
            Elements = Array.Empty<OpenElement>(),
        }, new FixedClock());
        AddChart(doc, Ref, 150, 20, 60, 40);
        AddChart(doc, Mover, 20, 170, 100, 50);
        return doc;
    }

    private static void AddChart(EditorDocument doc, string id, int x, int y, int width, int height)
    {
        var el = (OpenChartElement)ElementFactory.Create(doc, "chart")!;
        el.Id = id;
        el.X = x;
        el.Y = y;
        el.Width = width;
        el.Height = height;
        doc.Execute(new AddElementCommand(el));
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E13"), name);

    private static void Drain(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static void Do(UiSession ui, EditorWindow w, Action work)
    {
        ui.Invoke(() => { work(); return true; });
        Drain(ui, w);
    }

    private static void Click(UiSession ui, EditorWindow w, Point p) => Do(ui, w, () =>
    {
        w.CanvasInput.PointerDown(p, MouseButton.Left, ModifierKeys.None);
        w.CanvasInput.PointerUp(p, ModifierKeys.None);
    });

    // Pointer down + one move; the pointer stays down so that guides can be observed.
    private static void Press(UiSession ui, EditorWindow w, Point from, Point to) => Do(ui, w, () =>
    {
        w.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.None);
        w.CanvasInput.PointerMove(to, ModifierKeys.None);
    });

    private static void Release(UiSession ui, EditorWindow w, Point at) =>
        Do(ui, w, () => w.CanvasInput.PointerUp(at, ModifierKeys.None));

    private static Point HandlePoint(UiSession ui, EditorWindow w, string name)
    {
        Assert.True(ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas.Handle." + name) is not null), "no handle " + name);
        return ui.Invoke(() => w.CanvasInput.HandlePoints()[name]);
    }

    private static (int X, int Y, int W, int H) Rect(UiSession ui, EditorDocument doc, string id) => ui.Invoke(() =>
    {
        var el = (OpenChartElement)doc.Find(id)!;
        return (el.X, el.Y, el.Width, el.Height);
    });

    private static (string X, string Y, string W, string H) Props(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        string Text(string name) => ((TextBox?)EditorE2EKit.FindById(w, "Edt.Prop." + name)
            ?? throw new InvalidOperationException("Edt.Prop." + name + " not found")).Text;
        return (Text("x"), Text("y"), Text("width"), Text("height"));
    });

    private static void Collect(DependencyObject root, List<string> ids)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) is { Length: > 0 } id) ids.Add(id);
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++) Collect(VisualTreeHelper.GetChild(root, i), ids);
    }

    private static string[] Ids(UiSession ui, EditorWindow w, string prefix) => ui.Invoke(() =>
    {
        var ids = new List<string>();
        Collect(w, ids);
        return ids.Where(i => i.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(i => i, StringComparer.Ordinal).ToArray();
    });

    private static string[] Selected(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.Selection.Ids.ToArray());

    private static void CanvasPng(UiSession ui, EditorWindow w, string name) => ui.Invoke(() =>
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create((BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source));
        using var fs = File.Create(Shot(name));
        enc.Save(fs);
        return true;
    });

    private static void WithEditor(Action<UiSession, EditorWindow, EditorDocument, string> body)
    {
        using var ui = new UiSession();
        var doc = Fixture();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, doc);
        var dir = EditorE2EKit.TempDir();
        try
        {
            // Snap threshold is in screen px: pin the zoom through the real slider before any gesture.
            Do(ui, w, () => ((Slider)EditorE2EKit.FindById(w, "Edt.Zoom")!).Value = 100);
            Assert.Equal(1.0, ui.Invoke(() => w.CanvasInput.Zoom), 6);
            Do(ui, w, () => doc.Selection.Clear());
            body(ui, w, doc, dir);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    [Fact]
    public void E13_Click_Selects_Shows_Eight_Handles_And_Props_Match() => WithEditor((ui, w, doc, _) =>
    {
        Click(ui, w, new Point(32, 182));

        Assert.Equal(new[] { Mover }, Selected(ui, doc));
        Assert.Equal(8, Ids(ui, w, "Edt.Canvas.Handle.").Length);
        Assert.Equal(("20", "170", "100", "50"), Props(ui, w));
        Assert.Equal((20, 170, 100, 50), Rect(ui, doc, Mover));

        Click(ui, w, new Point(300, 100));
        Assert.Empty(Selected(ui, doc));
        Assert.Empty(Ids(ui, w, "Edt.Canvas.Handle."));
    });

    [Fact]
    public void E13_DragMove_AppliesRect_DuringPointerMove_BeforeRelease() => WithEditor((ui, w, doc, _) =>
    {
        var from = new Point(32, 182);
        var to = new Point(from.X + 127, from.Y); // left edge 147 snaps to the reference left edge 150

        Press(ui, w, from, to);
        var during = Rect(ui, doc, Mover);
        var guides = Ids(ui, w, GuidePrefix);
        var handle = HandlePoint(ui, w, "NW");
        Release(ui, w, to);

        Assert.Equal((150, 170, 100, 50), during);
        Assert.Contains("Edt.Canvas.Guide.V.150", guides);
        Assert.Equal(new Point(150, 170), handle);
        Assert.Equal((150, 170, 100, 50), Rect(ui, doc, Mover));

        Do(ui, w, () => doc.History.Undo());
        Assert.Equal((20, 170, 100, 50), Rect(ui, doc, Mover));
    });

    [Fact]
    public void E13_DragMove_Snaps_Shows_Guide_While_Dragging_And_Props_Follow() => WithEditor((ui, w, doc, _) =>
    {
        var from = new Point(32, 182);
        var to = new Point(from.X + 127, from.Y); // left edge 147, 3 px from the reference left edge 150

        Press(ui, w, from, to);
        var during = Ids(ui, w, GuidePrefix);
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E13-drag-guide.png"));
        Release(ui, w, to);

        Assert.Contains("Edt.Canvas.Guide.V.150", during);
        Assert.Empty(Ids(ui, w, GuidePrefix));
        Assert.Equal((150, 170, 100, 50), Rect(ui, doc, Mover));
        Assert.Equal((150, 20, 60, 40), Rect(ui, doc, Ref));
        Assert.Equal(("150", "170", "100", "50"), Props(ui, w));
    });

    [Fact]
    public void E13_HandleResize_Changes_Size_Only_And_Props_Follow() => WithEditor((ui, w, doc, _) =>
    {
        Click(ui, w, new Point(32, 182));
        var se = HandlePoint(ui, w, "SE");
        var to = new Point(se.X + 17, se.Y + 9);

        Press(ui, w, se, to);
        Release(ui, w, to);

        Assert.Equal((20, 170, 117, 59), Rect(ui, doc, Mover));
        Assert.Equal(("20", "170", "117", "59"), Props(ui, w));
    });

    [Fact]
    public void E13_HandleResize_Snaps_Moving_Edge_And_Clears_Guide() => WithEditor((ui, w, doc, _) =>
    {
        Click(ui, w, new Point(32, 182));
        var e = HandlePoint(ui, w, "E");
        var to = new Point(e.X + 28, e.Y); // right edge 148, 2 px from the reference left edge 150

        Press(ui, w, e, to);
        var during = Ids(ui, w, GuidePrefix);
        Release(ui, w, to);

        Assert.Contains("Edt.Canvas.Guide.V.150", during);
        Assert.Empty(Ids(ui, w, GuidePrefix));
        Assert.Equal((20, 170, 130, 50), Rect(ui, doc, Mover));
        Assert.Equal(("20", "170", "130", "50"), Props(ui, w));
    });

    [Fact]
    public void E13_RubberBand_Selects_Both_And_Group_Moves_Together() => WithEditor((ui, w, doc, _) =>
    {
        var start = new Point(5, 5);
        var end = new Point(300, 235);
        Press(ui, w, start, end);
        Release(ui, w, end);

        Assert.Equal(new[] { Mover, Ref }, Selected(ui, doc).OrderBy(i => i, StringComparer.Ordinal).ToArray());
        Assert.Contains("Edt.Canvas.Sel.Group", Ids(ui, w, "Edt.Canvas.Sel."));
        Assert.Contains("Edt.Canvas.Sel.Key", Ids(ui, w, "Edt.Canvas.Sel."));
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E13-band-selected.png"));

        var from = new Point(32, 182);
        var to = new Point(from.X + 13, from.Y - 37);
        Press(ui, w, from, to);
        Release(ui, w, to);

        Assert.Equal((33, 133, 100, 50), Rect(ui, doc, Mover));
        Assert.Equal((163, -17, 60, 40), Rect(ui, doc, Ref));
    });

    [Fact]
    public void E13_Save_Reopen_Keeps_Moved_And_Resized_Rects() => WithEditor((ui, w, doc, dir) =>
    {
        var from = new Point(32, 182);
        var to = new Point(from.X + 127, from.Y);
        Press(ui, w, from, to);
        Release(ui, w, to);
        var se = HandlePoint(ui, w, "SE");
        var grown = new Point(se.X + 17, se.Y + 9);
        Press(ui, w, se, grown);
        Release(ui, w, grown);
        var moved = Rect(ui, doc, Mover);
        var reference = Rect(ui, doc, Ref);
        Assert.Equal((150, 170, 117, 59), moved);
        CanvasPng(ui, w, "E13-canvas.png");

        var saved = Path.Combine(dir, "e13.otheme");
        EditorE2EKit.SaveTo(ui, w, saved);
        var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, saved);
        try
        {
            Assert.Equal(moved, Rect(ui, doc2, Mover));
            Assert.Equal(reference, Rect(ui, doc2, Ref));
            Do(ui, w2, () => ((Slider)EditorE2EKit.FindById(w2, "Edt.Zoom")!).Value = 100);
            Click(ui, w2, new Point(moved.X + 12, moved.Y + 12));
            Assert.Equal(new[] { Mover }, Selected(ui, doc2));
            Assert.Equal(("150", "170", "117", "59"), Props(ui, w2));
            CanvasPng(ui, w2, "E13-reopen-canvas.png");
            EditorE2EKit.CaptureWindowPng(ui, w2, Shot("E13-reopen.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, null, w2); }
    });
}
