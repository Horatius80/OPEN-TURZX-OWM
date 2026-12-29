// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// S15 2.1 Background > Colour / Transparent / Image / Video (BackgroundTool).
// Index-0 image/video is replaced; only one video may exist; each command is one undo step.
public sealed class BackgroundCommandTests
{
    private static EditorDocument Doc() => GeometryKit.Doc(new FakeClock(), 64, 64,
        GeometryKit.Image("bg", 0, 0, 64, 64),
        EditorTestKit.Label("t"));

    // Tiny opaque blob standing in for an .mp4 zip entry; the loader only needs the entry to exist.
    private static readonly byte[] DummyVideo = { 0x00, 0x00, 0x00, 0x00 };

    private static string Video(string id, string source) =>
        $$"""{"kind":"video","id":"{{id}}","title":"V {{id}}","x":0,"y":0,"visible":true,"source":"{{source}}","fit":"cover","cropX":0,"cropY":0,"cropW":0,"cropH":0,"turn":0}""";

    [Fact]
    public void Colour_forces_alpha_ff_and_removes_index0_in_one_undo_step()
    {
        var doc = Doc();
        var cmd = BackgroundTool.SetColour(doc, "#00112233");
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal("#FF112233", doc.Model.Background);
        Assert.Equal(new[] { "t" }, EditorTestKit.Ids(doc));
        Assert.Equal(1, doc.History.UndoDepth);

        doc.History.Undo();
        Assert.Equal("#000000", doc.Model.Background);
        Assert.Equal(new[] { "bg", "t" }, EditorTestKit.Ids(doc));
    }

    [Fact]
    public void Transparent_sets_zero_alpha_and_removes_index0_in_one_undo_step()
    {
        var doc = Doc();
        var cmd = BackgroundTool.SetTransparent(doc);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal("#00000000", doc.Model.Background);
        Assert.Equal(new[] { "t" }, EditorTestKit.Ids(doc));
        Assert.Equal(1, doc.History.UndoDepth);

        doc.History.Undo();
        Assert.Equal("#000000", doc.Model.Background);
        Assert.Equal(new[] { "bg", "t" }, EditorTestKit.Ids(doc));
    }

    [Fact]
    public void Image_inserts_at_index0_filling_canvas_and_replaces_previous_index0()
    {
        var doc = Doc();
        var cmd = BackgroundTool.SetImage(doc, "new.png");
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        var first = Assert.IsType<OpenImageElement>(doc.Elements[0]);
        Assert.Equal("new.png", first.Source);
        Assert.Equal((0, 0), (first.X, first.Y));
        Assert.Equal((64, 64), (first.Width, first.Height));
        Assert.Equal(2, doc.Elements.Count);
        Assert.Equal("t", doc.Elements[1].Id);
        Assert.Equal(1, doc.History.UndoDepth);

        doc.History.Undo();
        Assert.Equal(new[] { "bg", "t" }, EditorTestKit.Ids(doc));
    }

    [Fact]
    public void Video_is_index0_and_replaces_background_and_any_other_video_in_one_undo_step()
    {
        var doc = AssetFixtures.Doc(new FakeClock(),
            AssetFixtures.Theme(
                GeometryKit.Image("bg", 0, 0, 64, 64),
                EditorTestKit.Label("t"),
                Video("v", "old.mp4")),
            ("a.png", AssetFixtures.PngA()),
            ("old.mp4", DummyVideo),
            ("clip.mp4", DummyVideo));
        var cmd = BackgroundTool.SetVideo(doc, "clip.mp4");
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        var first = Assert.IsType<OpenVideoElement>(doc.Elements[0]);
        Assert.Equal("clip.mp4", first.Source);
        Assert.Equal("cover", first.Fit);
        Assert.Equal((0, 0), (first.X, first.Y));
        Assert.Equal(0, first.Turn);
        Assert.Single(doc.Elements.OfType<OpenVideoElement>());
        Assert.Equal(2, doc.Elements.Count);
        Assert.Equal("t", doc.Elements[1].Id);
        Assert.Equal(1, doc.History.UndoDepth);

        doc.History.Undo();
        Assert.Equal(new[] { "bg", "t", "v" }, EditorTestKit.Ids(doc));
    }
}
