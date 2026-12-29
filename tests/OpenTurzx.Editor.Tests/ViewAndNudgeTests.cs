// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A27 (E33, E34, E35): zoom 200 %, fit and 100 % mapping, arrow nudge 1 / 10 px with burst = one command,
// device resolution list sets canvas (one undoable command).
public sealed class ViewAndNudgeTests
{
    [Fact]
    public void A27_Zoom200_FourScreenPxIsTwoLogicalPx()
    {
        var view = new ViewTransform();
        view.SetZoomPercent(200);

        Assert.Equal(2.0, view.Zoom);
        Assert.Equal(2.0, view.ToLogical(4));
        Assert.Equal(4.0, view.ToScreen(2));
    }

    [Fact]
    public void A27_FitToViewport_ScalesCanvasToFit()
    {
        var view = new ViewTransform();
        view.FitToViewport(960, 320, 480, 320);

        Assert.Equal(0.5, view.Zoom);
    }

    [Fact]
    public void A27_ActualSize_ResetsToOneHundredPercent()
    {
        var view = new ViewTransform();
        view.FitToViewport(960, 320, 480, 320);
        Assert.Equal(0.5, view.Zoom);

        view.ActualSize();

        Assert.Equal(1.0, view.Zoom);
    }

    // Canvas 400x300; image n at (100,100) selected.
    private static (EditorDocument Doc, FakeClock Clock) Selected()
    {
        var clock = new FakeClock();
        var doc = GeometryKit.Doc(clock, 400, 300, GeometryKit.Image("n", 100, 100, 20, 10));
        doc.Selection.SelectOnly("n");
        return (doc, clock);
    }

    [Fact]
    public void A27_ArrowNudge_MovesOneLogicalPixel()
    {
        var (doc, _) = Selected();
        var nudge = new NudgeController(doc);

        Assert.True(nudge.Nudge(1, 0, shift: false));

        Assert.Equal((101, 100), GeometryKit.At(doc, "n"));
    }

    [Fact]
    public void A27_ShiftArrowNudge_MovesTenLogicalPixels()
    {
        var (doc, _) = Selected();
        var nudge = new NudgeController(doc);

        Assert.True(nudge.Nudge(0, 1, shift: true));

        Assert.Equal((100, 110), GeometryKit.At(doc, "n"));
    }

    [Fact]
    public void A27_NudgeBurst_IsOneUndoStep()
    {
        var (doc, _) = Selected();
        var nudge = new NudgeController(doc);

        for (int i = 0; i < 5; i++)
        {
            Assert.True(nudge.Nudge(1, 0, shift: false));
        }

        Assert.Equal((105, 100), GeometryKit.At(doc, "n"));
        Assert.Equal(1, doc.History.UndoDepth);
        Assert.True(doc.History.Undo());
        Assert.Equal((100, 100), GeometryKit.At(doc, "n"));
    }

    [Fact]
    public void A27_NudgeAfterPause_StartsNewUndoStep()
    {
        var (doc, clock) = Selected();
        var nudge = new NudgeController(doc);
        Assert.True(nudge.Nudge(1, 0, shift: false));

        clock.Advance(TimeSpan.FromMilliseconds(1100));
        Assert.True(nudge.Nudge(1, 0, shift: false));

        Assert.Equal(2, doc.History.UndoDepth);
    }

    [Fact]
    public void A27_DeviceResolutionList_HasKnownSizesInOrder()
    {
        Assert.Equal(new[] { (960, 320), (1920, 480), (480, 1920) }, DeviceResolutions.Known.ToArray());
    }

    [Fact]
    public void A27_DeviceResolution_SetsCanvasAsOneUndoableCommand()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300, GeometryKit.Image("n", 10, 10, 20, 10));
        var cmd = DeviceResolutions.CanvasCommand(1);
        Assert.NotNull(cmd);

        doc.Execute(cmd!);

        Assert.Equal((1920, 480), (doc.Model.Canvas.Width, doc.Model.Canvas.Height));
        Assert.True(doc.History.Undo());
        Assert.Equal((400, 300), (doc.Model.Canvas.Width, doc.Model.Canvas.Height));
    }
}
