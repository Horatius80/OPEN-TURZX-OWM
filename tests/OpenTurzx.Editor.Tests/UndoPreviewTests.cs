// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T1588: preview session (colour popup spec points 6 and 7).
public sealed class UndoPreviewTests
{
    private sealed class Counter
    {
        public int Value { get; set; }
    }

    private sealed class CounterCommand(Counter counter, string? mergeKey = null, long bytes = 1) : IEditorCommand
    {
        public string? MergeKey => mergeKey;
        public long EstimatedBytes => bytes;
        public bool CanExecute(EditorDocument document) => true;
        public void Do(EditorDocument document) => counter.Value++;
        public void Undo(EditorDocument document) => counter.Value--;
    }

    private readonly FakeClock _clock = new();
    private readonly Counter _counter = new();

    private void Run(EditorDocument doc, string? key = null, long bytes = 1)
    {
        doc.Execute(new CounterCommand(_counter, key, bytes));
        _clock.Advance(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void DifferentKeysAndClockGaps_AreOneStep()
    {
        var doc = EditorTestKit.NewDoc(_clock);
        Run(doc, "a");

        doc.History.BeginPreview();
        Assert.True(doc.History.IsPreviewing);
        Run(doc, "a");
        Run(doc, "b");
        Run(doc);
        doc.History.CommitPreview();

        Assert.False(doc.History.IsPreviewing);
        Assert.Equal(2, doc.History.UndoDepth);
        Assert.True(doc.History.Undo());
        Assert.Equal(1, _counter.Value);
        Assert.True(doc.History.Redo());
        Assert.Equal(4, _counter.Value);
    }

    [Fact]
    public void Cancel_RestoresValueDepthsRedoAndSavedPoint()
    {
        var doc = EditorTestKit.NewDoc(_clock);
        Run(doc);
        doc.History.MarkSaved();
        Run(doc);
        Assert.True(doc.History.Undo());

        doc.History.BeginPreview();
        doc.History.BeginPreview();
        Run(doc, "a");
        Run(doc, "b");
        doc.History.CancelPreview();

        Assert.False(doc.History.IsPreviewing);
        Assert.Equal(1, _counter.Value);
        Assert.Equal(1, doc.History.UndoDepth);
        Assert.Equal(1, doc.History.RedoDepth);
        Assert.True(doc.History.CanRedo);
        Assert.True(doc.History.IsAtSavedPoint);
        Assert.True(doc.History.Redo());
        Assert.Equal(2, _counter.Value);
    }

    [Fact]
    public void Cancel_RestoresSelection()
    {
        var doc = EditorTestKit.NewDoc(_clock, "e1");
        doc.Selection.SetIds(new[] { "e1" });

        doc.History.BeginPreview();
        doc.Execute(new DeleteElementCommand("e1"));
        doc.History.CancelPreview();

        Assert.Equal(new[] { "e1" }, doc.Selection.Ids.ToArray());
        Assert.Equal(1, EditorTestKit.Count(doc));
    }

    [Fact]
    public void CommitWithoutCommands_AddsNothingAndKeepsRedo()
    {
        var doc = EditorTestKit.NewDoc(_clock);
        Run(doc);
        Run(doc);
        Assert.True(doc.History.Undo());

        doc.History.BeginPreview();
        doc.History.CommitPreview();

        Assert.Equal(1, doc.History.UndoDepth);
        Assert.Equal(1, doc.History.RedoDepth);
    }

    [Fact]
    public void CommandAfterCommit_IsNewStep()
    {
        var doc = EditorTestKit.NewDoc(_clock);

        doc.History.BeginPreview();
        doc.Execute(new CounterCommand(_counter, "a"));
        doc.History.CommitPreview();
        doc.Execute(new CounterCommand(_counter, "a"));

        Assert.Equal(2, doc.History.UndoDepth);
    }

    [Fact]
    public void UndoRedo_ReturnFalseWhilePreviewing()
    {
        var doc = EditorTestKit.NewDoc(_clock);
        Run(doc);
        Run(doc);
        Assert.True(doc.History.Undo());

        doc.History.BeginPreview();
        Assert.False(doc.History.Undo());
        Assert.False(doc.History.Redo());
        Run(doc);
        Assert.False(doc.History.Undo());
        Assert.Equal(2, _counter.Value);
    }

    [Fact]
    public void MemoryGuard_DropsNothingDuringPreview()
    {
        var doc = new EditorDocument(EditorTestKit.LoadTheme(), _clock, undoMemoryLimitBytes: 10);
        Run(doc, bytes: 8);

        doc.History.BeginPreview();
        Run(doc, bytes: 8);
        Run(doc, bytes: 8);

        Assert.Equal(2, doc.History.UndoDepth);
        doc.History.CancelPreview();
        Assert.Equal(1, doc.History.UndoDepth);
        Assert.Equal(1, _counter.Value);
    }

    [Fact]
    public void EditSessionCalls_DoNotSplitPreview()
    {
        var doc = EditorTestKit.NewDoc(_clock);

        doc.History.BeginPreview();
        doc.History.BeginEditSession("s");
        Run(doc, "a");
        doc.History.EndEditSession();
        doc.History.BeginEditSession("t");
        Run(doc, "b");
        doc.History.CommitPreview();

        Assert.Equal(1, doc.History.UndoDepth);
    }

    [Fact]
    public void CommitAndCancel_WithoutBegin_DoNothing()
    {
        var doc = EditorTestKit.NewDoc(_clock);
        Run(doc);

        doc.History.CommitPreview();
        doc.History.CancelPreview();

        Assert.Equal(1, doc.History.UndoDepth);
        Assert.Equal(1, _counter.Value);
    }
}
