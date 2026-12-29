// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T683: CanvasInput Key.Delete selects the previous (or first) element like Edit.Delete (T361).
public class T683EditorDeleteKeyTests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument NewDoc(int count)
    {
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "T683", Canvas = new OpenCanvas { Width = 480, Height = 1920 } },
            new FixedClock());
        var list = new List<OpenElement>();
        for (var i = 0; i < count; i++)
        {
            var el = ElementFactory.Create(doc, "label")!;
            el.Title = "label " + (i + 1);
            list.Add(el);
            doc.Model.Elements = list;
        }
        doc.Selection.Clear();
        return doc;
    }

    [Theory]
    [InlineData(0, 0)] // first deleted: select the new first
    [InlineData(1, 0)] // middle deleted: select previous
    [InlineData(2, 1)] // last deleted: previous is the new last
    public void DeleteKey_Single_SelectsPreviousOrFirst(int deleted, int expectedAfter)
    {
        var doc = NewDoc(3);
        var input = new OpenTurzx.App.Editor.CanvasInput(doc);
        var id = doc.Elements[deleted].Id;
        doc.Selection.SelectOnly(id);

        Assert.True(input.Key(System.Windows.Input.Key.Delete, ModifierKeys.None));

        Assert.Equal(2, doc.Elements.Count);
        Assert.Equal(-1, doc.IndexOf(id));
        Assert.Equal(new[] { doc.Elements[expectedAfter].Id }, doc.Selection.Ids);
    }

    [Fact]
    public void DeleteKey_Multi_SelectsNone()
    {
        var doc = NewDoc(3);
        var input = new OpenTurzx.App.Editor.CanvasInput(doc);
        doc.Selection.SetIds(new[] { doc.Elements[0].Id, doc.Elements[1].Id });

        Assert.True(input.Key(System.Windows.Input.Key.Delete, ModifierKeys.None));

        Assert.Single(doc.Elements);
        Assert.Empty(doc.Selection.Ids);
    }

    [Fact]
    public void DeleteKey_OnlyElement_SelectsNone()
    {
        var doc = NewDoc(1);
        var input = new OpenTurzx.App.Editor.CanvasInput(doc);
        var id = doc.Elements[0].Id;
        doc.Selection.SelectOnly(id);

        Assert.True(input.Key(System.Windows.Input.Key.Delete, ModifierKeys.None));

        Assert.Empty(doc.Elements);
        Assert.Empty(doc.Selection.Ids);
    }

    [Fact]
    public void DeleteKey_StaleId_NoException()
    {
        var doc = NewDoc(2);
        var input = new OpenTurzx.App.Editor.CanvasInput(doc);
        doc.Selection.SelectOnly("stale");

        Assert.False(input.Key(System.Windows.Input.Key.Delete, ModifierKeys.None));

        Assert.Equal(2, doc.Elements.Count);
        Assert.Equal(new[] { "stale" }, doc.Selection.Ids);
    }

    [Fact]
    public void DeleteKey_Undo_RestoresElementAtIndex()
    {
        var doc = NewDoc(3);
        var input = new OpenTurzx.App.Editor.CanvasInput(doc);
        var id = doc.Elements[1].Id;
        doc.Selection.SelectOnly(id);

        input.Key(System.Windows.Input.Key.Delete, ModifierKeys.None);
        doc.History.Undo();

        Assert.Equal(3, doc.Elements.Count);
        Assert.Equal(1, doc.IndexOf(id));
    }
}