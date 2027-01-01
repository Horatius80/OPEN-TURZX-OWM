// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// S15 2.1 Align > same width / height / size (SameSizeTool). Primary = reference, never modified.
// Per-kind rules: image rescales; ring diameter (square primary only under Both); bar length/thickness
// by direction; label takes height only (width request skipped). hand/video: no fixture yet (gap).
public sealed class SameSizeTests
{
    private const string BarBinding = "\"binding\":{\"key\":\"k.test\",\"min\":0,\"max\":1}";

    private static string Bar(string id, string direction, int length, int thickness) =>
        $$"""{"kind":"bar","id":"{{id}}","title":"T {{id}}","x":0,"y":0,"visible":true,"direction":"{{direction}}","length":{{length}},"thickness":{{thickness}},{{BarBinding}}}""";

    private static EditorDocument Images() => GeometryKit.Doc(new FakeClock(), 400, 300,
        GeometryKit.Image("p", 0, 0, 40, 20),
        GeometryKit.Image("b", 100, 100, 10, 10),
        GeometryKit.Image("c", 200, 0, 30, 50));

    private static (int W, int H) ImageSize(EditorDocument doc, string id)
    {
        var e = Assert.IsType<OpenImageElement>(doc.Find(id));
        return (e.Width, e.Height);
    }

    [Fact]
    public void Needs_at_least_two_selected_and_pushes_no_undo_step()
    {
        var doc = Images();
        var result = SameSizeTool.SameSize(doc, new[] { "p" }, "p", SizeMode.Both);
        Assert.Null(result.Command);
        Assert.Equal(0, doc.History.UndoDepth);
    }

    [Theory]
    [InlineData(SizeMode.Width, 40, 10, 40, 50)]
    [InlineData(SizeMode.Height, 10, 20, 30, 20)]
    [InlineData(SizeMode.Both, 40, 20, 40, 20)]
    public void Image_targets_take_primary_size_in_one_undo_step(SizeMode mode, int bW, int bH, int cW, int cH)
    {
        var doc = Images();
        var result = SameSizeTool.SameSize(doc, new[] { "p", "b", "c" }, "p", mode);
        Assert.NotNull(result.Command);
        Assert.Equal(0, result.Skipped);
        doc.Execute(result.Command!);
        Assert.Equal((bW, bH), ImageSize(doc, "b"));
        Assert.Equal((cW, cH), ImageSize(doc, "c"));
        Assert.Equal((40, 20), ImageSize(doc, "p"));
        Assert.Equal(1, doc.History.UndoDepth);

        doc.History.Undo();
        Assert.Equal((10, 10), ImageSize(doc, "b"));
        Assert.Equal((30, 50), ImageSize(doc, "c"));
    }

    // The loader refuses bars outside 0..8192, so the saved theme would not open again.
    [Fact]
    public void Bar_length_from_a_huge_primary_stays_loadable()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300,
            GeometryKit.Image("p", 0, 0, 10000, 20),
            Bar("b", "ltr", 100, 10));
        var result = SameSizeTool.SameSize(doc, new[] { "p", "b" }, "p", SizeMode.Width);
        doc.Execute(result.Command!);
        Assert.Equal(8192, Assert.IsType<OpenBarElement>(doc.Find("b")).Length);
        Assert.Equal((10000, 20), ImageSize(doc, "p"));
    }

    [Fact]
    public void Ring_is_skipped_for_non_square_primary_and_nothing_changed_pushes_no_undo()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300,
            GeometryKit.Image("p", 0, 0, 40, 20),
            GeometryKit.Ring("r", 100, 100, 30));
        var result = SameSizeTool.SameSize(doc, new[] { "p", "r" }, "p", SizeMode.Both);
        Assert.Null(result.Command);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, doc.History.UndoDepth);
        Assert.Equal(30, Assert.IsType<OpenRingElement>(doc.Find("r")).Diameter);
    }

    [Fact]
    public void Ring_takes_primary_diameter_when_primary_is_square()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300,
            GeometryKit.Image("p", 0, 0, 40, 40),
            GeometryKit.Ring("r", 100, 100, 30));
        var result = SameSizeTool.SameSize(doc, new[] { "p", "r" }, "p", SizeMode.Both);
        Assert.NotNull(result.Command);
        Assert.Equal(0, result.Skipped);
        doc.Execute(result.Command!);
        Assert.Equal(40, Assert.IsType<OpenRingElement>(doc.Find("r")).Diameter);
        Assert.Equal(1, doc.History.UndoDepth);
    }

    [Fact]
    public void Bar_width_maps_to_length_when_horizontal_and_to_thickness_when_vertical()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300,
            Bar("p", "ltr", 100, 20), Bar("h", "ltr", 30, 10), Bar("v", "ttb", 30, 10));
        var result = SameSizeTool.SameSize(doc, new[] { "p", "h", "v" }, "p", SizeMode.Width);
        Assert.NotNull(result.Command);
        doc.Execute(result.Command!);
        var h = Assert.IsType<OpenBarElement>(doc.Find("h"));
        Assert.Equal((100, 10), (h.Length, h.Thickness));
        var v = Assert.IsType<OpenBarElement>(doc.Find("v"));
        Assert.Equal((30, 100), (v.Length, v.Thickness));
        Assert.Equal(1, doc.History.UndoDepth);
    }

    [Fact]
    public void Label_ignores_width_request_and_is_counted_as_skipped()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300,
            GeometryKit.Image("p", 0, 0, 40, 20),
            EditorTestKit.Label("t"));
        var result = SameSizeTool.SameSize(doc, new[] { "p", "t" }, "p", SizeMode.Width);
        Assert.Null(result.Command);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, doc.History.UndoDepth);
    }
}
