// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// S15 2.1 Align reference (AlignRef): Selection = union bounds; Key = primary item, never moves;
// Canvas = canvas rect (every item, key included, moves).
public sealed class AlignRefTests
{
    private static readonly string[] Ids = { "k", "a", "b" };

    private static EditorDocument Trio() => GeometryKit.Doc(new FakeClock(), 400, 300,
        GeometryKit.Image("k", 50, 50, 20, 20),
        GeometryKit.Image("a", 10, 10, 20, 20),
        GeometryKit.Image("b", 100, 100, 20, 20));

    [Fact]
    public void Selection_reference_aligns_to_union_bounds_and_is_one_undo_step()
    {
        var doc = Trio();
        var cmd = AlignTool.Align(doc, Ids, AlignMode.Left, AlignRef.Selection, null);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal((10, 50), GeometryKit.At(doc, "k"));
        Assert.Equal((10, 10), GeometryKit.At(doc, "a"));
        Assert.Equal((10, 100), GeometryKit.At(doc, "b"));
        Assert.Equal(1, doc.History.UndoDepth);
    }

    [Theory]
    [InlineData(AlignMode.Left, 50, 10, 50, 100)]
    [InlineData(AlignMode.Top, 10, 50, 100, 50)]
    public void Key_reference_never_moves_the_key(AlignMode mode, int ax, int ay, int bx, int by)
    {
        var doc = Trio();
        var cmd = AlignTool.Align(doc, Ids, mode, AlignRef.Key, "k");
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal((50, 50), GeometryKit.At(doc, "k"));
        Assert.Equal((ax, ay), GeometryKit.At(doc, "a"));
        Assert.Equal((bx, by), GeometryKit.At(doc, "b"));
        Assert.Equal(1, doc.History.UndoDepth);
    }

    [Fact]
    public void Canvas_reference_aligns_every_item_including_the_key_to_the_canvas_edge()
    {
        var doc = Trio();
        var cmd = AlignTool.Align(doc, Ids, AlignMode.Right, AlignRef.Canvas, null);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal((380, 50), GeometryKit.At(doc, "k"));
        Assert.Equal((380, 10), GeometryKit.At(doc, "a"));
        Assert.Equal((380, 100), GeometryKit.At(doc, "b"));
        Assert.Equal(1, doc.History.UndoDepth);
    }
}
