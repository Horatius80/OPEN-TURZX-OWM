// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A07 (E09, ED3) same-field edits coalesce within 1000 ms (injected clock). RED in E1a.
public sealed class CoalescingTests
{
    [Fact]
    public void A07_TwoXEditsWithin1s_AreOneUndoStep()
    {
        var clock = new FakeClock();
        var doc = EditorTestKit.NewDoc(clock, "e1");
        Assert.Equal(1, EditorTestKit.Count(doc));

        doc.Execute(new SetPropertyCommand("e1", "x", 10));
        clock.Advance(TimeSpan.FromMilliseconds(500));
        doc.Execute(new SetPropertyCommand("e1", "x", 20));

        Assert.Equal(1, doc.History.UndoDepth);
        Assert.Equal(20, doc.Elements[0].X);

        Assert.True(doc.History.Undo());
        Assert.Equal(0, doc.Elements[0].X);
    }

    [Fact]
    public void A07_TwoXEditsWith1sPause_AreTwoUndoSteps()
    {
        var clock = new FakeClock();
        var doc = EditorTestKit.NewDoc(clock, "e1");
        Assert.Equal(1, EditorTestKit.Count(doc));

        doc.Execute(new SetPropertyCommand("e1", "x", 10));
        clock.Advance(TimeSpan.FromMilliseconds(1000));
        doc.Execute(new SetPropertyCommand("e1", "x", 20));

        Assert.Equal(2, doc.History.UndoDepth);
        Assert.Equal(20, doc.Elements[0].X);

        Assert.True(doc.History.Undo());
        Assert.Equal(10, doc.Elements[0].X);
        Assert.True(doc.History.Undo());
        Assert.Equal(0, doc.Elements[0].X);
    }
}
