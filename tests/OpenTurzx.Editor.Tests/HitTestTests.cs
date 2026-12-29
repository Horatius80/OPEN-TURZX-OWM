// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A02 (E02) canvas pick and A10 (E13) rubber band. Locked / hidden skip (E23, E22). RED in E1b.
public sealed class HitTestTests
{
    // Canvas 400x300; three 100x20 images stacked at (100,100): a bottom, b middle, c top.
    private static EditorDocument Overlap(FakeClock clock) => GeometryKit.Doc(clock, 400, 300,
        GeometryKit.Image("a", 100, 100, 100, 20),
        GeometryKit.Image("b", 100, 100, 100, 20),
        GeometryKit.Image("c", 100, 100, 100, 20));

    [Fact]
    public void A02_OverlapClick_PicksTopMostAndAltCyclesDown()
    {
        var doc = Overlap(new FakeClock());
        Assert.Equal(3, doc.Elements.Count);

        var hit = new HitTester(doc);

        Assert.Equal("c", hit.Pick(150, 110));
        Assert.Equal("b", hit.Pick(150, 110, alt: true));
        Assert.Equal("a", hit.Pick(150, 110, alt: true));
    }

    [Fact]
    public void A02_EmptyPoint_ReturnsNothing()
    {
        var doc = Overlap(new FakeClock());
        var hit = new HitTester(doc);
        Assert.Equal("c", hit.Pick(150, 110));

        Assert.Null(hit.Pick(10, 10));
    }


    [Fact]
    public void A02_HiddenTopElement_IsSkipped()
    {
        var doc = Overlap(new FakeClock());
        var hit = new HitTester(doc);
        Assert.Equal("c", hit.Pick(150, 110));

        doc.Execute(new SetVisibleCommand("c", false));

        Assert.Equal("b", hit.Pick(150, 110));
    }

    [Fact]
    public void A02_RotatedRect_HitUsesRotatedShapeNotBounds()
    {
        // 100x20 at (100,100) rotated 90 degrees about its centre (150,110): occupies x 140..160, y 60..160.
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300, GeometryKit.Image("r", 100, 100, 100, 20, 90));
        var hit = new HitTester(doc);

        Assert.Equal("r", hit.Pick(150, 70));
        Assert.Null(hit.Pick(110, 110));
    }

    [Fact]
    public void A10_RubberBand_SelectsFullyEnclosedIdsInListOrder()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300,
            GeometryKit.Image("a", 10, 10, 20, 20),
            GeometryKit.Image("b", 60, 10, 20, 20),
            GeometryKit.Image("c", 300, 200, 20, 20));
        Assert.Equal(3, doc.Elements.Count);

        Assert.Equal(new[] { "a", "b" }, RubberBand.Select(doc, 0, 0, 100, 50));
    }
}
