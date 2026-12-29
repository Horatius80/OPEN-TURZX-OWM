// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A08 (E10) duplicate: position +10/+10, directly above source, unique id, title suffix, deep copy. RED in E1a.
public sealed class DuplicateTests
{
    // S11 A08 (2026-11-16): title = lowest free <base>_NN, inserted at top of its type band, +10/+10, unique id.
    [Fact]
    public void A08_Duplicate_TitleLowestFreeNameTopOfBandOffsetUniqueId()
    {
        var doc = EditorTestKit.NewDocFrom(new FakeClock(),
            EditorTestKit.Label("e1", 5, 7), EditorTestKit.Label("e2", 0, 0));
        doc.Elements[0].Title = "cpu";
        Assert.Equal(2, EditorTestKit.Count(doc));
        var before = Ids(doc);

        doc.Execute(new DuplicateElementCommand("e1", " copy"));

        Assert.Equal(3, EditorTestKit.Count(doc));
        int at = IndexOfAdded(doc, before);
        Assert.Equal(2, at);
        var copy = doc.Elements[at];
        Assert.Equal("cpu_01", copy.Title);
        Assert.Equal(15, copy.X);
        Assert.Equal(17, copy.Y);
        Assert.NotEqual("e1", copy.Id);
        Assert.NotEqual("e2", copy.Id);
        Assert.Equal(3, doc.Elements.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public void A08_Duplicate_IsDeepCopy_FontChangeOnCopyLeavesSource()
    {
        var doc = EditorTestKit.NewDocFrom(new FakeClock(), EditorTestKit.Label("e1"));
        Assert.Equal(1, EditorTestKit.Count(doc));

        doc.Execute(new DuplicateElementCommand("e1", " (copy)"));
        Assert.Equal(2, EditorTestKit.Count(doc));

        var source = Assert.IsType<OpenLabelElement>(doc.Elements[0]);
        var copy = Assert.IsType<OpenLabelElement>(doc.Elements[1]);
        Assert.NotSame(source.Font, copy.Font);

        copy.Font.Size = 99;

        Assert.Equal(99, copy.Font.Size);
        Assert.Equal(12, source.Font.Size);
    }

    // S15 E2: copy title = trailing _NN stripped, then lowest free base_NN across the theme.
    [Fact]
    public void S15_E2_DuplicateTwice_NamesCpu01ThenCpu02()
    {
        var doc = DocWithTitles(("e1", "cpu"));

        var before = Ids(doc);
        doc.Execute(new DuplicateElementCommand("e1", " copy"));
        Assert.Equal("cpu_01", Added(doc, before));

        before = Ids(doc);
        doc.Execute(new DuplicateElementCommand("e1", " copy"));
        Assert.Equal("cpu_02", Added(doc, before));
    }

    [Fact]
    public void S15_E2_DuplicateOfCpu01_StripsSuffixAndTakesCpu02()
    {
        var doc = DocWithTitles(("e1", "cpu"), ("e2", "cpu_01"));

        var before = Ids(doc);
        doc.Execute(new DuplicateElementCommand("e2", " copy"));

        Assert.Equal("cpu_02", Added(doc, before));
    }

    [Fact]
    public void S15_E2_DuplicateTakesLowestFreeNumber()
    {
        var doc = DocWithTitles(("e1", "cpu"), ("e2", "cpu_02"));

        var before = Ids(doc);
        doc.Execute(new DuplicateElementCommand("e1", " copy"));

        Assert.Equal("cpu_01", Added(doc, before));
    }

    // S15 E3: copy goes to the top of its type band (ring/bar/image band below text/other band).
    [Fact]
    public void S15_E3_RingCopyLandsAtTopOfRingBand_BelowLabels()
    {
        var doc = EditorTestKit.NewDocFrom(new FakeClock(), Ring("r1"), Ring("r2"), EditorTestKit.Label("e"));

        var before = Ids(doc);
        doc.Execute(new DuplicateElementCommand("r1", " copy"));

        Assert.Equal(4, EditorTestKit.Count(doc));
        Assert.Equal(2, IndexOfAdded(doc, before));
        Assert.Equal(3, doc.IndexOf("e"));
    }

    [Fact]
    public void S15_E3_RingCopyUnderLabelStaysBelowEveryLabel()
    {
        var doc = EditorTestKit.NewDocFrom(new FakeClock(), Ring("r1"), EditorTestKit.Label("e"));

        var before = Ids(doc);
        doc.Execute(new DuplicateElementCommand("r1", " copy"));

        Assert.Equal(3, EditorTestKit.Count(doc));
        Assert.True(IndexOfAdded(doc, before) < doc.IndexOf("e"));
    }

    [Fact]
    public void S15_E3_LabelCopyGoesToTopOfTextBand_NotDirectlyAboveSource()
    {
        var doc = EditorTestKit.NewDocFrom(new FakeClock(), EditorTestKit.Label("e1"), EditorTestKit.Label("e2"));

        var before = Ids(doc);
        doc.Execute(new DuplicateElementCommand("e1", " copy"));

        Assert.Equal(3, EditorTestKit.Count(doc));
        Assert.Equal(2, IndexOfAdded(doc, before));
    }

    // S15 E2 effective name: an unnamed element copies under its resolved name.
    [Fact]
    public void S15_E2_NextName_UnnamedElementUsesResolvedName()
    {
        var doc = DocWithTitles(("e1", ""), ("e2", "  "));
        CopyPlacement.RegisterNameResolver(doc, _ => "Label");

        Assert.Equal("Label_01", CopyPlacement.NextName(doc, doc.Elements[0]));
        doc.Elements[0].Title = "Label_01";
        Assert.Equal("Label_02", CopyPlacement.NextName(doc, doc.Elements[1]));
    }

    [Fact]
    public void S15_E2_NextName_NamedElementIgnoresResolver()
    {
        var doc = DocWithTitles(("e1", "Clock_07"));
        CopyPlacement.RegisterNameResolver(doc, _ => "Label");

        Assert.Equal("Clock_01", CopyPlacement.NextName(doc, doc.Elements[0]));
    }

    [Fact]
    public void S15_E2_NextName_WithoutResolverKeepsTitleBase()
    {
        var doc = DocWithTitles(("e1", ""));

        Assert.Equal(CopyPlacement.NextName(doc, ""), CopyPlacement.NextName(doc, doc.Elements[0]));
        Assert.Equal("_01", CopyPlacement.NextName(doc, doc.Elements[0]));
    }

    private static string Ring(string id) =>
        $$"""{"kind":"ring","id":"{{id}}","title":"Title {{id}}","x":0,"y":0,"visible":true,"binding":{"key":"k.test","min":0,"max":1} }""";

    private static EditorDocument DocWithTitles(params (string Id, string Title)[] items)
    {
        var doc = EditorTestKit.NewDocFrom(new FakeClock(), items.Select(i => EditorTestKit.Label(i.Id)).ToArray());
        for (int i = 0; i < items.Length; i++)
        {
            doc.Elements[i].Title = items[i].Title;
        }
        return doc;
    }

    private static List<string> Ids(EditorDocument doc) => EditorTestKit.Ids(doc);

    private static int IndexOfAdded(EditorDocument doc, List<string> before) =>
        doc.Elements.ToList().FindIndex(e => !before.Contains(e.Id));

    private static string Added(EditorDocument doc, List<string> before) =>
        Assert.Single(doc.Elements, e => !before.Contains(e.Id)).Title;
}
