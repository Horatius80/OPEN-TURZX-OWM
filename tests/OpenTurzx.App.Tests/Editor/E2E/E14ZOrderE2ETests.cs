// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T524 (S50 E14): z-order on the real EditorWindow: Edit dropdown, Up/Down buttons, layer drag, sort by type.
// Document order is bottom -> top; the layer list shows it reversed (top row = front).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E14ZOrderE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Fixture(params (string Kind, string Id)[] items)
    {
        var elements = items.Select((item, i) =>
        {
            var el = OpenThemeLoader.CreateDefault(item.Kind, item.Id) ?? throw new InvalidOperationException("no default for " + item.Kind);
            el.X = 10 + 20 * i;
            el.Y = 10 + 20 * i;
            return el;
        }).ToArray();
        return new EditorDocument(new OpenThemeDocument
        {
            Name = "E2E14",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = new Dictionary<string, byte[]>(),
            Elements = elements,
        }, new FixedClock());
    }

    private static EditorDocument Three() => Fixture(("chart", "a"), ("chart", "b"), ("chart", "c"));

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E14"), name);

    private static void Drain(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static void Do(UiSession ui, EditorWindow w, Action work)
    {
        ui.Invoke(() => { work(); return true; });
        Drain(ui, w);
    }

    private static void WithEditor(EditorDocument doc, Action<UiSession, EditorWindow> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, doc);
        try
        {
            Do(ui, w, () => doc.Selection.Clear());
            body(ui, w);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
        }
    }

    private static string[] Order(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.Elements.Select(e => e.Id).ToArray());

    // Element ids of the layer rows, top row first.
    private static string[] Rows(UiSession ui, EditorWindow w) => ui.Invoke(() =>
        ((ListBox)EditorE2EKit.FindById(w, "Edt.Layers")!).Items.OfType<ListBoxItem>().Select(i => (string)i.Tag).ToArray());

    private static int UndoDepth(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.History.UndoDepth);

    private static string Message(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => ((TextBlock)EditorE2EKit.FindById(w, "Edt.Status.Message")!).Text);

    // Selects layer rows through the ListBox (the row container has no standalone SelectionItem peer).
    private static void Pick(UiSession ui, EditorWindow w, EditorDocument doc, params string[] ids)
    {
        Do(ui, w, () =>
        {
            var list = (ListBox)EditorE2EKit.FindById(w, "Edt.Layers")!;
            list.UnselectAll();
            foreach (var id in ids) list.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag == id).IsSelected = true;
        });
        Assert.Equal(ids, ui.Invoke(() => doc.Selection.Ids.ToArray()));
    }

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    // Opens the Edit dropdown and invokes one of its buttons (popup content is only in the logical tree).
    private static void EditItem(UiSession ui, EditorWindow w, string item)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Edit");
        Drain(ui, w);
        Do(ui, w, () =>
        {
            var el = FindLogical(w, "Edt.Tb.Edit." + item) ?? throw new InvalidOperationException("no Edit item " + item);
            var invoke = (IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(el)!.GetPattern(PatternInterface.Invoke);
            invoke.Invoke();
        });
    }

    // One reorder action: expected doc order, reversed layer list, one undo step, status text, undo restores.
    private static void CheckReorder(string selected, Action<UiSession, EditorWindow> act, string[] expected, string shot)
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            Pick(ui, w, doc, selected);
            Assert.Equal(string.Empty, Message(ui, w));
            var depth = UndoDepth(ui, doc);

            act(ui, w);

            Assert.Equal(expected, Order(ui, doc));
            Assert.Equal(expected.Reverse().ToArray(), Rows(ui, w));
            Assert.Equal(depth + 1, UndoDepth(ui, doc));
            var message = Message(ui, w);
            Assert.False(string.IsNullOrWhiteSpace(message));
            Assert.DoesNotContain("edt.msg.", message);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot(shot));

            Do(ui, w, () => doc.History.Undo());
            Assert.Equal(new[] { "a", "b", "c" }, Order(ui, doc));
            Assert.Equal(depth, UndoDepth(ui, doc));
        });
    }

    [Fact]
    public void E14_BringToFront_Moves_Last_One_Undo_Step() =>
        CheckReorder("a", (ui, w) => EditItem(ui, w, "BringToFront"), ["b", "c", "a"], "E14-after-front.png");

    [Fact]
    public void E14_SendToBack_Moves_First_One_Undo_Step() =>
        CheckReorder("c", (ui, w) => EditItem(ui, w, "SendToBack"), ["c", "a", "b"], "E14-after-back.png");

    [Fact]
    public void E14_Forward_Swaps_With_Upper_Neighbour() =>
        CheckReorder("a", (ui, w) => EditItem(ui, w, "Forward"), ["b", "a", "c"], "E14-after-forward.png");

    [Fact]
    public void E14_Backward_Swaps_With_Lower_Neighbour() =>
        CheckReorder("c", (ui, w) => EditItem(ui, w, "Backward"), ["a", "c", "b"], "E14-after-backward.png");

    [Fact]
    public void E14_Up_Toolbar_Button_Raises_Layer() =>
        CheckReorder("b", (ui, w) => { EditorE2EKit.Invoke(ui, w, "Edt.Tb.Up"); Drain(ui, w); }, ["a", "c", "b"], "E14-after-up.png");

    [Fact]
    public void E14_Down_Toolbar_Button_Lowers_Layer() =>
        CheckReorder("b", (ui, w) => { EditorE2EKit.Invoke(ui, w, "Edt.Tb.Down"); Drain(ui, w); }, ["b", "a", "c"], "E14-after-down.png");

    [Fact]
    public void E14_Forward_On_Front_And_Single_Element_Are_NoOps()
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            Pick(ui, w, doc, "c");
            EditItem(ui, w, "Forward");
            EditItem(ui, w, "BringToFront");
            EditorE2EKit.Invoke(ui, w, "Edt.Tb.Up");
            Assert.Equal(new[] { "a", "b", "c" }, Order(ui, doc));
            Assert.Equal(0, UndoDepth(ui, doc));
            Assert.Equal(string.Empty, Message(ui, w));
        });

        var single = Fixture(("chart", "only"));
        WithEditor(single, (ui, w) =>
        {
            Pick(ui, w, single, "only");
            EditItem(ui, w, "BringToFront");
            EditItem(ui, w, "SendToBack");
            Assert.Equal(new[] { "only" }, Order(ui, single));
            Assert.Equal(0, UndoDepth(ui, single));
            Assert.Equal(string.Empty, Message(ui, w));
        });
    }

    [Fact]
    public void E14_MultiSelect_BringToFront_Keeps_Relative_Order_In_One_Step()
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            Pick(ui, w, doc, "a", "b");

            EditItem(ui, w, "BringToFront");

            Assert.Equal(new[] { "c", "a", "b" }, Order(ui, doc));
            Assert.Equal(1, UndoDepth(ui, doc));
            Do(ui, w, () => doc.History.Undo());
            Assert.Equal(new[] { "a", "b", "c" }, Order(ui, doc));
        });
    }

    [Theory]
    [InlineData("a", "c", true, "b,c,a")]
    [InlineData("c", "a", false, "c,a,b")]
    [InlineData("a", "b", true, "b,a,c")]
    public void E14_Layer_Drag_Reorders_Above_And_Below_Target(string moving, string target, bool above, string expected)
    {
        var doc = Three();
        WithEditor(doc, (ui, w) =>
        {
            Do(ui, w, () => w.DropLayer(moving, target, above));

            Assert.Equal(expected.Split(','), Order(ui, doc));
            Assert.Equal(expected.Split(',').Reverse().ToArray(), Rows(ui, w));
            Assert.Equal(1, UndoDepth(ui, doc));
            Assert.False(string.IsNullOrWhiteSpace(Message(ui, w)));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot($"E14-drag-{moving}-{target}.png"));
        });
    }

    [Fact]
    public void E14_Layer_Drag_Moves_Selection_Together_And_Ignores_Drop_Onto_Itself()
    {
        var doc = Fixture(("chart", "a"), ("chart", "b"), ("chart", "c"), ("chart", "d"));
        WithEditor(doc, (ui, w) =>
        {
            Pick(ui, w, doc, "a", "b");

            Do(ui, w, () => w.DropLayer("a", "b", true));
            Assert.Equal(new[] { "a", "b", "c", "d" }, Order(ui, doc));
            Assert.Equal(0, UndoDepth(ui, doc));

            Do(ui, w, () => w.DropLayer("a", "d", true));
            Assert.Equal(new[] { "c", "d", "a", "b" }, Order(ui, doc));
            Assert.Equal(1, UndoDepth(ui, doc));
        });
    }

    [Fact]
    public void E14_SortByType_Bands_Are_Stable_And_Second_Run_Is_Disabled()
    {
        var doc = Fixture(("label", "text1"), ("chart", "chart1"), ("bar", "bar1"), ("video", "video1"), ("label", "text2"), ("image", "image1"), ("chart", "chart2"));
        WithEditor(doc, (ui, w) =>
        {
            var sort = ui.Invoke(() => EditorE2EKit.Vm(w).MenuCommands["Edit.SortByType"]!);
            Assert.True(ui.Invoke(() => sort.CanExecute(null)));

            // The Sort by type entry lives in the layer context menu; run its command.
            Do(ui, w, () => sort.Execute(null));

            var expected = new[] { "video1", "bar1", "image1", "chart1", "chart2", "text1", "text2" };
            Assert.Equal(expected, Order(ui, doc));
            Assert.Equal(expected.Reverse().ToArray(), Rows(ui, w));
            Assert.Equal(1, UndoDepth(ui, doc));
            Assert.False(string.IsNullOrWhiteSpace(Message(ui, w)));
            Assert.False(ui.Invoke(() => sort.CanExecute(null)));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E14-after-sort.png"));

            Do(ui, w, () => doc.History.Undo());
            Assert.Equal(new[] { "text1", "chart1", "bar1", "video1", "text2", "image1", "chart2" }, Order(ui, doc));
        });
    }

    [Fact]
    public void E14_Save_Reopen_Keeps_Order()
    {
        var doc = Fixture(("chart", "a"), ("bar", "b"), ("label", "c"));
        var dir = EditorE2EKit.TempDir();
        try
        {
            WithEditor(doc, (ui, w) =>
            {
                Pick(ui, w, doc, "a");
                EditItem(ui, w, "BringToFront");
                Do(ui, w, () => w.DropLayer("c", "b", false));
                var expected = new[] { "c", "b", "a" };
                Assert.Equal(expected, Order(ui, doc));

                var path = Path.Combine(dir, "e14.ottheme");
                EditorE2EKit.SaveTo(ui, w, path);
                var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
                try
                {
                    Drain(ui, w2);
                    Assert.Equal(expected, Order(ui, doc2));
                    Assert.Equal(expected.Reverse().ToArray(), Rows(ui, w2));
                    EditorE2EKit.CaptureWindowPng(ui, w2, Shot("E14-reopen.png"));
                }
                finally
                {
                    Do(ui, w2, () => w2.Close());
                }
            });
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }
}
