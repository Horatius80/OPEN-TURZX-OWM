// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T49a RED: SortByTypeCommand orders by band (video 0; bar/ring/image 1; chart 2; others 3), stable inside a band.
public sealed class SortByTypeTests
{
    private static IEditorCommand NewCommand()
    {
        var type = typeof(EditorDocument).Assembly.GetType("OpenTurzx.Editor.SortByTypeCommand");
        Assert.True(type is not null, "OpenTurzx.Editor.SortByTypeCommand missing");
        return (IEditorCommand)Activator.CreateInstance(type!)!;
    }

    private static EditorDocument Doc(params string[] json) => EditorTestKit.NewDocFrom(new FakeClock(), json);

    [Fact]
    public void Sort_MovesBarsBeforeLabels_StableInsideBands()
    {
        var doc = Doc(EditorTestKit.Label("l1"), EditorTestKit.Bar("b1", 0, 0), EditorTestKit.Label("l2"), EditorTestKit.Bar("b2", 0, 8));
        Assert.Equal(4, EditorTestKit.Count(doc));
        var cmd = NewCommand();
        Assert.True(cmd.CanExecute(doc));

        doc.Execute(cmd);

        Assert.Equal(new[] { "b1", "b2", "l1", "l2" }, EditorTestKit.Ids(doc));
        Assert.Equal(1, doc.History.UndoDepth);
    }

    [Fact]
    public void Sort_UndoRestoresExactOrder_RedoReapplies()
    {
        var doc = Doc(EditorTestKit.Label("l1"), EditorTestKit.Bar("b1", 0, 0), EditorTestKit.Label("l2"));
        Assert.Equal(3, EditorTestKit.Count(doc));
        doc.Execute(NewCommand());
        Assert.Equal(new[] { "b1", "l1", "l2" }, EditorTestKit.Ids(doc));

        Assert.True(doc.History.Undo());
        Assert.Equal(new[] { "l1", "b1", "l2" }, EditorTestKit.Ids(doc));
        Assert.True(doc.History.Redo());
        Assert.Equal(new[] { "b1", "l1", "l2" }, EditorTestKit.Ids(doc));
    }

    [Fact]
    public void Sort_AlreadySorted_CannotExecute_NoUndoStep()
    {
        var doc = Doc(EditorTestKit.Bar("b1", 0, 0), EditorTestKit.Label("l1"), EditorTestKit.Label("l2"));
        Assert.Equal(3, EditorTestKit.Count(doc));
        var cmd = NewCommand();
        Assert.False(cmd.CanExecute(doc));

        doc.Execute(cmd);

        Assert.Equal(0, doc.History.UndoDepth);
        Assert.Equal(new[] { "b1", "l1", "l2" }, EditorTestKit.Ids(doc));
    }

    [Fact]
    public void Sort_ZeroOrOneElement_CannotExecute_NoUndoStep()
    {
        var empty = Doc();
        var single = Doc(EditorTestKit.Label("l1"));
        Assert.False(NewCommand().CanExecute(empty));
        Assert.False(NewCommand().CanExecute(single));
        single.Execute(NewCommand());
        Assert.Equal(0, single.History.UndoDepth);
        Assert.Equal(1, EditorTestKit.Count(single));
    }

    [Fact]
    public void Sort_KeepsSelection()
    {
        var doc = Doc(EditorTestKit.Label("l1"), EditorTestKit.Bar("b1", 0, 0));
        Assert.Equal(2, EditorTestKit.Count(doc));
        doc.Selection.SelectOnly("l1");
        doc.Execute(NewCommand());
        Assert.Equal(new[] { "l1" }, doc.Selection.Ids.ToArray());
        Assert.Equal(new[] { "b1", "l1" }, EditorTestKit.Ids(doc));
    }

}
