// SPDX-License-Identifier: GPL-3.0-or-later
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.Editor.Tests;

public sealed class LayerGroupsAndLockTests
{
    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch;
    }

    private static EditorDocument MakeDoc()
    {
        var model = new OpenThemeDocument
        {
            SchemaVersion = "1.0",
            Name = "Test",
            Canvas = new OpenCanvas { Width = 480, Height = 1920 },
            Background = "#000000",
            Elements = new OpenElement[]
            {
                new OpenImageElement { Kind = "image", Id = "bg-img", Title = "BG", X = 0, Y = 0, Width = 480, Height = 1920, Source = "assets/bg.png", Visible = true, Alpha = 255 },
                new OpenBarElement { Kind = "bar", Id = "el-1", Title = "Bar 1", X = 20, Y = 20, Length = 100, Thickness = 20, Direction = "ltr", Visible = true, Alpha = 255 },
                new OpenBarElement { Kind = "bar", Id = "el-2", Title = "Bar 2", X = 20, Y = 60, Length = 100, Thickness = 20, Direction = "ltr", Visible = true, Alpha = 255 },
            },
        };
        var doc = new EditorDocument(model, new FixedClock());
        doc.EnsureLayers("Pozadí", "Vrstva 1");
        return doc;
    }

    [Fact]
    public void EnsureLayers_PlacesBackgroundInBgAndOthersInLayer1()
    {
        var doc = MakeDoc();
        Assert.Equal(2, doc.Layers.Count);
        Assert.True(doc.Layers[0].IsBackground);
        Assert.Equal("bg", doc.Find("bg-img")!.LayerId);
        Assert.Equal("layer-1", doc.Find("el-1")!.LayerId);
        Assert.Equal("layer-1", doc.Find("el-2")!.LayerId);
    }

    [Fact]
    public void AddLayer_EnforcesMax3UserLayersAndUndoRedo()
    {
        var doc = MakeDoc();
        doc.Execute(new AddLayerCommand("Vrstva 2"));
        doc.Execute(new AddLayerCommand("Vrstva 3"));
        Assert.Equal(3, doc.UserLayerCount);

        var fourth = new AddLayerCommand("Vrstva 4");
        Assert.False(fourth.CanExecute(doc));

        doc.History.Undo();
        Assert.Equal(2, doc.UserLayerCount);
        doc.History.Redo();
        Assert.Equal(3, doc.UserLayerCount);
    }

    [Fact]
    public void LockedElement_IsIgnoredByPickMarqueeSelectAllDragNudgeDeleteAndProps()
    {
        var doc = MakeDoc();
        doc.Execute(new SetElementLockedCommand("el-1", true));
        Assert.True(doc.IsEffectivelyLocked("el-1"));

        var hit = new HitTester(doc);
        // Point inside el-1 (20..120, 20..40) should fall through to bg-img, not el-1
        Assert.NotEqual("el-1", hit.Pick(50, 30));

        // RubberBand skips el-1
        var band = RubberBand.Select(doc, 0, 0, 200, 100);
        Assert.DoesNotContain("el-1", band);
        Assert.Contains("el-2", band);

        // SelectAll skips locked el-1
        doc.Selection.SelectAll();
        Assert.DoesNotContain("el-1", doc.Selection.Ids);
        Assert.Contains("el-2", doc.Selection.Ids);

        // Drag / Nudge / Delete / SetProperty blocked on el-1
        var drag = new DragController(doc, new ViewTransform());
        Assert.False(drag.Begin("el-1", 50, 30));

        doc.Selection.SelectOnly("el-1");
        Assert.False(new NudgeController(doc).Nudge(1, 0, false));
        Assert.False(new DeleteElementCommand("el-1").CanExecute(doc));
        Assert.False(new SetPropertyCommand("el-1", "X", 99).CanExecute(doc));

        // PropertyPanelModel is read-only for locked element
        var props = new PropertyPanelModel(doc, new[] { "el-1" });
        Assert.True(props.IsReadOnly);
        Assert.False(props.SetValue("x", "99"));
    }

    [Fact]
    public void LayerLockAndVisibility_CascadeToChildren()
    {
        var doc = MakeDoc();
        doc.Execute(new SetLayerLockedCommand("layer-1", true));
        Assert.True(doc.IsEffectivelyLocked("el-1"));
        Assert.True(doc.IsEffectivelyLocked("el-2"));
        Assert.False(doc.IsEffectivelyLocked("bg-img"));

        doc.Execute(new SetLayerVisibleCommand("layer-1", false));
        Assert.False(doc.IsEffectivelyVisible("el-1"));
        Assert.False(doc.IsEffectivelyVisible("el-2"));
        Assert.True(doc.IsEffectivelyVisible("bg-img"));
    }

    [Fact]
    public void MoveElementToLayer_UpdatesZOrderAndSupportsUndo()
    {
        var doc = MakeDoc();
        var add = new AddLayerCommand("Top");
        doc.Execute(add);
        string topId = add.LayerId!;

        doc.Execute(new MoveElementToLayerCommand("el-1", topId));
        Assert.Equal(topId, doc.Find("el-1")!.LayerId);
        // el-1 is now in Top layer, so it must be after el-2 (which is in layer-1)
        Assert.True(doc.IndexOf("el-1") > doc.IndexOf("el-2"));

        doc.History.Undo();
        Assert.Equal("layer-1", doc.Find("el-1")!.LayerId);
        Assert.True(doc.IndexOf("el-1") < doc.IndexOf("el-2"));
    }

    [Fact]
    public void RemoveLayer_ReassignsElementsAndRefusesBgOrLastUserLayer()
    {
        var doc = MakeDoc();
        Assert.False(new RemoveLayerCommand("bg").CanExecute(doc));
        Assert.False(new RemoveLayerCommand("layer-1").CanExecute(doc));

        var add = new AddLayerCommand("Layer 2");
        doc.Execute(add);
        doc.Execute(new MoveElementToLayerCommand("el-2", add.LayerId!));

        doc.Execute(new RemoveLayerCommand(add.LayerId!));
        Assert.Equal(1, doc.UserLayerCount);
        Assert.Equal("layer-1", doc.Find("el-2")!.LayerId);

        doc.History.Undo();
        Assert.Equal(2, doc.UserLayerCount);
        Assert.Equal(add.LayerId, doc.Find("el-2")!.LayerId);
    }
}
