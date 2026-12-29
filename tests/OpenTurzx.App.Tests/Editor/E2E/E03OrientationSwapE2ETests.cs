// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T513 (S50 E03): orientation swap through the real EditorWindow via peers + product seams.
// OLD behaviour (ThemeStudio OrientationEdit.cs:8-9): swaps canvas W/H only; items keep x/y/size (no remap, no clamp).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E03OrientationSwapE2ETests
{
    private const string Landscape = "1920 x 480 px";
    private const string Portrait = "480 x 1920 px";

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private sealed record El(string Id, string Kind, int X, int Y, bool Visible);

    private static El[] Geometry(EditorDocument doc) =>
        doc.Elements.Select(e => new El(e.Id, e.Kind, e.X, e.Y, e.Visible)).ToArray();

    // Popup items live in a Popup: visual-tree FindById cannot reach them, so use the logical tree (copy of StudioEditorWindowTests.Find).
    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var hit = FindLogical(child, id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static FrameworkElement Logical(Window w, string id) =>
        FindLogical(w, id) ?? throw new InvalidOperationException($"AutomationId '{id}' not found in logical tree.");

    private static EditorDocument BuildDoc(int width, int height, (string Kind, int X, int Y)[] layout)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E03", Canvas = new OpenCanvas { Width = width, Height = height }, Background = "#FF101010" }, new FixedClock());
        foreach (var (kind, x, y) in layout)
        {
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException($"ElementFactory returned null for {kind}.");
            el.X = x;
            el.Y = y;
            el.Visible = true;
            el.Binding ??= new OpenBinding { Key = "cpu.usage", Sub = string.Empty, Min = 0, Max = 100 };
            doc.Execute(new AddElementCommand(el));
        }
        return doc;
    }

    private static EditorDocument Landscape3() => BuildDoc(1920, 480, new (string Kind, int X, int Y)[]
    {
        ("label", 40, 60), ("bar", 320, 60), ("ring", 620, 40),
    });

    private static EditorDocument Portrait3() => BuildDoc(480, 1920, new (string Kind, int X, int Y)[]
    {
        ("label", 40, 60), ("bar", 40, 300), ("ring", 240, 300),
    });

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E03"), name);

    private static FrameworkElement Visual(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() => EditorE2EKit.FindById(w, id)) ?? throw new InvalidOperationException($"AutomationId '{id}' not found.");

    private static string Text(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() => ((TextBlock)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException(id))).Text);

    private static (int W, int H) CanvasBitmapPx(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            var src = (BitmapSource)((System.Windows.Controls.Image)(EditorE2EKit.FindById(w, "Edt.Canvas") ?? throw new InvalidOperationException("Edt.Canvas"))).Source;
            return (src.PixelWidth, src.PixelHeight);
        });

    private static (int W, int H) ModelPx(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => (w.Document!.Model.Canvas.Width, w.Document!.Model.Canvas.Height));

    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);

    private static El[] Snapshot(UiSession ui, EditorWindow w) => ui.Invoke(() => Geometry(w.Document!));

    private static ToggleState OrientationState(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)Logical(w, "Edt.Tb.Orientation"))!
            .GetPattern(PatternInterface.Toggle)).ToggleState);

    // Opens the orientation dropdown (Toggle; Toggle does not raise Click).
    private static void OpenPopup(UiSession ui, EditorWindow w) => EditorE2EKit.Toggle(ui, w, "Edt.Tb.Orientation");

    // Invokes a popup Button through its peer (Invoke raises Click -> OnPopupClick closes the popup), then drains ApplicationIdle.
    private static void InvokePopupItem(UiSession ui, EditorWindow w, string id)
    {
        ui.Invoke(() =>
        {
            var el = Logical(w, id);
            var invoke = (IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement((UIElement)el)!.GetPattern(PatternInterface.Invoke);
            invoke.Invoke();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static void Shoot(UiSession ui, EditorWindow w, string name) =>
        EditorE2EKit.CaptureWindowPng(ui, w, Shot(name));

    [Fact]
    public void E03_Horizontal_To_Vertical_Swaps_Canvas_And_Status()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Landscape3());
        try
        {
            Assert.Equal(Landscape, Text(ui, w, "Edt.Status.Size"));
            Assert.Equal((1920, 480), CanvasBitmapPx(ui, w));
            var before = Snapshot(ui, w);
            int d0 = UndoDepth(ui, w); // fixture adds are history steps: assert deltas from here
            Assert.Equal(3, before.Length);
            Shoot(ui, w, "E03-before.png");

            OpenPopup(ui, w);
            InvokePopupItem(ui, w, "Edt.Tb.Orientation.Vertical");

            Assert.Equal((480, 1920), ModelPx(ui, w));
            Assert.Equal(Portrait, Text(ui, w, "Edt.Status.Size"));
            Assert.Equal((480, 1920), CanvasBitmapPx(ui, w));
            Assert.Equal(before, Snapshot(ui, w)); // OLD: items keep x/y/size, no remap (S50 "rects remapped" is wrong)
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
            var msg = Text(ui, w, "Edt.Status.Message");
            Assert.Contains("480", msg);
            Assert.Contains("1920", msg);
            Assert.Equal(ToggleState.Off, OrientationState(ui, w)); // popup closed after item invoke
            Shoot(ui, w, "E03-after-vertical.png");
            EditorE2EKit.CapturePng(ui, Visual(ui, w, "Edt.Canvas"), Shot("E03-canvas-vertical.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E03_Undo_Redo_Restores()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Landscape3());
        try
        {
            var before = Snapshot(ui, w);
            int d0 = UndoDepth(ui, w); // fixture adds are history steps: assert deltas from here
            OpenPopup(ui, w);
            InvokePopupItem(ui, w, "Edt.Tb.Orientation.Vertical");

            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal((1920, 480), ModelPx(ui, w));
            Assert.Equal(Landscape, Text(ui, w, "Edt.Status.Size"));
            Assert.Equal((1920, 480), CanvasBitmapPx(ui, w));
            Assert.Equal(before, Snapshot(ui, w));
            Assert.Equal(d0, UndoDepth(ui, w));
            Shoot(ui, w, "E03-after-undo.png");

            EditorE2EKit.Invoke(ui, w, "Edt.Redo");
            Assert.Equal((480, 1920), ModelPx(ui, w));
            Assert.Equal(Portrait, Text(ui, w, "Edt.Status.Size"));
            Assert.Equal((480, 1920), CanvasBitmapPx(ui, w));
            Assert.Equal(before, Snapshot(ui, w));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E03_Vertical_To_Horizontal_Swaps_Back_One_Undo_Step()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Portrait3());
        try
        {
            Assert.Equal(Portrait, Text(ui, w, "Edt.Status.Size"));
            var before = Snapshot(ui, w);
            int d0 = UndoDepth(ui, w); // fixture adds are history steps: assert deltas from here
            OpenPopup(ui, w);
            InvokePopupItem(ui, w, "Edt.Tb.Orientation.Horizontal");

            Assert.Equal((1920, 480), ModelPx(ui, w));
            Assert.Equal(Landscape, Text(ui, w, "Edt.Status.Size"));
            Assert.Equal((1920, 480), CanvasBitmapPx(ui, w));
            Assert.Equal(before, Snapshot(ui, w));
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
            Assert.Contains("1920", Text(ui, w, "Edt.Status.Message"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E03_SameOrientation_Is_NoOp()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Landscape3());
        try
        {
            var before = Snapshot(ui, w);
            int d0 = UndoDepth(ui, w); // fixture adds are history steps: assert deltas from here
            var msgBefore = Text(ui, w, "Edt.Status.Message");
            OpenPopup(ui, w);
            // Landscape + Horizontal: button stays enabled (WPF), but OrientationCommand CanExecute is false -> Click is a no-op (no Say, no undo step).
            Assert.True(ui.Invoke(() => Logical(w, "Edt.Tb.Orientation.Horizontal").IsEnabled));
            InvokePopupItem(ui, w, "Edt.Tb.Orientation.Horizontal");
            Assert.Equal((1920, 480), ModelPx(ui, w));
            Assert.Equal(Landscape, Text(ui, w, "Edt.Status.Size"));
            Assert.Equal(before, Snapshot(ui, w));
            Assert.Equal(d0, UndoDepth(ui, w));
            Assert.Equal(msgBefore, Text(ui, w, "Edt.Status.Message"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E03_Square_Canvas_Disables_Both_Orientations()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, BuildDoc(800, 800, new (string Kind, int X, int Y)[] { ("label", 40, 60) }));
        try
        {
            var before = Snapshot(ui, w);
            int d0 = UndoDepth(ui, w); // fixture adds are history steps: assert deltas from here
            OpenPopup(ui, w);
            Assert.False(ui.Invoke(() => Logical(w, "Edt.Tb.Orientation.Horizontal").IsEnabled));
            Assert.False(ui.Invoke(() => Logical(w, "Edt.Tb.Orientation.Vertical").IsEnabled));
            Assert.Throws<ElementNotEnabledException>(() => InvokePopupItem(ui, w, "Edt.Tb.Orientation.Vertical"));
            Assert.Throws<ElementNotEnabledException>(() => InvokePopupItem(ui, w, "Edt.Tb.Orientation.Horizontal"));
            Assert.Equal((800, 800), ModelPx(ui, w));
            Assert.Equal((800, 800), CanvasBitmapPx(ui, w));
            Assert.Equal(before, Snapshot(ui, w));
            Assert.Equal(d0, UndoDepth(ui, w));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E03_Save_Reopen_Keeps_Swapped_Canvas_And_Elements()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Landscape3());
        var dir = EditorE2EKit.TempDir();
        try
        {
            OpenPopup(ui, w);
            InvokePopupItem(ui, w, "Edt.Tb.Orientation.Vertical");
            var swapped = Snapshot(ui, w);

            var pathV = Path.Combine(dir, "e03-vertical.otheme");
            EditorE2EKit.SaveTo(ui, w, pathV);
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, pathV);
            try
            {
                Assert.Equal((480, 1920), ui.Invoke(() => (doc2.Model.Canvas.Width, doc2.Model.Canvas.Height)));
                Assert.Equal(swapped, ui.Invoke(() => Geometry(doc2)));
                Assert.Equal(Portrait, Text(ui, w2, "Edt.Status.Size"));
            }
            finally { EditorE2EKit.CloseAll(ui, null, w2); }

            // Undo then save: the saved file must carry the undone state (not stale).
            EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            var pathU = Path.Combine(dir, "e03-undone.otheme");
            EditorE2EKit.SaveTo(ui, w, pathU);
            var (w3, doc3) = EditorE2EKit.ReopenAndLoad(ui, pathU);
            try
            {
                Assert.Equal((1920, 480), ui.Invoke(() => (doc3.Model.Canvas.Width, doc3.Model.Canvas.Height)));
                Assert.Equal(Landscape, Text(ui, w3, "Edt.Status.Size"));
            }
            finally { EditorE2EKit.CloseAll(ui, null, w3); }
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    [Fact]
    public void E03_Double_Swap_Undo_Three_Steps_Restores_Original()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Landscape3());
        try
        {
            var before = Snapshot(ui, w);
            int d0 = UndoDepth(ui, w); // fixture adds are history steps: assert deltas from here
            OpenPopup(ui, w); InvokePopupItem(ui, w, "Edt.Tb.Orientation.Vertical");
            OpenPopup(ui, w); InvokePopupItem(ui, w, "Edt.Tb.Orientation.Horizontal");
            OpenPopup(ui, w); InvokePopupItem(ui, w, "Edt.Tb.Orientation.Vertical");
            Assert.Equal((480, 1920), ModelPx(ui, w));
            Assert.Equal(d0 + 3, UndoDepth(ui, w));

            for (int i = 0; i < 3; i++) EditorE2EKit.Invoke(ui, w, "Edt.Undo");
            Assert.Equal((1920, 480), ModelPx(ui, w));
            Assert.Equal((1920, 480), CanvasBitmapPx(ui, w));
            Assert.Equal(Landscape, Text(ui, w, "Edt.Status.Size"));
            Assert.Equal(before, Snapshot(ui, w));
            Assert.Equal(d0, UndoDepth(ui, w));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E03_Element_Outside_New_Canvas_Is_Kept()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, BuildDoc(1920, 480, new (string Kind, int X, int Y)[] { ("label", 40, 60), ("ring", 1620, 40) }));
        var dir = EditorE2EKit.TempDir();
        try
        {
            var before = Snapshot(ui, w);
            int d0 = UndoDepth(ui, w); // fixture adds are history steps: assert deltas from here
            OpenPopup(ui, w);
            InvokePopupItem(ui, w, "Edt.Tb.Orientation.Vertical");
            // OLD OrientationEdit.cs:8-9: no clamp, no drop. Ring at x=1620 stays outside the 480-wide canvas.
            Assert.Equal(before, Snapshot(ui, w));
            Assert.Contains(Snapshot(ui, w), e => e.Kind == "ring" && e.X == 1620);

            var path = Path.Combine(dir, "e03-outside.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                Assert.Contains(ui.Invoke(() => Geometry(doc2)), e => e.Kind == "ring" && e.X == 1620);
            }
            finally { EditorE2EKit.CloseAll(ui, null, w2); }
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }
}
