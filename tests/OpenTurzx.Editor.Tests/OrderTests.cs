// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A04 (E05) Up/Down neighbour swap; A05 (E06, E07) Ctrl+]/[ and Ctrl+Shift+]/[ order, ids stable.
// Render z-order check and list drag are deferred (see report). RED in E1a.
public sealed class OrderTests
{
    [Fact]
    public void A04_Up_SwapsWithPreviousNeighbour()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3");
        Assert.Equal(3, EditorTestKit.Count(doc));

        doc.Execute(new ReorderUpCommand("id2"));

        Assert.Equal(new[] { "id2", "id1", "id3" }, EditorTestKit.Ids(doc));
    }

    [Fact]
    public void A04_Down_SwapsWithNextNeighbour()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3");
        Assert.Equal(3, EditorTestKit.Count(doc));

        doc.Execute(new ReorderDownCommand("id2"));

        Assert.Equal(new[] { "id1", "id3", "id2" }, EditorTestKit.Ids(doc));
    }

    [Fact]
    public void A04_UpOnFirstItem_IsDisabledAndOrderUnchanged()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3");
        Assert.Equal(3, EditorTestKit.Count(doc));

        Assert.False(new ReorderUpCommand("id1").CanExecute(doc));
        Assert.Equal(new[] { "id1", "id2", "id3" }, EditorTestKit.Ids(doc));
    }

    [Fact]
    public void A05_CtrlBracketRight_BringForward_OneStepTowardFront()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3");
        Assert.Equal(3, EditorTestKit.Count(doc));

        doc.Execute(new BringForwardCommand("id1"));

        Assert.Equal(new[] { "id2", "id1", "id3" }, EditorTestKit.Ids(doc));
        Assert.Equal(new[] { "id1", "id2", "id3" }, EditorTestKit.Ids(doc).OrderBy(x => x));
    }

    [Fact]
    public void A05_CtrlBracketLeft_SendBackward_OneStepTowardBack()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3");
        Assert.Equal(3, EditorTestKit.Count(doc));

        doc.Execute(new SendBackwardCommand("id3"));

        Assert.Equal(new[] { "id1", "id3", "id2" }, EditorTestKit.Ids(doc));
        Assert.Equal(new[] { "id1", "id2", "id3" }, EditorTestKit.Ids(doc).OrderBy(x => x));
    }

    [Fact]
    public void A05_CtrlShiftBracketRight_ToFront_MovesToLastIndex()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3");
        Assert.Equal(3, EditorTestKit.Count(doc));

        doc.Execute(new ReorderToFrontCommand("id1"));

        Assert.Equal(new[] { "id2", "id3", "id1" }, EditorTestKit.Ids(doc));
        Assert.Equal(new[] { "id1", "id2", "id3" }, EditorTestKit.Ids(doc).OrderBy(x => x));
    }

    [Fact]
    public void A05_CtrlShiftBracketLeft_ToBack_MovesToFirstIndex()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3");
        Assert.Equal(3, EditorTestKit.Count(doc));

        doc.Execute(new ReorderToBackCommand("id3"));

        Assert.Equal(new[] { "id3", "id1", "id2" }, EditorTestKit.Ids(doc));
        Assert.Equal(new[] { "id1", "id2", "id3" }, EditorTestKit.Ids(doc).OrderBy(x => x));
    }
}
