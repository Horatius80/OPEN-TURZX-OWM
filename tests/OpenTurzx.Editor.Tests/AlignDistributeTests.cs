// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A11 (E14) six align modes for 3 elements and for 1 element (to canvas); A12 (E15) distribute.
public sealed class AlignDistributeTests
{
    // Canvas 400x300. Union bounds: left 10, right 110, top 10, bottom 60; centre (60,35).
    private static EditorDocument Trio() => GeometryKit.Doc(new FakeClock(), 400, 300,
        GeometryKit.Image("a", 10, 10, 20, 10),
        GeometryKit.Image("b", 50, 40, 30, 20),
        GeometryKit.Image("c", 100, 10, 10, 40));

    [Theory]
    [InlineData(AlignMode.Left, 10, 10, 10, 40, 10, 10)]
    [InlineData(AlignMode.Right, 90, 10, 80, 40, 100, 10)]
    [InlineData(AlignMode.HorizontalCentre, 50, 10, 45, 40, 55, 10)]
    [InlineData(AlignMode.Top, 10, 10, 50, 10, 100, 10)]
    [InlineData(AlignMode.Bottom, 10, 50, 50, 40, 100, 20)]
    [InlineData(AlignMode.VerticalCentre, 10, 30, 50, 25, 100, 15)]
    public void A11_ThreeElements_AlignModeGivesExactCoordinates(AlignMode mode,
        int ax, int ay, int bx, int by, int cx, int cy)
    {
        var doc = Trio();
        Assert.Equal(3, doc.Elements.Count);
        var cmd = AlignTool.Align(doc, new[] { "a", "b", "c" }, mode);
        Assert.NotNull(cmd);

        doc.Execute(cmd!);

        Assert.Equal((ax, ay), GeometryKit.At(doc, "a"));
        Assert.Equal((bx, by), GeometryKit.At(doc, "b"));
        Assert.Equal((cx, cy), GeometryKit.At(doc, "c"));
        Assert.Equal(1, doc.History.UndoDepth);
    }

    // Single element aligns to canvas 400x300; element 20x10 at (10,10).
    [Theory]
    [InlineData(AlignMode.Left, 0, 10)]
    [InlineData(AlignMode.HorizontalCentre, 190, 10)]
    [InlineData(AlignMode.Right, 380, 10)]
    [InlineData(AlignMode.Top, 10, 0)]
    [InlineData(AlignMode.VerticalCentre, 10, 145)]
    [InlineData(AlignMode.Bottom, 10, 290)]
    public void A11_SingleElement_AlignsToCanvas(AlignMode mode, int ex, int ey)
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300, GeometryKit.Image("s", 10, 10, 20, 10));
        Assert.Equal((10, 10), GeometryKit.At(doc, "s"));
        var cmd = AlignTool.Align(doc, new[] { "s" }, mode);
        Assert.NotNull(cmd);

        doc.Execute(cmd!);

        Assert.Equal((ex, ey), GeometryKit.At(doc, "s"));
    }

    [Fact]
    public void A12_DistributeHorizontal_OuterElementsFixedGapsEqualWithLargestStartNotLargestEnd()
    {
        // Centre order: e1 (5), e3 (35), e2 (215), e4 (395). Largest start = e4 (390); largest end = e2 (410).
        var doc = GeometryKit.Doc(new FakeClock(), 500, 300,
            GeometryKit.Image("e1", 0, 0, 10, 10),
            GeometryKit.Image("e2", 20, 0, 390, 10),
            GeometryKit.Image("e3", 30, 0, 10, 10),
            GeometryKit.Image("e4", 390, 0, 10, 10));
        var ids = new[] { "e1", "e2", "e3", "e4" };
        Assert.True(DistributeTool.IsEnabled(doc, ids, DistributeAxis.Horizontal));

        var cmd = DistributeTool.Distribute(doc, ids, DistributeAxis.Horizontal);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);

        int x1 = GeometryKit.At(doc, "e1").X, x3 = GeometryKit.At(doc, "e3").X;
        int x2 = GeometryKit.At(doc, "e2").X, x4 = GeometryKit.At(doc, "e4").X;
        Assert.Equal(0, x1);
        Assert.Equal(400, x4 + 10);
        int g1 = x3 - (x1 + 10), g2 = x2 - (x3 + 10), g3 = x4 - (x2 + 390);
        Assert.True(Math.Max(g1, Math.Max(g2, g3)) - Math.Min(g1, Math.Min(g2, g3)) <= 1,
            $"gaps not equal: {g1},{g2},{g3}");
    }

    [Fact]
    public void A12_DistributeTwoElements_IsDisabled()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 500, 300,
            GeometryKit.Image("e1", 0, 0, 10, 10),
            GeometryKit.Image("e3", 30, 0, 10, 10),
            GeometryKit.Image("e4", 390, 0, 10, 10));
        Assert.True(DistributeTool.IsEnabled(doc, new[] { "e1", "e3", "e4" }, DistributeAxis.Horizontal));

        Assert.False(DistributeTool.IsEnabled(doc, new[] { "e1", "e4" }, DistributeAxis.Horizontal));
        Assert.Null(DistributeTool.Distribute(doc, new[] { "e1", "e4" }, DistributeAxis.Horizontal));
    }

    [Fact]
    public void A12_DistributeVertical_InteriorGapEqual()
    {
        // Heights 10; tops 0, 30, 90 -> span 0..100, free 70, gap 35 -> middle top 45, last stays 90.
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300,
            GeometryKit.Image("v1", 0, 0, 10, 10),
            GeometryKit.Image("v2", 0, 30, 10, 10),
            GeometryKit.Image("v3", 0, 90, 10, 10));
        var cmd = DistributeTool.Distribute(doc, new[] { "v1", "v2", "v3" }, DistributeAxis.Vertical);
        Assert.NotNull(cmd);

        doc.Execute(cmd!);

        Assert.Equal(45, GeometryKit.At(doc, "v2").Y);
        Assert.Equal(90, GeometryKit.At(doc, "v3").Y);
    }
}
