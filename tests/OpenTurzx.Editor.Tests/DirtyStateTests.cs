// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A23 (E28) (sec 7, 3.5): dirty by undo position; close prompt default Cancel.
public class DirtyStateTests
{
    [Fact]
    public void A23_EditThenUndoToSavedPoint_IsClean()
    {
        var clock = new FakeClock();
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a", "b");
        var tracker = new DirtyTracker(doc);
        tracker.MarkSaved();
        Assert.False(tracker.IsDirty);

        doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("c")));
        Assert.True(tracker.IsDirty);
        Assert.True(doc.History.CanUndo);

        doc.History.Undo();
        Assert.False(tracker.IsDirty);
        Assert.Equal(2, EditorTestKit.Count(doc));
    }

    [Fact]
    public void A23_CloseDirty_PromptsWithDefaultCancel()
    {
        var clock = new FakeClock();
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a", "b");
        var tracker = new DirtyTracker(doc);
        tracker.MarkSaved();
        doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("c")));
        Assert.True(tracker.IsDirty);

        bool asked = false;
        CloseChoice? defaultChoice = null;
        CloseChoice result = tracker.ResolveClose(q =>
        {
            asked = true;
            defaultChoice = q.DefaultChoice;
            return q.DefaultChoice; // Enter key = default button
        });

        Assert.True(asked);
        Assert.Equal(CloseChoice.Cancel, defaultChoice);
        Assert.Equal(CloseChoice.Cancel, result);
        Assert.Equal(3, EditorTestKit.Count(doc));
    }

    [Fact]
    public void A23_CloseClean_DoesNotPrompt()
    {
        var clock = new FakeClock();
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a");
        var tracker = new DirtyTracker(doc);
        tracker.MarkSaved();
        Assert.False(tracker.IsDirty);

        bool asked = false;
        CloseChoice result = tracker.ResolveClose(q =>
        {
            asked = true;
            return CloseChoice.Cancel;
        });

        Assert.False(asked);
        Assert.Equal(CloseChoice.Close, result);
    }
}
