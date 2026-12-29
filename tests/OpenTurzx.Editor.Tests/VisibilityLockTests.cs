// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A18 (E22, E23) visible toggle hides in render; lock flag. Canvas pick/drag parts are E1b. RED in E1a.
public sealed class VisibilityLockTests
{
    [Fact]
    public void A18_VisibleOff_HidesElementInRender()
    {
        var doc = EditorTestKit.NewDocFrom(new FakeClock(), EditorTestKit.Bar("b1", 10, 10));
        Assert.Equal(1, EditorTestKit.Count(doc));

        int paintedBefore = EditorTestKit.CountPixelsDifferingFromCorner(EditorTestKit.Render(doc));
        Assert.True(paintedBefore > 0, "precondition: visible bar paints pixels");

        doc.Execute(new SetVisibleCommand("b1", false));

        Assert.False(doc.Model.Elements[0].Visible);
        Assert.Equal(0, EditorTestKit.CountPixelsDifferingFromCorner(EditorTestKit.Render(doc)));
    }

    [Fact]
    public void T780_RawEditorLock_FlagDoesNotBlockPickDragNudge_AfterReload()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300, GeometryKit.Image("e1", 10, 10, 20, 10));
        doc.Model.Elements[0].Raw = RawWithLock(doc.Model.Elements[0].Raw);
        byte[] bytes = EditorTestKit.SaveBytes(doc);

        var reloaded = new EditorDocument(OpenThemeLoader.Load(new MemoryStream(bytes)), new FakeClock());

        Assert.False(reloaded.History.CanUndo);
        Assert.Equal("e1", new HitTester(reloaded).Pick(15, 15));
        var drag = new DragController(reloaded, new ViewTransform());
        Assert.True(drag.Begin("e1", 15, 15));
        drag.Move(25, 15);
        Assert.True(drag.Release());
        Assert.Equal((20, 10), GeometryKit.At(reloaded, "e1"));
        reloaded.Selection.SelectOnly("e1");
        Assert.True(new NudgeController(reloaded).Nudge(1, 0, false));
        Assert.Equal((21, 10), GeometryKit.At(reloaded, "e1"));
    }

    private static System.Text.Json.JsonElement RawWithLock(System.Text.Json.JsonElement raw)
    {
        System.Text.Json.Nodes.JsonObject root = raw.ValueKind == System.Text.Json.JsonValueKind.Object
            ? System.Text.Json.Nodes.JsonNode.Parse(raw.GetRawText()) as System.Text.Json.Nodes.JsonObject ?? new()
            : new();
        System.Text.Json.Nodes.JsonObject ext = root["editor"] as System.Text.Json.Nodes.JsonObject ?? new();
        ext["locked"] = true;
        root["editor"] = ext;
        using System.Text.Json.JsonDocument parsed = System.Text.Json.JsonDocument.Parse(root.ToJsonString());
        return parsed.RootElement.Clone();
    }
}
