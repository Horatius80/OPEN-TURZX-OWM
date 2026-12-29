// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// U01-U04 (sec 2.7, sec 7). Asset-import part of U04 is deferred to E2 (no authorized asset command in E1a). RED in E1a.
public sealed class UndoRedoTests
{
    private sealed class Counter
    {
        public int Value { get; set; }
    }

    private sealed class CounterCommand(Counter counter, long bytes) : IEditorCommand
    {
        public string? MergeKey => null;
        public long EstimatedBytes => bytes;
        public bool CanExecute(EditorDocument document) => true;
        public void Do(EditorDocument document) => counter.Value++;
        public void Undo(EditorDocument document) => counter.Value--;
    }

    [Fact]
    public void U01_SevenOperations_SevenUndosByteEqualEmpty_SevenRedosByteEqualFinal()
    {
        var clock = new FakeClock();
        var doc = EditorTestKit.NewDoc(clock);
        byte[] emptyState = EditorTestKit.SaveBytes(doc);

        doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("e1")));
        clock.Advance(TimeSpan.FromSeconds(2));
        doc.Execute(new SetPropertyCommand("e1", "x", 30));                 // move
        clock.Advance(TimeSpan.FromSeconds(2));
        doc.Execute(new SetPropertyCommand("e1", "font.color", "#FF00FF00")); // colour edit
        clock.Advance(TimeSpan.FromSeconds(2));
        doc.Execute(new DuplicateElementCommand("e1", " (copy)"));           // duplicate
        Assert.Equal(2, EditorTestKit.Count(doc));
        string copyId = doc.Elements[1].Id;
        clock.Advance(TimeSpan.FromSeconds(2));
        doc.Execute(new ReorderToFrontCommand("e1"));                        // reorder
        clock.Advance(TimeSpan.FromSeconds(2));
        doc.Execute(new SetPropertyCommand("e1", "y", 0));                   // align to canvas top (E14 stand-in)
        clock.Advance(TimeSpan.FromSeconds(2));
        doc.Execute(new DeleteElementCommand(copyId));                       // delete

        Assert.Equal(7, doc.History.UndoDepth);
        byte[] finalState = EditorTestKit.SaveBytes(doc);

        for (int i = 0; i < 7; i++)
        {
            Assert.True(doc.History.Undo());
        }
        Assert.Equal(emptyState, EditorTestKit.SaveBytes(doc));

        for (int i = 0; i < 7; i++)
        {
            Assert.True(doc.History.Redo());
        }
        Assert.Equal(finalState, EditorTestKit.SaveBytes(doc));
    }

    [Fact]
    public void U02_NewCommandAfterThreeUndos_ClearsRedo()
    {
        var clock = new FakeClock();
        var doc = EditorTestKit.NewDoc(clock, "e1");
        Assert.Equal(1, EditorTestKit.Count(doc));

        bool[] values = { false, true, false, true, false };
        foreach (bool v in values)
        {
            doc.Execute(new SetVisibleCommand("e1", v));
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.Equal(5, doc.History.UndoDepth);

        Assert.True(doc.History.Undo());
        Assert.True(doc.History.Undo());
        Assert.True(doc.History.Undo());
        Assert.Equal(2, doc.History.UndoDepth);
        Assert.Equal(3, doc.History.RedoDepth);

        doc.Execute(new SetVisibleCommand("e1", false));

        Assert.Equal(3, doc.History.UndoDepth);
        Assert.Equal(0, doc.History.RedoDepth);
        Assert.False(doc.History.CanRedo);
        Assert.False(doc.History.Redo());
        Assert.False(doc.Model.Elements[0].Visible);
    }

    [Fact]
    public void U03_5000SmallCommands_AllUndoable_NoCap()
    {
        var counter = new Counter();
        var doc = EditorTestKit.NewDoc(new FakeClock());

        for (int i = 0; i < 5000; i++)
        {
            doc.Execute(new CounterCommand(counter, 64));
        }
        Assert.Equal(5000, doc.History.UndoDepth);
        Assert.Equal(5000, counter.Value);

        for (int i = 0; i < 5000; i++)
        {
            Assert.True(doc.History.Undo());
        }
        Assert.Equal(0, counter.Value);
        Assert.Null(doc.History.StatusNote);
    }

    [Fact]
    public void U03_SmallMemoryLimit_DropsOldestAndShowsNote()
    {
        var counter = new Counter();
        var doc = new EditorDocument(EditorTestKit.LoadTheme(), new FakeClock(), undoMemoryLimitBytes: 1000);

        for (int i = 0; i < 10; i++)
        {
            doc.Execute(new CounterCommand(counter, 300));
        }
        Assert.Equal(10, counter.Value);
        Assert.InRange(doc.History.UndoDepth, 1, 3);
        Assert.False(string.IsNullOrEmpty(doc.History.StatusNote));

        int kept = doc.History.UndoDepth;
        for (int i = 0; i < kept; i++)
        {
            Assert.True(doc.History.Undo());
        }
        Assert.Equal(10 - kept, counter.Value);
    }

    [Fact]
    public void U04_UndoRestoresSelectionStoredWithCommand()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2");
        Assert.Equal(2, EditorTestKit.Count(doc));

        doc.Selection.SelectOnly("id2");
        Assert.Equal(new[] { "id2" }, doc.Selection.Ids);

        doc.Execute(new SetVisibleCommand("id2", false));
        doc.Selection.SetIds(new[] { "id1" });
        Assert.Equal(new[] { "id1" }, doc.Selection.Ids);

        Assert.True(doc.History.Undo());

        Assert.Equal(new[] { "id2" }, doc.Selection.Ids);
        Assert.True(doc.Model.Elements[1].Visible);
    }

    // S15 P7b RED: Discard() undoes the top entry and drops it without a redo entry.
    [Fact]
    public void U05_Discard_UndoesTopAndLeavesNoRedo()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1");
        var counter = new Counter();
        doc.Execute(new CounterCommand(counter, 10));
        doc.Execute(new CounterCommand(counter, 10));
        Assert.Equal(2, counter.Value);
        Assert.Equal(2, doc.History.UndoDepth);
        int redoBefore = doc.History.RedoDepth;

        doc.History.Discard();

        Assert.Equal(1, counter.Value);
        Assert.Equal(1, doc.History.UndoDepth);
        Assert.False(doc.History.CanRedo, "Discard must not leave a redo entry.");
        Assert.Equal(redoBefore, doc.History.RedoDepth);
        Assert.False(doc.History.Redo());
    }
}
