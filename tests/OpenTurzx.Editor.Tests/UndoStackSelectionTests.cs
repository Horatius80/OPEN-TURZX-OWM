// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T1202 (R8-A1): undo and redo never select a deleted element.
public sealed class UndoStackSelectionTests
{
    private static (EditorDocument Doc, OpenElement El) RingDoc()
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FakeClock());
        OpenElement ring = ElementFactory.Create(doc, "ring")!;
        doc.Model.Elements = new List<OpenElement> { ring };
        return (doc, ring);
    }

    [Fact]
    public void DeleteUndoRedo_LeavesSelectionEmpty()
    {
        var (doc, ring) = RingDoc();
        doc.Selection.SelectOnly(ring.Id);
        doc.Execute(new DeleteElementCommand(ring.Id));

        Assert.True(doc.History.Undo());
        Assert.Equal(new[] { ring.Id }, doc.Selection.Ids);
        Assert.True(doc.History.Redo());

        Assert.Null(doc.Find(ring.Id));
        Assert.Empty(doc.Selection.Ids);
    }

    [Fact]
    public void DeleteUndoRedo_KeepsExistingElementSelected()
    {
        var (doc, first) = RingDoc();
        OpenElement second = ElementFactory.Create(doc, "ring")!;
        doc.Model.Elements = new List<OpenElement> { first, second };
        Assert.NotEqual(first.Id, second.Id);
        doc.Selection.SetIds(new[] { first.Id, second.Id });
        doc.Execute(new DeleteElementCommand(first.Id));

        Assert.True(doc.History.Undo());
        Assert.Equal(new[] { first.Id, second.Id }, doc.Selection.Ids);
        Assert.True(doc.History.Redo());

        Assert.Equal(new[] { second.Id }, doc.Selection.Ids);
    }
}
