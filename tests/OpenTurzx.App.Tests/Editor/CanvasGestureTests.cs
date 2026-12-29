// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// S15 P6 RED: canvas gestures (spec sec 1 "Canvas"/"Keyboard", S09 2.4, S11 2.2-2.3, A02/A03).
// Gestures are driven through the product seam EditorWindow.CanvasInput (PointerDown/Move/Up in theme canvas
// pixels, Key with modifiers). No SendInput, mouse_event, SetCursorPos, Keyboard state or screen capture.
// The WPF handlers only translate real input into CanvasInput, so these tests pin the behaviour.
[Collection("Views")]
public class CanvasGestureTests
{
    private const string HandlePrefix = "Edt.Canvas.Handle.";

    // ---- selection by pointer -------------------------------------------------------------------

    [Fact]
    public void Click_SelectsElementUnderPointer()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "lbl-click-a", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "lbl-click-b", 200, 10, 100, 50);

        Do(ui, () => Click(window, Inside(doc, a)));

        Assert.Equal(new[] { a }, Selected(ui, doc));
        Assert.DoesNotContain(b, Selected(ui, doc));
    }

    [Fact]
    public void CtrlClick_TogglesSelection()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "lbl-ctrl-a", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "lbl-ctrl-b", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));

        Do(ui, () => Click(window, Inside(doc, b), ModifierKeys.Control));
        Assert.Equal(new HashSet<string> { a, b }, Selected(ui, doc).ToHashSet());

        Do(ui, () => Click(window, Inside(doc, a), ModifierKeys.Control));
        Assert.Equal(new[] { b }, Selected(ui, doc));
    }

    [Fact]
    public void ShiftClick_AddsToSelection()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "lbl-shift-a", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "lbl-shift-b", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));

        Do(ui, () => Click(window, Inside(doc, b), ModifierKeys.Shift));

        Assert.Equal(new HashSet<string> { a, b }, Selected(ui, doc).ToHashSet());
    }

    [Fact]
    public void RubberBand_DownOnEmptySpace_SelectsIntersectingElements()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddLabel(ui, doc, "lbl-rb-a", 0, 0);
        var b = AddLabel(ui, doc, "lbl-rb-b", 50, 0);
        var far = AddLabel(ui, doc, "lbl-rb-far", 300, 200);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(new Point(-5, -5), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(120, 60), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(120, 60), ModifierKeys.None);
        });

        var selected = Selected(ui, doc).ToHashSet();
        Assert.Contains(a, selected);
        Assert.Contains(b, selected);
        Assert.DoesNotContain(far, selected);
    }

    // ---- drag / resize (one undo step each) -----------------------------------------------------

    [Fact]
    public void Drag_MovesSelection_AsOneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "lbl-drag", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var before = Origin(ui, doc, id);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(new Point(before.X + 12, before.Y + 12), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(before.X + 17, before.Y + 12), ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(before.X + 22, before.Y + 12), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(before.X + 22, before.Y + 12), ModifierKeys.None);
        });

        var moved = Origin(ui, doc, id);
        Assert.Equal(before.X + 10, moved.X);
        Assert.Equal(before.Y, moved.Y);

        Assert.True(ui.Invoke(() => doc.History.Undo()));
        var afterUndo = Origin(ui, doc, id);
        Assert.Equal(before.X, afterUndo.X);
        Assert.Equal(before.Y, afterUndo.Y);
    }

    [Fact]
    public void HandleDrag_ResizesSelection_AsOneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "img-resize", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var (w0, h0) = Size(ui, doc, id);
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));

        Do(ui, () =>
        {
            var grip = new Point(bounds.Right, bounds.Bottom);
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X + 10, grip.Y + 5), ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X + 20, grip.Y + 10), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(grip.X + 20, grip.Y + 10), ModifierKeys.None);
        });

        var (w1, h1) = Size(ui, doc, id);
        Assert.Equal(w0 + 20, w1, 6);
        Assert.Equal(h0 + 10, h1, 6);

        Assert.True(ui.Invoke(() => doc.History.Undo()));
        var (w2, h2) = Size(ui, doc, id);
        Assert.Equal(w0, w2, 6);
        Assert.Equal(h0, h2, 6);
    }

    [Fact]
    public void HandleDrag_WithShift_KeepsAspectRatio()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "img-resize-shift", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var (w0, h0) = Size(ui, doc, id);
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));

        Do(ui, () =>
        {
            var grip = new Point(bounds.Right, bounds.Bottom);
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X + 20, grip.Y + 2), ModifierKeys.Shift);
            window.CanvasInput.PointerUp(new Point(grip.X + 20, grip.Y + 2), ModifierKeys.Shift);
        });

        var (w1, h1) = Size(ui, doc, id);
        Assert.True(w1 > w0, "resize did not change width");
        Assert.Equal(w0 / h0, w1 / h1, 2);
    }

    [Fact]
    public void Escape_DuringDrag_CancelsWithoutDocumentChange()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddLabel(ui, doc, "lbl-esc-drag", 100, 100);
        Do(ui, () => Click(window, Inside(doc, id)));
        var before = Origin(ui, doc, id);

        var escHandled = ui.Invoke(() =>
        {
            window.CanvasInput.PointerDown(new Point(before.X + 12, before.Y + 12), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(before.X + 40, before.Y + 30), ModifierKeys.None);
            var handled = window.CanvasInput.Key(Key.Escape, ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(before.X + 40, before.Y + 30), ModifierKeys.None);
            return handled;
        });

        Assert.True(escHandled);
        var after = Origin(ui, doc, id);
        Assert.Equal(before.X, after.X);
        Assert.Equal(before.Y, after.Y);
    }

    // ---- keyboard ---------------------------------------------------------------------------------

    [Fact]
    public void ArrowRight_NudgesOnePixel_AsOneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddLabel(ui, doc, "lbl-nudge", 100, 100);
        Do(ui, () => doc.Selection.SelectOnly(id));
        var before = Origin(ui, doc, id);

        Assert.True(ui.Invoke(() => window.CanvasInput.Key(Key.Right, ModifierKeys.None)));

        Assert.Equal(before.X + 1, Origin(ui, doc, id).X);
        Assert.True(ui.Invoke(() => doc.History.Undo()));
        Assert.Equal(before.X, Origin(ui, doc, id).X);
    }

    [Fact]
    public void ShiftArrowRight_NudgesTenPixels()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddLabel(ui, doc, "lbl-shift-nudge", 100, 100);
        Do(ui, () => doc.Selection.SelectOnly(id));
        var before = Origin(ui, doc, id);

        Assert.True(ui.Invoke(() => window.CanvasInput.Key(Key.Right, ModifierKeys.Shift)));

        Assert.Equal(before.X + 10, Origin(ui, doc, id).X);
    }

    [Fact]
    public void Delete_RemovesSelectedElement()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddLabel(ui, doc, "lbl-del", 10, 10);
        Do(ui, () => doc.Selection.SelectOnly(id));

        Assert.True(ui.Invoke(() => window.CanvasInput.Key(Key.Delete, ModifierKeys.None)));

        Assert.Null(ui.Invoke(() => doc.Find(id)));
    }

    [Fact]
    public void Delete_DuringDrag_EndsDragAndUndoRestoresOriginalPosition()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "img-del-drag", 40, 40, 100, 50);
        var before = Origin(ui, doc, id);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(new Point(before.X + 12, before.Y + 12), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(before.X + 32, before.Y + 12), ModifierKeys.None);
        });
        Assert.Equal(before.X + 20, Origin(ui, doc, id).X);

        Assert.True(ui.Invoke(() => window.CanvasInput.Key(Key.Delete, ModifierKeys.None)));
        Do(ui, () => window.CanvasInput.PointerUp(new Point(before.X + 32, before.Y + 12), ModifierKeys.None));

        Assert.Null(ui.Invoke(() => doc.Find(id)));
        Assert.True(ui.Invoke(() => doc.History.Undo()));
        Assert.Equal(before, Origin(ui, doc, id));
    }

    [Fact]
    public void CtrlA_SelectsAllElements()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddLabel(ui, doc, "lbl-all-a", 0, 0);
        var b = AddLabel(ui, doc, "lbl-all-b", 50, 0);
        Do(ui, () => doc.Selection.SelectOnly(a));

        Assert.True(ui.Invoke(() => window.CanvasInput.Key(Key.A, ModifierKeys.Control)));

        var selected = Selected(ui, doc).ToHashSet();
        Assert.Equal(2, selected.Count);
        Assert.Contains(a, selected);
        Assert.Contains(b, selected);
    }

    // ---- handles ----------------------------------------------------------------------------------

    [Fact]
    public void OneSelectedItem_ShowsEightHandles()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "lbl-handles", 0, 0, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        Assert.Single(Selected(ui, doc));
        Do(ui, () => window.UpdateLayout());

        var handles = ui.Invoke(() => CollectIds(window)
            .Where(s => s.StartsWith(HandlePrefix, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList());

        Assert.Equal(8, handles.Count);
    }

    // ---- S15 gap slice 1 RED (C1-C5): snapping, guides, live resize, deadzone ---------------------
    // Values from docs\specs\S15-gap-analysis.md rows C1-C5: snap threshold 6 screen px / zoom (each test sets its zoom explicitly),
    // move deadzone 5 screen px (Euclidean), resize snaps only the moving edges and is rejected below 4 px.
    // Guide overlay ids encode the line position: Edt.Canvas.Guide.V.<x> (vertical) / Edt.Canvas.Guide.H.<y>.
    // Fixture: canvas 320x240. Reference image at (150,20) 60x40 gives x lines 150/180/210 and y lines 20/40/60.

    private const string GuidePrefix = "Edt.Canvas.Guide.";

    [Fact]
    public void Move_SnapsLeftEdge_ToOtherElementLeftEdge_WithinSixPx()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        AddImage(ui, doc, "img-snap-ref", 150, 20, 60, 40);
        var mover = AddImage(ui, doc, "img-snap-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        // Left edge 147 is 3 px from 150 -> snaps to 150. Y stays 170 (no y line within 6 px).
        Do(ui, () => DragBy(window, Inside(doc, mover), 127, 0));

        var o = Origin(ui, doc, mover);
        Assert.Equal(150.0, o.X, 6);
        Assert.Equal(170.0, o.Y, 6);
    }

    [Fact]
    public void Move_SixPxAway_Snaps_SevenPxAway_DoesNotSnap()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        AddImage(ui, doc, "img-thr-ref", 150, 20, 60, 40);
        var mover = AddImage(ui, doc, "img-thr-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        // Left 144 is exactly 6 px from 150 -> snaps (threshold is inclusive at 6).
        Do(ui, () => DragBy(window, Inside(doc, mover), 124, 0));
        Assert.Equal(150.0, Origin(ui, doc, mover).X, 6);

        // Left is now 150. Nudge by -7 -> left 143, 7 px from 150 -> no snap.
        Do(ui, () => DragBy(window, Inside(doc, mover), -7, 0));
        Assert.Equal(143.0, Origin(ui, doc, mover).X, 6);
    }

    [Fact]
    public void Move_WithAltHeld_DoesNotSnap()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        AddImage(ui, doc, "img-alt-ref", 150, 20, 60, 40);
        var mover = AddImage(ui, doc, "img-alt-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        Do(ui, () => DragBy(window, Inside(doc, mover), 127, 0, ModifierKeys.Alt));

        Assert.Equal(147.0, Origin(ui, doc, mover).X, 6);
    }

    [Fact]
    public void Move_SnapsCentreX_ToCanvasCentre()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var mover = AddImage(ui, doc, "img-centre-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        // Centre 158 is 2 px from canvas centre 160 -> left becomes 110.
        Do(ui, () => DragBy(window, Inside(doc, mover), 88, 0));

        Assert.Equal(110.0, Origin(ui, doc, mover).X, 6);
    }

    [Fact]
    public void Move_SnapsRightEdge_ToCanvasRightEdge()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var mover = AddImage(ui, doc, "img-edge-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        // Right 316 is 4 px from canvas right 320 -> left becomes 220.
        Do(ui, () => DragBy(window, Inside(doc, mover), 196, 0));

        Assert.Equal(220.0, Origin(ui, doc, mover).X, 6);
    }

    [Fact]
    public void Move_ShowsSingleGuide_WhileDragging_ClearedOnPointerUp()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        AddImage(ui, doc, "img-guide-ref", 150, 20, 60, 40);
        var mover = AddImage(ui, doc, "img-guide-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));
        var from = Inside(doc, mover);
        var to = new Point(from.X + 127, from.Y);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(to, ModifierKeys.None);
        });
        Assert.Equal(new[] { GuidePrefix + "V.150" }, Guides(ui, window));

        Do(ui, () => window.CanvasInput.PointerUp(to, ModifierKeys.None));
        Assert.Empty(Guides(ui, window));
    }

    [Fact]
    public void Resize_SnapsMovingEdge_ShowsGuide_ClearedOnPointerUp()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        AddImage(ui, doc, "img-rsnap-ref", 150, 20, 60, 40);
        // T54: plain images are ratio-locked (no snap), so the snapping mover is a chart.
        var mover = AddChart(ui, doc, "chart-rsnap-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(mover)!));
        var grip = new Point(bounds.Right, bounds.Bottom);
        var to = new Point(grip.X + 27, grip.Y);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(to, ModifierKeys.None);
        });
        // Right edge 147 is 3 px from 150 -> snapped, one vertical guide at 150.
        Assert.Equal(new[] { GuidePrefix + "V.150" }, Guides(ui, window));

        Do(ui, () => window.CanvasInput.PointerUp(to, ModifierKeys.None));
        var (w, h) = Size(ui, doc, mover);
        Assert.Equal(130.0, w, 6);
        Assert.Equal(50.0, h, 6);
        Assert.Empty(Guides(ui, window));
    }

    [Fact]
    public void LiveResize_UpdatesSize_DuringPointerMove_StillOneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddImage(ui, doc, "img-live", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));
        var grip = new Point(bounds.Right, bounds.Bottom);

        // +10/+5 keeps right 150 and bottom 95 clear of every snap line (160 centre, 240 canvas bottom).
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X + 10, grip.Y + 5), ModifierKeys.None);
        });
        var during = Size(ui, doc, id);
        Assert.Equal(110.0, during.W, 6);
        Assert.Equal(55.0, during.H, 6);

        Do(ui, () => window.CanvasInput.PointerUp(new Point(grip.X + 10, grip.Y + 5), ModifierKeys.None));
        Assert.Equal(110.0, Size(ui, doc, id).W, 6);

        // Add is step 1, the live resize is exactly one step 2: a single Undo restores the original 100x50.
        Assert.True(ui.Invoke(() => doc.History.Undo()));
        var after = Size(ui, doc, id);
        Assert.Equal(100.0, after.W, 6);
        Assert.Equal(50.0, after.H, 6);
    }

    [Fact]
    public void Drag_LessThanFivePx_IsClick_NoMove()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddImage(ui, doc, "img-deadzone", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var before = Origin(ui, doc, id);

        // (3,3) is 4.24 px Euclidean: below the 5 px deadzone, so no move.
        Do(ui, () => DragBy(window, Inside(doc, id), 3, 3));
        Assert.Equal(before.X, Origin(ui, doc, id).X, 6);
        Assert.Equal(before.Y, Origin(ui, doc, id).Y, 6);

        // (4,0) is 4 px: still a click.
        Do(ui, () => DragBy(window, Inside(doc, id), 4, 0));
        Assert.Equal(before.X, Origin(ui, doc, id).X, 6);
        Assert.Equal(before.Y, Origin(ui, doc, id).Y, 6);
    }

    // ---- S15 gap slice 1 (C1, C2, C5): zoom-scaled thresholds, handle slop, C2 minimum size ----------

    [Fact]
    public void Move_AtZoomHalf_SnapsWhenTwelveCanvasPxAway()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 50);
        AddImage(ui, doc, "img-z50-ref", 40, 20, 20, 40);
        var mover = AddImage(ui, doc, "img-z50-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        // Threshold 6 screen px = 12 canvas px at zoom 0.5. Left 28 is 12 canvas px from 40 -> snaps to 40.
        Do(ui, () => DragPastDeadzone(window, Inside(doc, mover), 8));

        Assert.Equal(40.0, Origin(ui, doc, mover).X, 6);
    }

    [Fact]
    public void Move_AtZoomHalf_ThirteenCanvasPxAway_DoesNotSnap()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 50);
        AddImage(ui, doc, "img-z50-far-ref", 40, 20, 20, 40);
        var mover = AddImage(ui, doc, "img-z50-far-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        // Left 27 is 13 canvas px from 40 (> 12) -> no snap.
        Do(ui, () => DragPastDeadzone(window, Inside(doc, mover), 7));

        Assert.Equal(27.0, Origin(ui, doc, mover).X, 6);
    }

    [Fact]
    public void Move_AtZoomTwo_SnapsWhenThreeCanvasPxAway()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 200);
        AddImage(ui, doc, "img-z200-ref", 40, 20, 20, 40);
        var mover = AddImage(ui, doc, "img-z200-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        // Threshold 6 screen px = 3 canvas px at zoom 2. Left 37 is 3 canvas px from 40 -> snaps.
        Do(ui, () => DragPastDeadzone(window, Inside(doc, mover), 17));

        Assert.Equal(40.0, Origin(ui, doc, mover).X, 6);
    }

    [Fact]
    public void Move_AtZoomTwo_FourCanvasPxAway_DoesNotSnap()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 200);
        AddImage(ui, doc, "img-z200-far-ref", 40, 20, 20, 40);
        var mover = AddImage(ui, doc, "img-z200-far-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));

        // Left 36 is 4 canvas px from 40 (> 3) -> no snap.
        Do(ui, () => DragPastDeadzone(window, Inside(doc, mover), 16));

        Assert.Equal(36.0, Origin(ui, doc, mover).X, 6);
    }

    [Fact]
    public void PointerDown_FourPxFromSeHandle_StartsResize_NotMove()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddImage(ui, doc, "img-slop", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));
        var grip = new Point(bounds.Right, bounds.Bottom);
        var before = Origin(ui, doc, id);

        // SE handle at the grip; pointer exactly 4 px outside it (HandleSlop 4) must grab the handle.
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(new Point(grip.X + 4, grip.Y), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X + 14, grip.Y + 5), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(grip.X + 14, grip.Y + 5), ModifierKeys.None);
        });

        var (w, h) = Size(ui, doc, id);
        Assert.Equal(110.0, w, 6);
        Assert.Equal(55.0, h, 6);
        Assert.Equal(before.X, Origin(ui, doc, id).X, 6);
    }

    [Fact]
    public void Resize_BelowFourPx_IsClampedOrRejected_C2()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddImage(ui, doc, "img-c2", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));
        var grip = new Point(bounds.Right, bounds.Bottom);

        // Drags the SE grip to a 2 x 2 box. S15-gap-analysis C2: a resize shrinking below 4 px is clamped or rejected.
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X - 98, grip.Y - 48), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(grip.X - 98, grip.Y - 48), ModifierKeys.None);
        });

        var (w, h) = Size(ui, doc, id);
        Assert.True(w >= 4.0 && h >= 4.0, $"resize to {w}x{h} breaks the 4 px minimum (C2)");
    }

    // Sets the view zoom through the real Edt.Zoom slider (percent) and checks that the canvas input received it.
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

    // Down at from, a vertical move of 11 canvas px (clears the deadzone at every zoom used here), then the horizontal delta.
    private static void DragPastDeadzone(EditorWindow window, Point from, double dx)
    {
        window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.None);
        window.CanvasInput.PointerMove(new Point(from.X, from.Y - 11), ModifierKeys.None);
        var to = new Point(from.X + dx, from.Y - 11);
        window.CanvasInput.PointerMove(to, ModifierKeys.None);
        window.CanvasInput.PointerUp(to, ModifierKeys.None);
    }

    // Pointer down at from, one move to from+(dx,dy) with mods, pointer up there. Must run inside Do.
    private static void DragBy(EditorWindow window, Point from, double dx, double dy, ModifierKeys mods = ModifierKeys.None)
    {
        var to = new Point(from.X + dx, from.Y + dy);
        window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.None);
        window.CanvasInput.PointerMove(to, mods);
        window.CanvasInput.PointerUp(to, mods);
    }

    // Guide overlay ids currently in the visual tree (sorted).
    private static IReadOnlyList<string> Guides(UiSession ui, EditorWindow window) =>
        ui.Invoke(() => (IReadOnlyList<string>)CollectIds(window)
            .Where(s => s.StartsWith(GuidePrefix, StringComparison.Ordinal))
            .OrderBy(s => s, StringComparer.Ordinal).ToList());

    // ---- S15 gap slice 2 RED (C7, C10, C11, C13, C14) ---------------------------------------------
    // Original constants (B1 sources): wheel zoom factor 1.0015 per delta unit (Math.Pow(1.0015, delta));
    // zoom clamp 0.25..4 (MainWindow.xaml.cs ZoomAround); ring band = [r - thickness - 4, r + 4] from the ring
    // centre (Core Edit ArcHit.OnRing, Tolerance 4); ring-vs-layer tie-break: smaller area wins (MainViewModel.HitTest);
    // press on an already selected item of a multi-selection makes it the key item, release without movement
    // collapses to it (MainWindow.Canvas2 _mvCollapse); hover cursors NW/SE SizeNWSE, N/S SizeNS, NE/SW SizeNESW,
    // E/W SizeWE, SizeAll over an item (MainWindow.xaml.cs OnMove). Pan: view offset += pointer delta (OnMove).
    // Ids (design): group frame Edt.Canvas.Sel.Group, item frames Edt.Canvas.Sel.<n> (n = selection index, 0 = key),
    // key marker Edt.Canvas.Sel.Key.
    private const string SelPrefix = "Edt.Canvas.Sel.";

    [Fact]
    public void RingHole_Click_PicksElementBelow_NotTheRing()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var under = AddImage(ui, doc, "s2-under", 0, 0, 200, 200);
        AddRing(ui, doc, "s2-ring", 10, 10, 100, 10);

        Do(ui, () => Click(window, new Point(60, 60))); // ring centre: inside the hole, off the band

        Assert.Equal(new[] { under }, Selected(ui, doc));
    }

    [Fact]
    public void RingBand_Click_PicksRing()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        AddImage(ui, doc, "s2-under", 0, 0, 200, 200);
        var ring = AddRing(ui, doc, "s2-ring", 10, 10, 100, 10);

        Do(ui, () => Click(window, new Point(15, 60))); // d=45 from centre, inside [40-4, 50+4]

        Assert.Equal(new[] { ring }, Selected(ui, doc));
    }

    [Fact]
    public void RingVsSmallerElement_Overlap_SmallestAreaWins()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var small = AddImage(ui, doc, "s2-small", 0, 40, 30, 40); // area 1200 < ring box 10000
        AddRing(ui, doc, "s2-ring", 10, 10, 100, 10);

        Do(ui, () => Click(window, new Point(15, 60)));

        Assert.Equal(new[] { small }, Selected(ui, doc));
    }

    [Fact]
    public void RingVsLargerElement_Overlap_RingWins()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        AddImage(ui, doc, "s2-big", 0, 0, 300, 300); // area 90000 > ring box 10000
        var ring = AddRing(ui, doc, "s2-ring", 10, 10, 100, 10);

        Do(ui, () => Click(window, new Point(15, 60)));

        Assert.Equal(new[] { ring }, Selected(ui, doc));
    }

    [Fact]
    public void Wheel_Up_ZoomsIn_AroundPointer_KeepingPointFixed()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var screen = new Point(100, 80);

        var (zoom, ox, oy) = ui.Invoke(() =>
        {
            var ci = window.CanvasInput;
            ci.Zoom = 1;
            ci.ViewportSize = new Size(200, 200); // T217: pan clamp needs a scrollable image (T211)
            ci.ImageSize = new Size(2000, 2000);
            ci.Wheel(screen, 120, ModifierKeys.None);
            return (ci.Zoom, ci.ViewOffset.X, ci.ViewOffset.Y);
        });

        Assert.Equal(Math.Pow(1.0015, 120), zoom, 9);
        Assert.Equal(screen.X, (screen.X - ox) / zoom, 6);
        Assert.Equal(screen.Y, (screen.Y - oy) / zoom, 6);
    }

    [Fact]
    public void Wheel_ClampsZoom_ToOriginalRange_QuarterToFour()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);

        var (max, min) = ui.Invoke(() =>
        {
            var ci = window.CanvasInput;
            ci.Zoom = 1;
            ci.Wheel(new Point(50, 50), 100000, ModifierKeys.None);
            double hi = ci.Zoom;
            ci.Wheel(new Point(50, 50), -1000000, ModifierKeys.None);
            return (hi, ci.Zoom);
        });

        Assert.Equal(4, max, 6);
        Assert.Equal(0.25, min, 6);
    }

    [Theory]
    [InlineData(MouseButton.Middle)]
    [InlineData(MouseButton.Right)]
    public void MiddleOrRightDrag_PansView_DocumentUnchanged(MouseButton button)
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "s2-pan", 20, 20, 100, 50);
        var before = Origin(ui, doc, id);

        var (ox, oy) = ui.Invoke(() =>
        {
            var ci = window.CanvasInput;
            ci.Zoom = 1;
            ci.ViewportSize = new Size(800, 600); // T217: image smaller than viewport leaves pan room [0, vp-img] (T211)
            ci.ImageSize = new Size(100, 100);
            ci.PointerDown(new Point(100, 100), button, ModifierKeys.None);
            ci.PointerMove(new Point(130, 120), ModifierKeys.None);
            ci.PointerUp(new Point(130, 120), ModifierKeys.None);
            return (ci.ViewOffset.X, ci.ViewOffset.Y);
        });

        Assert.Equal(30, ox, 6);
        Assert.Equal(20, oy, 6);
        Assert.Equal(before, Origin(ui, doc, id));
    }

    [Fact]
    public void MultiSelection_ShowsGroupFrame_PerItemFrames_KeyMarker_AndNoSingleHandles()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "s2-m-a", 10, 10, 60, 40);
        var b = AddImage(ui, doc, "s2-m-b", 120, 60, 60, 40);
        Do(ui, () =>
        {
            Click(window, Inside(doc, a));
            Click(window, Inside(doc, b), ModifierKeys.Control);
        });
        Assert.Equal(2, Selected(ui, doc).Count);
        Do(ui, () => window.UpdateLayout());

        var ids = ui.Invoke(() => CollectIds(window)
            .Where(s => s.StartsWith(SelPrefix, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).ToList());
        var handles = ui.Invoke(() => CollectIds(window)
            .Where(s => s.StartsWith(HandlePrefix, StringComparison.Ordinal)).ToList());

        Assert.Contains(SelPrefix + "Group", ids);
        Assert.Contains(SelPrefix + "0", ids);
        Assert.Contains(SelPrefix + "1", ids);
        Assert.Contains(SelPrefix + "Key", ids);
        Assert.Empty(handles);
    }

    [Fact]
    public void PressOnSelectedItem_InMultiSelection_MakesItKeyItem_BeforeRelease()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "s2-k-a", 10, 10, 60, 40);
        var b = AddImage(ui, doc, "s2-k-b", 120, 60, 60, 40);
        Do(ui, () =>
        {
            Click(window, Inside(doc, a));
            Click(window, Inside(doc, b), ModifierKeys.Control);
            window.CanvasInput.PointerDown(Inside(doc, b), MouseButton.Left, ModifierKeys.None);
        });

        var ids = Selected(ui, doc);
        Assert.Equal(2, ids.Count);
        Assert.Equal(b, ids[0]);

        Do(ui, () => window.CanvasInput.PointerUp(Inside(doc, b), ModifierKeys.None));
    }

    [Fact]
    public void ClickOnSelectedItem_InMultiSelection_CollapsesToThatItem()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "s2-c-a", 10, 10, 60, 40);
        var b = AddImage(ui, doc, "s2-c-b", 120, 60, 60, 40);

        Do(ui, () =>
        {
            Click(window, Inside(doc, a));
            Click(window, Inside(doc, b), ModifierKeys.Control);
            Click(window, Inside(doc, b));
        });

        Assert.Equal(new[] { b }, Selected(ui, doc));
    }

    [Theory]
    [InlineData("NW", nameof(Cursors.SizeNWSE))]
    [InlineData("N", nameof(Cursors.SizeNS))]
    [InlineData("NE", nameof(Cursors.SizeNESW))]
    [InlineData("E", nameof(Cursors.SizeWE))]
    [InlineData("SE", nameof(Cursors.SizeNWSE))]
    [InlineData("S", nameof(Cursors.SizeNS))]
    [InlineData("SW", nameof(Cursors.SizeNESW))]
    [InlineData("W", nameof(Cursors.SizeWE))]
    public void Hover_OverHandle_ShowsDirectionalCursor(string handle, string cursorName)
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "s2-cur", 20, 20, 100, 60);
        Do(ui, () => Click(window, Inside(doc, id)));
        var expected = (Cursor)typeof(Cursors).GetProperty(cursorName)!.GetValue(null)!;

        var actual = ui.Invoke(() =>
        {
            var ci = window.CanvasInput;
            ci.PointerHover(ci.HandlePoints()[handle]);
            return ci.HoverCursor;
        });

        Assert.Same(expected, actual);
    }

    [Fact]
    public void Hover_OverItemBody_ShowsSizeAll()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "s2-body", 20, 20, 100, 60);
        Do(ui, () => Click(window, Inside(doc, id)));

        var actual = ui.Invoke(() =>
        {
            var ci = window.CanvasInput;
            ci.PointerHover(Inside(doc, id));
            return ci.HoverCursor;
        });

        Assert.Same(Cursors.SizeAll, actual);
    }

    private static string AddRing(UiSession ui, EditorDocument doc, string id, int x, int y, int diameter, int thickness)
    {
        return ui.Invoke(() =>
        {
            var el = (OpenRingElement)ElementFactory.Create(doc, "ring")!;
            el.Id = id;
            el.X = x;
            el.Y = y;
            el.Diameter = diameter;
            el.Thickness = thickness;
            doc.Execute(new AddElementCommand(el));
            return id;
        });
    }

    // ---- T53 RED: Ctrl/Shift click deferred to mouse-up, band 5 px dead zone ----------------------

    [Fact]
    public void CtrlPress_DoesNotToggleUntilUp()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-a", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-b", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));

        Do(ui, () => window.CanvasInput.PointerDown(Inside(doc, b), MouseButton.Left, ModifierKeys.Control));
        Assert.Equal(new[] { a }, Selected(ui, doc));
        Do(ui, () => window.CanvasInput.PointerUp(Inside(doc, b), ModifierKeys.Control));
        Assert.Equal(new HashSet<string> { a, b }, Selected(ui, doc).ToHashSet());

        // Ctrl on a selected element deselects on up only.
        Do(ui, () => window.CanvasInput.PointerDown(Inside(doc, a), MouseButton.Left, ModifierKeys.Control));
        Assert.Equal(new HashSet<string> { a, b }, Selected(ui, doc).ToHashSet());
        Do(ui, () => window.CanvasInput.PointerUp(Inside(doc, a), ModifierKeys.Control));
        Assert.Equal(new[] { b }, Selected(ui, doc));
    }

    [Fact]
    public void ShiftPress_AddsOnUp_NoOpWhenPresent()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-sa", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-sb", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));

        Do(ui, () => window.CanvasInput.PointerDown(Inside(doc, b), MouseButton.Left, ModifierKeys.Shift));
        Assert.Equal(new[] { a }, Selected(ui, doc));
        Do(ui, () => window.CanvasInput.PointerUp(Inside(doc, b), ModifierKeys.Shift));
        Assert.Equal(new HashSet<string> { a, b }, Selected(ui, doc).ToHashSet());

        Do(ui, () => Click(window, Inside(doc, a), ModifierKeys.Shift));
        Assert.Equal(new HashSet<string> { a, b }, Selected(ui, doc).ToHashSet());
    }

    [Fact]
    public void CtrlPress_MovePast5px_BecomesAdditiveBand()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-ba", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-bb", 10, 100, 100, 50);
        var c = AddImage(ui, doc, "t53-bc", 10, 160, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));

        var from = Inside(doc, b);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.Control);
            window.CanvasInput.PointerMove(new Point(from.X + 5, from.Y + 5), ModifierKeys.Control);
            window.CanvasInput.PointerMove(new Point(from.X + 5, from.Y + 70), ModifierKeys.Control);
            window.CanvasInput.PointerUp(new Point(from.X + 5, from.Y + 70), ModifierKeys.Control);
        });

        Assert.Equal(new HashSet<string> { a, b, c }, Selected(ui, doc).ToHashSet());
    }

    [Fact]
    public void CtrlPress_OnSelected_MovePast5px_DoesNotToggleOff()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-ca", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-cb", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));
        Do(ui, () => Click(window, Inside(doc, b), ModifierKeys.Control));

        var from = Inside(doc, b);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.Control);
            window.CanvasInput.PointerMove(new Point(from.X + 5, from.Y), ModifierKeys.Control);
            window.CanvasInput.PointerUp(new Point(from.X + 5, from.Y), ModifierKeys.Control);
        });

        Assert.Contains(b, Selected(ui, doc));
        Assert.Contains(a, Selected(ui, doc));
    }

    [Fact]
    public void CtrlPress_Move4pxBothAxes_StillToggles()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-4a", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-4b", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));
        SetZoom(ui, window, 100);

        var from = Inside(doc, b);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.Control);
            window.CanvasInput.PointerMove(new Point(from.X + 4, from.Y + 4), ModifierKeys.Control);
            window.CanvasInput.PointerUp(new Point(from.X + 4, from.Y + 4), ModifierKeys.Control);
        });

        Assert.Equal(new HashSet<string> { a, b }, Selected(ui, doc).ToHashSet());
    }

    [Fact]
    public void Deadzone_ScalesWithZoom()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-za", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-zb", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));
        Do(ui, () => Click(window, Inside(doc, b), ModifierKeys.Control));

        // Zoom 2: 8 canvas px = 16 screen px = band, b (selected) must stay selected.
        SetZoom(ui, window, 200);
        var from = Inside(doc, b);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.Control);
            window.CanvasInput.PointerMove(new Point(from.X + 8, from.Y), ModifierKeys.Control);
            window.CanvasInput.PointerUp(new Point(from.X + 8, from.Y), ModifierKeys.Control);
        });
        Assert.Contains(b, Selected(ui, doc));

        // Zoom 0.5: 6 canvas px = 3 screen px = click -> toggles b off.
        SetZoom(ui, window, 50);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(from, MouseButton.Left, ModifierKeys.Control);
            window.CanvasInput.PointerMove(new Point(from.X + 6, from.Y), ModifierKeys.Control);
            window.CanvasInput.PointerUp(new Point(from.X + 6, from.Y), ModifierKeys.Control);
        });
        Assert.DoesNotContain(b, Selected(ui, doc));
        Assert.Contains(a, Selected(ui, doc));
    }

    [Fact]
    public void PlainBand_Under5px_NoBand()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-pa", 10, 10, 100, 50);
        SetZoom(ui, window, 100);
        Do(ui, () => Click(window, Inside(doc, a)));

        // Empty press at (-5,-5); move 4 px both axes: band rect would not reach a anyway, but the
        // selection must stay untouched during the dead zone and be cleared on release.
        var from = new Point(5, 5);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(new Point(300, 200), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(304, 204), ModifierKeys.None);
        });
        Assert.Equal(new[] { a }, Selected(ui, doc));
        Do(ui, () => window.CanvasInput.PointerUp(new Point(304, 204), ModifierKeys.None));
        Assert.Empty(Selected(ui, doc));

        // Ctrl/Shift release inside the dead zone keeps the selection.
        Do(ui, () => Click(window, Inside(doc, a)));
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(new Point(300, 200), MouseButton.Left, ModifierKeys.Control);
            window.CanvasInput.PointerMove(new Point(303, 203), ModifierKeys.Control);
            window.CanvasInput.PointerUp(new Point(303, 203), ModifierKeys.Control);
        });
        Assert.Equal(new[] { a }, Selected(ui, doc));
        Assert.Equal(5.0, from.X);
    }

    [Fact]
    public void PlainBand_Press_NothingChangesUntilDeadZonePassed()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-qa", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-qb", 200, 10, 100, 50);
        SetZoom(ui, window, 100);
        Do(ui, () => Click(window, Inside(doc, a)));

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(new Point(190, 5), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(194, 9), ModifierKeys.None);
        });
        Assert.Equal(new[] { a }, Selected(ui, doc));
        Do(ui, () =>
        {
            window.CanvasInput.PointerMove(new Point(260, 40), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(260, 40), ModifierKeys.None);
        });
        Assert.Equal(new[] { b }, Selected(ui, doc));
    }

    [Fact]
    public void CtrlPress_EscapeDuringPending_NothingToggled_LaterUpNoOp()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-ea", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-eb", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));

        Do(ui, () => window.CanvasInput.PointerDown(Inside(doc, b), MouseButton.Left, ModifierKeys.Control));
        Do(ui, () => window.CanvasInput.Key(Key.Escape, ModifierKeys.None));
        Do(ui, () => window.CanvasInput.PointerUp(Inside(doc, b), ModifierKeys.Control));
        Assert.Equal(new[] { a }, Selected(ui, doc));
    }

    [Fact]
    public void CtrlClick_FiresOneChangedPerToggle()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var a = AddImage(ui, doc, "t53-na", 10, 10, 100, 50);
        var b = AddImage(ui, doc, "t53-nb", 200, 10, 100, 50);
        Do(ui, () => Click(window, Inside(doc, a)));

        int changed = 0;
        Do(ui, () => window.CanvasInput.Changed += () => changed++);
        Do(ui, () => window.CanvasInput.PointerDown(Inside(doc, b), MouseButton.Left, ModifierKeys.Control));
        Assert.Equal(0, changed);
        Do(ui, () => window.CanvasInput.PointerUp(Inside(doc, b), ModifierKeys.Control));
        Assert.Equal(1, changed);
    }

    [Fact]
    public void RubberBand_OverLabelVisibleText_NotOrigin_SelectsIt()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var lbl = ui.Invoke(() =>
        {
            var el = (OpenLabelElement)ElementFactory.Create(doc, "label")!;
            el.Id = "t53-lbl-wide";
            el.X = 10;
            el.Y = 100;
            el.Text = "WWWWWWWWWWWWWWWWWWWWWWWW";
            doc.Execute(new AddElementCommand(el));
            return el.Id;
        });
        SetZoom(ui, window, 100);

        // Band starts and ends well right of the label origin, over the rendered text.
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(new Point(150, 90), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(180, 130), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(180, 130), ModifierKeys.None);
        });
        Assert.Contains(lbl, Selected(ui, doc));
    }

    // ---- S15 P6 RED: Escape key behavior (spec S15 sec 1 "Keyboard", S09 2.4) ---------------------

    [Fact]
    public void Escape_WithOneElementSelected_ClearsSelection_KeyHandled()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddLabel(ui, doc, "lbl-esc-one", 100, 100);
        Do(ui, () => Click(window, WindowCenter(ui, window, doc, id)));

        Assert.Equal(new[] { id }, Selected(ui, doc));

        var handled = ui.Invoke(() => window.CanvasInput.Key(Key.Escape, ModifierKeys.None));

        Assert.True(handled);
        Assert.Empty(Selected(ui, doc));
    }

    [Fact]
    public void Escape_WithEmptySelection_DoesNotThrow()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        Do(ui, () => doc.Selection.Clear());

        // Truly empty selection
        Assert.Empty(Selected(ui, doc));

        // Should not throw
        var handled = ui.Invoke(() => window.CanvasInput.Key(Key.Escape, ModifierKeys.None));

        Assert.False(handled); // product: Escape bubbles when nothing is selected (CanvasInput.cs:306-319)
        Assert.Empty(Selected(ui, doc));
    }

    [Fact]
    public void Escape_WithMultiSelection_ClearsAll()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var a = AddLabel(ui, doc, "lbl-esc-a", 10, 10);
        var b = AddLabel(ui, doc, "lbl-esc-b", 50, 0);
        var c = AddLabel(ui, doc, "lbl-esc-c", 100, 100);
        Do(ui, () =>
        {
            Click(window, WindowCenter(ui, window, doc, a));
            Click(window, WindowCenter(ui, window, doc, b), ModifierKeys.Control);
            Click(window, WindowCenter(ui, window, doc, c), ModifierKeys.Control);
        });

        Assert.Equal(new HashSet<string> { a, b, c }, Selected(ui, doc).ToHashSet());

        var handled = ui.Invoke(() => window.CanvasInput.Key(Key.Escape, ModifierKeys.None));

        Assert.True(handled);
        Assert.Empty(Selected(ui, doc));
    }

    // ---- T54 RED: resize snap/ratio, Alt pick-behind with geometry ctx -----------------------------

    [Fact]
    public void Resize_Image_PlainDrag_KeepsRatio_CornerAndEdge()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddImage(ui, doc, "t54-img", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));

        var grip = new Point(bounds.Right, bounds.Bottom);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X + 30, grip.Y + 2), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(grip.X + 30, grip.Y + 2), ModifierKeys.None);
        });
        var (w1, h1) = Size(ui, doc, id);
        Assert.True(w1 > 100, "corner resize did not grow width");
        Assert.Equal(2.0, w1 / h1, 1);

        // East edge handle: other axis follows ratio.
        var b2 = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));
        var east = new Point(b2.Right, (b2.Top + b2.Bottom) / 2);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(east, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(east.X + 20, east.Y), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(east.X + 20, east.Y), ModifierKeys.None);
        });
        var (w2, h2) = Size(ui, doc, id);
        Assert.True(w2 > w1, "edge resize did not grow width");
        Assert.Equal(2.0, w2 / h2, 1);
    }

    [Fact]
    public void Resize_Image_NoSnapWhenRatio_GuidesEmpty()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        AddImage(ui, doc, "t54-ref", 150, 20, 60, 40);
        var mover = AddImage(ui, doc, "t54-mover", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, mover)));
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(mover)!));
        var grip = new Point(bounds.Right, bounds.Bottom);
        var to = new Point(grip.X + 27, grip.Y);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(to, ModifierKeys.None);
        });
        Assert.Empty(Guides(ui, window));
        Do(ui, () => window.CanvasInput.PointerUp(to, ModifierKeys.None));
        var (w, h) = Size(ui, doc, mover);
        Assert.Equal(2.0, w / h, 1);
        Assert.NotEqual(130.0, w, 3);
    }

    [Fact]
    public void Resize_Chart_StillSnaps_AndShiftTurnsSnapOff()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        AddImage(ui, doc, "t54-cref", 150, 20, 60, 40);
        var chart = AddChart(ui, doc, "t54-chart", 20, 170, 100, 50);
        Do(ui, () => Click(window, Inside(doc, chart)));
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(chart)!));
        var grip = new Point(bounds.Right, bounds.Bottom);
        var to = new Point(grip.X + 27, grip.Y);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(to, ModifierKeys.None);
        });
        Assert.Equal(new[] { GuidePrefix + "V.150" }, Guides(ui, window));
        Do(ui, () => window.CanvasInput.PointerUp(to, ModifierKeys.None));
        Assert.Equal(130.0, Size(ui, doc, chart).W, 6);

        // Shift on chart: ratio kept, no snap, no guide.
        Do(ui, () => doc.History.Undo());
        var (w0, h0) = Size(ui, doc, chart);
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(to, ModifierKeys.Shift);
        });
        Assert.Empty(Guides(ui, window));
        Do(ui, () => window.CanvasInput.PointerUp(to, ModifierKeys.Shift));
        var (w1, h1) = Size(ui, doc, chart);
        Assert.Equal(w0 / h0, w1 / h1, 2);
        Assert.NotEqual(130.0, w1, 3);
    }

    [Fact]
    public void Resize_Image_BelowMinimum_NoZeroOrNegative_OneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddImage(ui, doc, "t54-min", 40, 40, 100, 50);
        Do(ui, () => Click(window, Inside(doc, id)));
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));
        var grip = new Point(bounds.Right, bounds.Bottom);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X - 300, grip.Y - 300), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(grip.X - 300, grip.Y - 300), ModifierKeys.None);
        });
        var (w, h) = Size(ui, doc, id);
        Assert.True(w >= 1 && h >= 1, "size collapsed to zero/negative");
        Assert.Equal(2.0, w / h, 0);
        Assert.True(ui.Invoke(() => doc.History.Undo()));
        Assert.Equal((100.0, 50.0), Size(ui, doc, id));
    }

    [Fact]
    public void Resize_ImageSizeZero_NoCommand()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddImage(ui, doc, "t54-zero", 40, 40, 0, 0);
        Do(ui, () => doc.Selection.SelectOnly(id));
        var canUndoBefore = ui.Invoke(() => doc.History.CanUndo);
        var sizeBefore = Size(ui, doc, id);
        var bounds = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));
        var grip = new Point(bounds.Right, bounds.Bottom);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X + 30, grip.Y + 30), ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(grip.X + 30, grip.Y + 30), ModifierKeys.None);
        });
        Assert.Equal(sizeBefore, Size(ui, doc, id));
        Assert.Equal(canUndoBefore, ui.Invoke(() => doc.History.CanUndo));
    }

    [Fact]
    public void AltClick_PicksBehind_WithGeometryCtx_AndCycles()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var below = AddImage(ui, doc, "t54-below", 20, 20, 120, 80);
        var top = AddImage(ui, doc, "t54-top", 20, 20, 120, 80);
        var p = new Point(60, 60);
        var q = new Point(70, 65);

        Do(ui, () => Click(window, p, ModifierKeys.Alt));
        Assert.Equal(new[] { top }, Selected(ui, doc));
        Do(ui, () => Click(window, p, ModifierKeys.Alt));
        Assert.Equal(new[] { below }, Selected(ui, doc));
        Do(ui, () => Click(window, p, ModifierKeys.Alt));
        Assert.Equal(new[] { top }, Selected(ui, doc));

        // Cycle again to below, then a different point resets to the topmost.
        Do(ui, () => Click(window, p, ModifierKeys.Alt));
        Assert.Equal(new[] { below }, Selected(ui, doc));
        Do(ui, () => Click(window, q, ModifierKeys.Alt));
        Assert.Equal(new[] { top }, Selected(ui, doc));

        // Non-Alt click = topmost.
        Do(ui, () => Click(window, p));
        Assert.Equal(new[] { top }, Selected(ui, doc));
    }

    [Fact]
    public void AltClick_SkipsLocked_SingleElementReturnsIt()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var only = AddImage(ui, doc, "t54-only", 20, 20, 120, 80);
        var p = new Point(60, 60);

        Do(ui, () => Click(window, p, ModifierKeys.Alt));
        Assert.Equal(new[] { only }, Selected(ui, doc));
        Do(ui, () => Click(window, p, ModifierKeys.Alt));
        Assert.Equal(new[] { only }, Selected(ui, doc));
    }

    [Fact]
    public void AltClick_DragStartsOnPickedElement()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var below = AddImage(ui, doc, "t54-dbelow", 20, 20, 120, 80);
        AddImage(ui, doc, "t54-dtop", 20, 20, 120, 80);
        var p = new Point(60, 60);
        Do(ui, () => Click(window, p, ModifierKeys.Alt));
        var before = Origin(ui, doc, below);

        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(p, MouseButton.Left, ModifierKeys.Alt);
            window.CanvasInput.PointerMove(new Point(p.X + 20, p.Y), ModifierKeys.Alt);
            window.CanvasInput.PointerUp(new Point(p.X + 20, p.Y), ModifierKeys.Alt);
        });
        Assert.Equal(new[] { below }, Selected(ui, doc));
        Assert.Equal(before.X + 20, Origin(ui, doc, below).X);
    }

    private static string AddChart(UiSession ui, EditorDocument doc, string id, int x, int y, int width, int height)
    {
        return ui.Invoke(() =>
        {
            var el = (OpenChartElement)ElementFactory.Create(doc, "chart")!;
            el.Id = id;
            el.X = x;
            el.Y = y;
            el.Width = width;
            el.Height = height;
            doc.Execute(new AddElementCommand(el));
            return id;
        });
    }

    // ---- T57 RED: resize bar / hand / text kinds (audit B C3, S15 6.5) ---------------------------

    private static string AddKind(UiSession ui, EditorDocument doc, string kind, string id, int x, int y, Action<OpenElement>? init = null)
    {
        return ui.Invoke(() =>
        {
            var el = ElementFactory.Create(doc, kind)!;
            el.Id = id;
            el.X = x;
            el.Y = y;
            if (el is OpenLabelElement { Text: null or "" } lbl) lbl.Text = "Hello World"; // empty text has no measurable box
            init?.Invoke(el);
            doc.Execute(new AddElementCommand(el));
            return id;
        });
    }

    private static OpenFont FontOfEl(OpenElement el) => el switch
    {
        OpenLabelElement l => l.Font,
        OpenDateTimeElement d => d.Font,
        OpenWeatherElement w => w.Font,
        _ => throw new InvalidOperationException(),
    };

    private static void DragHandle(UiSession ui, EditorWindow window, Point grip, double dx, double dy, bool release = true)
    {
        Do(ui, () =>
        {
            window.CanvasInput.PointerDown(grip, MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerMove(new Point(grip.X + dx, grip.Y + dy), ModifierKeys.None);
            if (release) window.CanvasInput.PointerUp(new Point(grip.X + dx, grip.Y + dy), ModifierKeys.None);
        });
    }

    private static (EditorWindow W, EditorDocument D, string Id) SelectedBar(UiSession ui, string dir, int length, int thickness, int radius)
    {
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddKind(ui, doc, "bar", "t57-bar", 40, 40, e =>
        {
            var b = (OpenBarElement)e;
            b.Direction = dir;
            b.Length = length;
            b.Thickness = thickness;
            b.CornerRadius = radius;
        });
        Do(ui, () => Click(window, Inside(doc, id)));
        return (window, doc, id);
    }

    [Theory]
    [InlineData("ltr")]
    [InlineData("rtl")]
    public void Resize_HorizontalBar_SeHandle_GrowsLengthAndThickness_OneUndoStep(string dir)
    {
        using var ui = new UiSession();
        var (window, doc, id) = SelectedBar(ui, dir, 100, 20, 0);
        var b = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));

        DragHandle(ui, window, new Point(b.Right, b.Bottom), 10, 5);

        var bar = ui.Invoke(() => (OpenBarElement)doc.Find(id)!);
        Assert.Equal((110, 25), (bar.Length, bar.Thickness));
        Assert.True(ui.Invoke(() => doc.History.Undo()));
        Assert.Equal((100, 20), (bar.Length, bar.Thickness));
    }

    [Theory]
    [InlineData("ttb")]
    [InlineData("btt")]
    public void Resize_VerticalBar_SeHandle_SwapsWidthAndLength_OneUndoStep(string dir)
    {
        using var ui = new UiSession();
        var (window, doc, id) = SelectedBar(ui, dir, 100, 20, 0);
        var b = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));

        DragHandle(ui, window, new Point(b.Right, b.Bottom), 10, 5);

        var bar = ui.Invoke(() => (OpenBarElement)doc.Find(id)!);
        Assert.Equal((105, 30), (bar.Length, bar.Thickness));
        Assert.True(ui.Invoke(() => doc.History.Undo()));
        Assert.Equal((100, 20), (bar.Length, bar.Thickness));
    }

    [Fact]
    public void Resize_Bar_CornerRadiusReclampedToHalfThickness_SameUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc, id) = SelectedBar(ui, "ltr", 100, 40, 20);
        var b = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));

        DragHandle(ui, window, new Point(b.Right, b.Bottom), 10, -30);

        var bar = ui.Invoke(() => (OpenBarElement)doc.Find(id)!);
        Assert.Equal(10, bar.Thickness);
        Assert.Equal(5, bar.CornerRadius);
        Assert.True(ui.Invoke(() => doc.History.Undo()));
        Assert.Equal((40, 20), (bar.Thickness, bar.CornerRadius));
    }

    [Fact]
    public void Resize_Bar_WestHandle_MovesOriginAndGrowsLength()
    {
        using var ui = new UiSession();
        var (window, doc, id) = SelectedBar(ui, "ltr", 100, 20, 0);
        var b = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));

        DragHandle(ui, window, new Point(b.Left, (b.Top + b.Bottom) / 2), -10, 0);

        var bar = ui.Invoke(() => (OpenBarElement)doc.Find(id)!);
        Assert.Equal(110, bar.Length);
        Assert.Equal(20, bar.Thickness);
        Assert.Equal(30, bar.X);
    }

    [Fact]
    public void Resize_Bar_LiveDuringMove_EscRestores()
    {
        using var ui = new UiSession();
        var (window, doc, id) = SelectedBar(ui, "ltr", 100, 20, 0);
        var b = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));
        var grip = new Point(b.Right, b.Bottom);

        DragHandle(ui, window, grip, 10, 5, release: false);
        var bar = ui.Invoke(() => (OpenBarElement)doc.Find(id)!);
        Assert.Equal((110, 25), (bar.Length, bar.Thickness));
        Do(ui, () => window.CanvasInput.PointerMove(new Point(grip.X + 20, grip.Y + 6), ModifierKeys.None));
        Assert.Equal((120, 26), (bar.Length, bar.Thickness));

        Assert.True(ui.Invoke(() => window.CanvasInput.Key(Key.Escape, ModifierKeys.None)));
        Do(ui, () => window.CanvasInput.PointerUp(new Point(grip.X + 20, grip.Y + 6), ModifierKeys.None));
        Assert.Equal((100, 20), (bar.Length, bar.Thickness));
    }

    [Fact]
    public void Resize_Hand_NoCommand_NoCrash()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddKind(ui, doc, "hand", "t57-hand", 100, 100);
        Do(ui, () => Click(window, Inside(doc, id)));
        var b = ui.Invoke(() => ElementGeometry.Bounds(doc.Find(id)!));
        Assert.True(b.Right > b.Left && b.Bottom > b.Top, "hand has no bounds to grip");
        var hand = ui.Invoke(() => (OpenHandElement)doc.Find(id)!);
        var before = (hand.X, hand.Y, hand.PivotX, hand.PivotY);

        DragHandle(ui, window, new Point(b.Right, b.Bottom), 10, 5);

        Assert.Equal(before, (hand.X, hand.Y, hand.PivotX, hand.PivotY));
        Assert.True(ui.Invoke(() => doc.History.Undo())); // only the Add step remains
        Assert.Null(ui.Invoke(() => doc.Find(id)));
    }

    [Theory]
    [InlineData("label")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void Resize_Text_SouthHandle_DrivesFontSizeByHeight_WidthUntouched_OneUndoStep(string kind)
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddKind(ui, doc, kind, "t57-text", 40, 40, e => FontOfEl(e).Size = 20);
        Do(ui, () => Click(window, Inside(doc, id)));
        var b = WindowBounds(ui, window, doc, id);
        var font = ui.Invoke(() => FontOfEl(doc.Find(id)!));
        int w0 = ui.Invoke(() => (int)ElementGeometry.BoxSize(doc.Find(id)!).W);

        DragHandle(ui, window, new Point((b.Left + b.Right) / 2, b.Bottom), 0, 12);

        Assert.True(font.Size > 20, $"font size did not grow: {font.Size}");
        Assert.True(ui.Invoke(() => doc.History.Undo()));
        Assert.Equal(20, font.Size);
        Assert.Equal(w0, ui.Invoke(() => (int)ElementGeometry.BoxSize(doc.Find(id)!).W));
    }

    [Fact]
    public void Resize_Text_EastHandle_StillSetsWidth_FontUnchanged()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddKind(ui, doc, "label", "t57-lblw", 40, 40, e => FontOfEl(e).Size = 20);
        Do(ui, () => Click(window, Inside(doc, id)));
        var b = WindowBounds(ui, window, doc, id);

        DragHandle(ui, window, new Point(b.Right, (b.Top + b.Bottom) / 2), 30, 0);

        var label = ui.Invoke(() => (OpenLabelElement)doc.Find(id)!);
        Assert.Equal(20, label.Font.Size);
        Assert.True(label.Width > 0, "east drag did not set Width");
    }

    [Fact]
    public void Resize_Text_DragToZeroHeight_ClampsFontToFour()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddKind(ui, doc, "label", "t57-min", 40, 100, e => FontOfEl(e).Size = 20);
        Do(ui, () => Click(window, Inside(doc, id)));
        var b = WindowBounds(ui, window, doc, id);

        DragHandle(ui, window, new Point((b.Left + b.Right) / 2, b.Bottom), 0, -500);

        var label = ui.Invoke(() => (OpenLabelElement)doc.Find(id)!);
        Assert.Equal(4, label.Font.Size);
    }

    [Fact]
    public void Resize_Text_LiveDuringMove_ReplacesPreview_EscRestores()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddKind(ui, doc, "label", "t57-live", 40, 40, e => FontOfEl(e).Size = 20);
        Do(ui, () => Click(window, Inside(doc, id)));
        var b = WindowBounds(ui, window, doc, id);
        var grip = new Point((b.Left + b.Right) / 2, b.Bottom);
        var font = ui.Invoke(() => ((OpenLabelElement)doc.Find(id)!).Font);

        DragHandle(ui, window, grip, 0, 10, release: false);
        int s1 = font.Size;
        Assert.True(s1 > 20, "no live font change on first move");
        Do(ui, () => window.CanvasInput.PointerMove(new Point(grip.X, grip.Y + 20), ModifierKeys.None));
        Assert.True(font.Size > s1, "second move did not replace the preview with a larger fit");

        Assert.True(ui.Invoke(() => window.CanvasInput.Key(Key.Escape, ModifierKeys.None)));
        Do(ui, () => window.CanvasInput.PointerUp(new Point(grip.X, grip.Y + 20), ModifierKeys.None));
        Assert.Equal(20, font.Size);
    }

    // T57 iter2 RED: corner handle on text kinds = horizontal part -> Width (label only) + vertical part -> font fit, ONE undo.
    [Theory]
    [InlineData("label")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void Resize_Text_SeCorner_WidthByDx_FontFitsHeight_OneUndoRestoresBoth(string kind)
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SetZoom(ui, window, 100);
        var id = AddKind(ui, doc, kind, "t57-se", 40, 40, e => FontOfEl(e).Size = 20);
        Do(ui, () => Click(window, Inside(doc, id)));
        var b = WindowBounds(ui, window, doc, id);
        var font = ui.Invoke(() => FontOfEl(doc.Find(id)!));
        int w0 = ui.Invoke(() => WidthOf(doc.Find(id)!));
        double h0 = b.Bottom - b.Top, boxW0 = b.Right - b.Left;

        DragHandle(ui, window, new Point(b.Right, b.Bottom), 30, 12);

        var a = WindowBounds(ui, window, doc, id);
        Assert.True(font.Size > 20, $"font size did not grow: {font.Size}");
        Assert.True(Math.Abs((a.Bottom - a.Top) - (h0 + 12)) <= 2.0, $"measured height {a.Bottom - a.Top} not near {h0 + 12}");
        int w1 = ui.Invoke(() => WidthOf(doc.Find(id)!));
        if (kind == "label")
            Assert.True(Math.Abs(w1 - (Math.Round(boxW0) + 30)) <= 1.0, $"label Width {w1} expected about {Math.Round(boxW0) + 30}");
        else
            Assert.Equal(w0, w1);

        Assert.True(ui.Invoke(() => doc.History.Undo()));
        Assert.Equal(20, font.Size);
        Assert.Equal(w0, ui.Invoke(() => WidthOf(doc.Find(id)!)));
    }

    private static int WidthOf(OpenElement e) => e switch
    {
        OpenLabelElement l => l.Width,
        OpenDateTimeElement d => d.Width,
        OpenWeatherElement w => w.Width,
        _ => throw new InvalidOperationException(),
    };

    // ---- helpers ----------------------------------------------------------------------------------

    // Runs a void action on the UI thread (UiSession.Invoke has only the Func<T> overload).
    private static void Do(UiSession ui, Action work) => ui.Invoke(() => { work(); return true; });

    private static void Click(EditorWindow window, Point p, ModifierKeys mods = ModifierKeys.None)
    {
        window.CanvasInput.PointerDown(p, MouseButton.Left, mods);
        window.CanvasInput.PointerUp(p, mods);
    }

    private static Point WindowCenter(UiSession ui, EditorWindow window, EditorDocument doc, string id)
    {
        var b = WindowBounds(ui, window, doc, id);
        return new Point((b.Left + b.Right) / 2, (b.Top + b.Bottom) / 2);
    }

    // A point inside the element (top-left + 12 px, clear of the 4 px handle slop), in canvas pixels.
    // Bounds as the window measures them (the window's own GeometryContext, same as CanvasInput: rasterizer and render data).
    private static (double Left, double Top, double Right, double Bottom) WindowBounds(UiSession ui, EditorWindow window, EditorDocument doc, string id) =>
        ui.Invoke(() =>
        {
            var ctx = (OpenTurzx.Core.Render.RenderGeometryContext)typeof(EditorWindow)
                .GetMethod("GeometryContext", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, null)!;
            return ElementGeometry.Bounds(doc.Find(id)!, ctx);
        });

    private static Point Inside(EditorDocument doc, string id)
    {
        var (x, y) = ElementGeometry.Origin(doc.Find(id)!);
        return new Point(x + 12, y + 12);
    }

    private static (double X, double Y) Origin(UiSession ui, EditorDocument doc, string id) =>
        ui.Invoke(() => ElementGeometry.Origin(doc.Find(id)!));

    private static (double W, double H) Size(UiSession ui, EditorDocument doc, string id) =>
        ui.Invoke(() => ElementGeometry.BoxSize(doc.Find(id)!));

    private static IReadOnlyList<string> Selected(UiSession ui, EditorDocument doc) =>
        ui.Invoke(() => (IReadOnlyList<string>)doc.Selection.Ids.ToList());

    // An image element with explicit size and a registered asset (label size is text-measured, so it is not a resize subject).
    private static string AddImage(UiSession ui, EditorDocument doc, string id, int x, int y, int width, int height)
    {
        return ui.Invoke(() =>
        {
            doc.Model.Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["bg.png"] = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=") };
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

    private static string AddLabel(UiSession ui, EditorDocument doc, string id, int x, int y)
    {
        return ui.Invoke(() =>
        {
            var el = ElementFactory.Create(doc, "label")!;
            el.Id = id;
            el.X = x;
            el.Y = y;
            doc.Execute(new AddElementCommand(el));
            return id;
        });
    }

    private static (EditorWindow Window, EditorDocument Document) OpenStudioWindow(UiSession ui)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenTheme("Alpha");
            return true;
        });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var document = ui.Invoke(() => window.Document);
        Assert.NotNull(document);
        return (window, document!);
    }

    private static EditorDocument NewDocument(int width = 320, int height = 240) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new FixedClock());

    private static IEnumerable<string> CollectIds(DependencyObject root) =>
        CollectElements(root).Select(AutomationProperties.GetAutomationId).Where(s => !string.IsNullOrEmpty(s))!;

    private static IEnumerable<FrameworkElement> CollectElements(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is FrameworkElement fe) yield return fe;
            foreach (var nested in CollectElements(child)) yield return nested;
        }
    }

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    }
}
