// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A03 (E03, E04) drag threshold, Esc cancel, one command on release; A27 zoom mapping in drag; A18 locked skip.
public sealed class DragTests
{
    // Canvas 400x300; element d at (30,30) 50x20. Screen == logical at zoom 1.
    private static EditorDocument Doc(FakeClock clock) =>
        GeometryKit.Doc(clock, 400, 300, GeometryKit.Image("d", 30, 30, 50, 20));

    [Fact]
    public void A03_Drag2Px_NoChangeNoCommand()
    {
        var doc = Doc(new FakeClock());
        var drag = new DragController(doc, new ViewTransform());
        Assert.True(drag.Begin("d", 40, 40));

        drag.Move(42, 40);

        Assert.False(drag.Release());
        Assert.Equal((30, 30), GeometryKit.At(doc, "d"));
        Assert.False(doc.History.CanUndo);
    }

    [Fact]
    public void A03_Drag3Px_MovesByDeltaWithOneCommand()
    {
        var doc = Doc(new FakeClock());
        var drag = new DragController(doc, new ViewTransform());
        Assert.True(drag.Begin("d", 40, 40));

        drag.Move(43, 40);

        Assert.True(drag.Release());
        Assert.Equal((33, 30), GeometryKit.At(doc, "d"));
        Assert.Equal(1, doc.History.UndoDepth);
    }

    [Fact]
    public void A03_EscMidDrag_LeavesPositionAndAddsNoCommand()
    {
        var doc = Doc(new FakeClock());
        var drag = new DragController(doc, new ViewTransform());
        Assert.True(drag.Begin("d", 40, 40));
        drag.Move(60, 40);
        Assert.True(drag.IsActive);

        drag.Cancel();

        Assert.False(drag.IsActive);
        Assert.False(drag.Release());
        Assert.Equal((30, 30), GeometryKit.At(doc, "d"));
        Assert.False(doc.History.CanUndo);
    }

    [Fact]
    public void A03_LeaveCanvasThenRelease_MovedWithExactlyOneCommand()
    {
        var doc = Doc(new FakeClock());
        var drag = new DragController(doc, new ViewTransform());
        Assert.True(drag.Begin("d", 40, 110));

        drag.Move(1010, 110); // pointer leaves the 400 px canvas
        drag.Move(60, 110);   // comes back; net delta +20

        Assert.True(drag.Release());
        Assert.Equal((50, 30), GeometryKit.At(doc, "d"));
        Assert.Equal(1, doc.History.UndoDepth);
    }

    [Fact]
    public void A27_Zoom200_FourScreenPxMovesTwoLogicalPx()
    {
        var doc = Doc(new FakeClock());
        var view = new ViewTransform();
        view.SetZoomPercent(200);
        Assert.Equal(2.0, view.Zoom);
        var drag = new DragController(doc, view);
        Assert.True(drag.Begin("d", 40, 40));

        drag.Move(44, 40);

        Assert.True(drag.Release());
        Assert.Equal((32, 30), GeometryKit.At(doc, "d"));
    }

    [Fact]
    public void A03_Zoom200_SubPixelRemaindersAccumulateWithinOneDrag()
    {
        var doc = Doc(new FakeClock());
        var view = new ViewTransform();
        view.SetZoomPercent(200);
        Assert.Equal(2.0, view.Zoom);
        var drag = new DragController(doc, view);
        Assert.True(drag.Begin("d", 40, 40));

        // Four 1 screen px steps = 4 x 0.5 logical px; per-step rounding would lose every step.
        drag.Move(41, 40);
        drag.Move(42, 40);
        drag.Move(43, 40);
        drag.Move(44, 40);

        Assert.True(drag.Release());
        Assert.Equal((32, 30), GeometryKit.At(doc, "d"));
    }

}
