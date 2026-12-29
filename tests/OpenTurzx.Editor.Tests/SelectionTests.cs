// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A01 (E01) list selection; A10 (E13) multi-select id sets. Headless view-model. RED in E1a.
public sealed class SelectionTests
{
    [Fact]
    public void A01_SelectListItemOne_SelectionIsExactlyId2()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3");
        Assert.Equal(3, EditorTestKit.Count(doc));

        doc.Selection.SelectOnly(doc.Elements[1].Id);

        Assert.Equal(new[] { "id2" }, doc.Selection.Ids);
    }

    [Fact]
    public void A10_CtrlClickToggle_AddsThenRemovesId()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3", "id4");
        Assert.Equal(4, EditorTestKit.Count(doc));

        doc.Selection.SelectOnly("id1");
        doc.Selection.Toggle("id3");
        Assert.Equal(new[] { "id1", "id3" }, doc.Selection.Ids);

        doc.Selection.Toggle("id1");
        Assert.Equal(new[] { "id3" }, doc.Selection.Ids);
    }

    [Fact]
    public void A10_ShiftClickRange_SelectsInclusiveListRange()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3", "id4");
        Assert.Equal(4, EditorTestKit.Count(doc));

        doc.Selection.SelectOnly("id1");
        doc.Selection.SelectRange("id2", "id4");

        Assert.Equal(new[] { "id2", "id3", "id4" }, doc.Selection.Ids);
    }

    [Fact]
    public void A10_CtrlA_SelectsAllInListOrder()
    {
        var doc = EditorTestKit.NewDoc(new FakeClock(), "id1", "id2", "id3", "id4");
        Assert.Equal(4, EditorTestKit.Count(doc));

        doc.Selection.SelectAll();

        Assert.Equal(new[] { "id1", "id2", "id3", "id4" }, doc.Selection.Ids);
    }
}
