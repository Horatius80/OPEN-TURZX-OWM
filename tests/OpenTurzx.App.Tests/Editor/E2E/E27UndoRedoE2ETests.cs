// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T537 (S50 E27): undo / redo (multi-step, after save, dirty flag) through the real EditorWindow.
// OLD behaviour: ThemeStudio Core/Edit/UndoStack.cs Undo/Redo, MainViewModel UndoCmd/RedoCmd.
// Undo/Redo are always invoked on the real toolbar buttons Edt.Undo / Edt.Redo through their peers.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E27UndoRedoE2ETests
{
    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E27"), name);
    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void WithEditor(Action<UiSession, EditorWindow, string> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        var dir = EditorE2EKit.TempDir();
        try
        {
            ui.Invoke(() =>
            {
                // Set before any save/close so that no modal can block the run.
                w.ShowNoticeOverride = _ => { };
                w.SaveChoiceOverride = () => 0;
                w.UnsavedChoiceOverride = () => 2; // discard
                return true;
            });
            body(ui, w, dir);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    // File.SaveAs stays disabled until the theme has a background (EditorViewModel.HasBackground).
    private static void Background(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        EditorE2EKit.Vm(w).MenuCommands["Background.Transparent"]!.Execute(null);
        Drain(w);
        return true;
    });

    private static void AddText(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        EditorE2EKit.Vm(w).MenuCommands["Add.Text"]!.Execute(null);
        Drain(w);
        return true;
    });

    private static void Set(UiSession ui, EditorWindow w, int element, string property, int value) => ui.Invoke(() =>
    {
        w.Document!.Execute(new SetPropertyCommand(w.Document.Model.Elements[element].Id, property, value));
        Drain(w);
        return true;
    });

    private static void Undo(UiSession ui, EditorWindow w) => EditorE2EKit.Invoke(ui, w, "Edt.Undo");
    private static void Redo(UiSession ui, EditorWindow w) => EditorE2EKit.Invoke(ui, w, "Edt.Redo");

    private static string Snapshot(EditorDocument d) =>
        d.Model.Background + "\n" + string.Join("\n", d.Model.Elements.Select(Typed));

    // Raw is the source JSON kept by the loader, not edited state: compare the typed model properties only.
    private static string Typed(object element)
    {
        var node = JsonSerializer.SerializeToNode(element, element.GetType())!.AsObject();
        Assert.True(node.Remove("Raw"), "element has no Raw property");
        return element.GetType().Name + node.ToJsonString();
    }

    private static string Snapshot(UiSession ui, EditorWindow w) => ui.Invoke(() => Snapshot(w.Document!));
    private static (int Undo, int Redo) Depths(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => (w.Document!.History.UndoDepth, w.Document.History.RedoDepth));

    private static (bool Undo, bool Redo) Enabled(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        Drain(w);
        return (EditorE2EKit.FindById(w, "Edt.Undo")!.IsEnabled, EditorE2EKit.FindById(w, "Edt.Redo")!.IsEnabled);
    });

    private static bool Dirty(UiSession ui, EditorWindow w) => ui.Invoke(() => EditorE2EKit.Vm(w).IsDirty);
    private static string StateLabel(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        Drain(w);
        return ((TextBlock)EditorE2EKit.FindById(w, "Edt.State")!).Text;
    });

    private static int LayerRows(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        Drain(w);
        return Enumerable.Range(0, 8).Count(i => EditorE2EKit.FindById(w, "Edt.Layers." + i) is not null);
    });

    private static void Capture(UiSession ui, EditorWindow w, string tag)
    {
        ui.Invoke(() => { Drain(w); return true; });
        EditorE2EKit.CaptureWindowPng(ui, w, Shot($"e27-{tag}-window.png"));
        EditorE2EKit.CapturePng(ui, ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas"))!, Shot($"e27-{tag}-canvas.png"));
    }

    [Fact]
    public void E27_Undo_Redo_MultiStep_ReturnsBaseline_And_Reapplies() => WithEditor((ui, w, _) =>
    {
        var start = Depths(ui, w).Undo;
        Assert.Equal((false, false), Enabled(ui, w));
        var states = new List<string> { Snapshot(ui, w) };

        AddText(ui, w);
        states.Add(Snapshot(ui, w));
        AddText(ui, w);
        states.Add(Snapshot(ui, w));
        Set(ui, w, 0, "X", 101);
        states.Add(Snapshot(ui, w));
        Set(ui, w, 1, "Y", 77);
        states.Add(Snapshot(ui, w));

        Assert.Equal(states.Count, states.Distinct().Count());
        Assert.Equal(start + 4, Depths(ui, w).Undo);
        Assert.Equal(2, LayerRows(ui, w));
        Capture(ui, w, "edited");

        for (var i = states.Count - 2; i >= 0; i--)
        {
            Undo(ui, w);
            Assert.Equal(states[i], Snapshot(ui, w));
        }
        Assert.Equal((start, 4), Depths(ui, w));
        Assert.Equal((false, true), Enabled(ui, w));
        Assert.Equal(0, LayerRows(ui, w));
        Capture(ui, w, "undone");

        for (var i = 1; i < states.Count; i++)
        {
            Redo(ui, w);
            Assert.Equal(states[i], Snapshot(ui, w));
        }
        Assert.Equal((start + 4, 0), Depths(ui, w));
        Assert.Equal((true, false), Enabled(ui, w));
        Assert.Equal(2, LayerRows(ui, w));
        Capture(ui, w, "redone");
    });

    [Fact]
    public void E27_SameFieldEdits_MergeIntoOneUndoStep_DifferentFields_DoNot() => WithEditor((ui, w, _) =>
    {
        AddText(ui, w);
        var added = Snapshot(ui, w);
        var depth = Depths(ui, w).Undo;

        Set(ui, w, 0, "X", 40);
        Set(ui, w, 0, "X", 60);
        Assert.Equal(depth + 1, Depths(ui, w).Undo);
        var moved = Snapshot(ui, w);
        Set(ui, w, 0, "Y", 33);
        Assert.Equal(depth + 2, Depths(ui, w).Undo);

        Undo(ui, w);
        Assert.Equal(moved, Snapshot(ui, w));
        Undo(ui, w);
        Assert.Equal(added, Snapshot(ui, w));
    });

    [Fact]
    public void E27_NewEdit_After_Undo_Clears_Redo() => WithEditor((ui, w, _) =>
    {
        AddText(ui, w);
        Set(ui, w, 0, "X", 40);
        Undo(ui, w);
        Assert.Equal(1, Depths(ui, w).Redo);
        Assert.True(Enabled(ui, w).Redo);

        AddText(ui, w);
        Assert.Equal(0, Depths(ui, w).Redo);
        Assert.False(Enabled(ui, w).Redo);
    });

    [Fact]
    public void E27_Save_ClearsDirty_UndoPastSavePoint_SetsDirty() => WithEditor((ui, w, dir) =>
    {
        var clean = StateLabel(ui, w);
        Assert.False(Dirty(ui, w));
        Background(ui, w);
        AddText(ui, w);
        Set(ui, w, 0, "X", 40);
        Assert.True(Dirty(ui, w));
        var dirty = StateLabel(ui, w);

        EditorE2EKit.SaveTo(ui, w, Path.Combine(dir, "point.otheme"));
        Assert.False(Dirty(ui, w));
        var saved = StateLabel(ui, w);
        Assert.NotEqual(dirty, saved);
        Assert.Equal(clean, saved);
        var savedState = Snapshot(ui, w);
        var depth = Depths(ui, w).Undo;

        Undo(ui, w);
        Assert.True(Dirty(ui, w));
        Assert.Equal(dirty, StateLabel(ui, w));
        Capture(ui, w, "past-savepoint");
        Redo(ui, w);
        Assert.False(Dirty(ui, w));
        Assert.Equal(saved, StateLabel(ui, w));
        Assert.Equal(savedState, Snapshot(ui, w));

        // Same field as the saved top step: must not merge into it, one undo returns to the save point.
        Set(ui, w, 0, "X", 90);
        Assert.True(Dirty(ui, w));
        Assert.Equal(depth + 1, Depths(ui, w).Undo);
        Undo(ui, w);
        Assert.False(Dirty(ui, w));
        Assert.Equal(saved, StateLabel(ui, w));
        Assert.Equal(savedState, Snapshot(ui, w));
        Capture(ui, w, "at-savepoint");
    });

    [Fact]
    public void E27_Save_After_Undo_Reopen_FreshWindow_ModelsEqual() => WithEditor((ui, w, dir) =>
    {
        Background(ui, w);
        AddText(ui, w);
        AddText(ui, w);
        Set(ui, w, 0, "X", 101);
        var kept = Snapshot(ui, w);
        Set(ui, w, 1, "Y", 77);
        Undo(ui, w);
        Assert.Equal(kept, Snapshot(ui, w));

        var path = Path.Combine(dir, "reopen.otheme");
        EditorE2EKit.SaveTo(ui, w, path);
        Assert.False(Dirty(ui, w));

        var (reopened, doc) = EditorE2EKit.ReopenAndLoad(ui, path);
        try
        {
            ui.Invoke(() => { reopened.UnsavedChoiceOverride = () => 2; return true; });
            Assert.NotSame(w, reopened);
            Assert.Equal(kept, ui.Invoke(() => Snapshot(doc)));
            Assert.Equal((false, false), Enabled(ui, reopened));
            Assert.False(Dirty(ui, reopened));
            Assert.Equal(2, LayerRows(ui, reopened));
            Capture(ui, reopened, "reopened");
        }
        finally { EditorE2EKit.CloseAll(ui, null, reopened); }
    });
}
