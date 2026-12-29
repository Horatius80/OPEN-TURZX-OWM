// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T728: multi-selection reorder skips the layers already at the limit and still moves the others.
// Composites are built the way the view model builds them (one command per selected id, no merge key).
public sealed class ReorderMultiSelectTests
{
    private static readonly string[] Start = ["id1", "id2", "id3", "id4"];

    private static EditorDocument Doc() => EditorTestKit.NewDoc(new FakeClock(), Start);

    private static CompositeCommand Multi(Func<string, IEditorCommand> make, params string[] ids) =>
        new(ids.Select(make).ToList(), null);

    private static void AssertMovesAsOneUndoStep(CompositeCommand command, params string[] expected)
    {
        var doc = Doc();
        Assert.True(command.CanExecute(doc));

        doc.Execute(command);
        Assert.Equal(expected, EditorTestKit.Ids(doc));

        Assert.True(doc.History.Undo());
        Assert.Equal(Start, EditorTestKit.Ids(doc));
        Assert.False(doc.History.Undo());
    }

    [Fact]
    public void BringToFront_FirstSelectedAlreadyAtFront_MovesTheOther() =>
        AssertMovesAsOneUndoStep(Multi(id => new ReorderToFrontCommand(id), "id4", "id1"), "id2", "id3", "id4", "id1");

    [Fact]
    public void SendToBack_FirstSelectedAlreadyAtBack_MovesTheOther() =>
        AssertMovesAsOneUndoStep(Multi(id => new ReorderToBackCommand(id), "id1", "id3"), "id3", "id1", "id2", "id4");

    [Fact]
    public void BringForward_OneAtFront_MovesTheOther() =>
        AssertMovesAsOneUndoStep(Multi(id => new BringForwardCommand(id), "id4", "id1"), "id2", "id1", "id3", "id4");

    [Fact]
    public void SendBackward_OneAtBack_MovesTheOther() =>
        AssertMovesAsOneUndoStep(Multi(id => new SendBackwardCommand(id), "id1", "id3"), "id1", "id3", "id2", "id4");

    [Fact]
    public void BringForward_ThreeSelectedMiddleOneAtFront_MovesOuterTwo() =>
        AssertMovesAsOneUndoStep(Multi(id => new BringForwardCommand(id), "id1", "id4", "id3"), "id2", "id1", "id4", "id3");

    [Fact]
    public void AllSelectedAtLimit_IsDisabledWithoutUndoEntry()
    {
        var doc = Doc();
        var command = new CompositeCommand(
            [new ReorderToFrontCommand("id4"), new BringForwardCommand("id4")], null);

        Assert.False(command.CanExecute(doc));
        doc.Execute(command);

        Assert.Equal(Start, EditorTestKit.Ids(doc));
        Assert.False(doc.History.Undo());
    }

    [Fact]
    public void CompositeWithOtherCommands_StaysAllOrNothing()
    {
        var doc = Doc();
        var command = new CompositeCommand(
            [new ReorderToFrontCommand("id4"), new PasteElementsCommand([EditorTestKit.LabelElement("id9")])], null);

        Assert.False(command.CanExecute(doc));
        doc.Execute(command);

        Assert.Equal(Start, EditorTestKit.Ids(doc));
        Assert.False(doc.History.Undo());
    }
}
