// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T538 (S50 E28): Copy / Cut / Paste / Duplicate through the real EditorWindow (toolbar Edit flyout and canvas
// context menu), rows picked in the layer list. OLD behaviour: ThemeStudio MainViewModel.Items.cs Copy/Paste/
// Duplicate (paste = 10 px * paste number, duplicate = 10 px, cut = one undo step) + Core/Edit/SmartCopy.cs
// (copy name = lowest free base_NN). The system clipboard is never touched (in-memory store).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E28CopyPasteE2ETests
{
    private sealed class MemoryStore : IClipboardStore
    {
        public string? Text { get; private set; }
        public void SetText(string text) => Text = text;
        public string? GetText() => Text;
    }

    private sealed record Ctx(UiSession Ui, EditorWindow W, MemoryStore Clip, List<string> Said, string Dir);

    private sealed record Item(string Id, string Kind, string Title, int X, int Y, string Size, string? Text);

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E28"), name);
    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    // A real click re-queries command state through WPF input processing; peers produce no input, so ask for it.
    private static void Settle(Window w)
    {
        Drain(w);
        CommandManager.InvalidateRequerySuggested();
        Drain(w);
    }

    private static void Do(Ctx c, Action work) => c.Ui.Invoke(() => { work(); Settle(c.W); return true; });

    private static Item[] Items(Ctx c, EditorWindow? window = null) => c.Ui.Invoke(() =>
        (window ?? c.W).Document!.Elements.Select(e => new Item(e.Id, e.Kind, e.Title, e.X, e.Y,
            string.Join("x", new[] { "Width", "Height", "Diameter" }.Select(p => e.GetType().GetProperty(p)?.GetValue(e)?.ToString())),
            (e as OpenLabelElement)?.Text)).ToArray());

    private static string[] Selected(Ctx c) => c.Ui.Invoke(() => c.W.Document!.Selection.Ids.OrderBy(i => i, StringComparer.Ordinal).ToArray());
    private static int Depth(Ctx c) => c.Ui.Invoke(() => c.W.Document!.History.UndoDepth);

    private static string[] SelectedRows(Ctx c) => c.Ui.Invoke(() =>
        ((ListBox)EditorE2EKit.FindById(c.W, "Edt.Layers")!).SelectedItems.OfType<ListBoxItem>()
            .Select(i => (string)i.Tag).OrderBy(i => i, StringComparer.Ordinal).ToArray());

    // Selects layer rows through the ListBox (the row container has no standalone SelectionItem peer).
    private static void Pick(Ctx c, params string[] ids)
    {
        Do(c, () =>
        {
            var list = (ListBox)EditorE2EKit.FindById(c.W, "Edt.Layers")!;
            list.UnselectAll();
            foreach (var id in ids) list.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag == id).IsSelected = true;
        });
        Assert.Equal(ids.OrderBy(i => i, StringComparer.Ordinal).ToArray(), Selected(c));
    }

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    private static void InvokePeer(FrameworkElement el) =>
        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(el)!.GetPattern(PatternInterface.Invoke)).Invoke();

    // Opens the Edit flyout, runs work on the item, closes the flyout.
    private static T Flyout<T>(Ctx c, string item, Func<FrameworkElement, T> work) => c.Ui.Invoke(() =>
    {
        var toggle = (System.Windows.Controls.Primitives.ToggleButton)EditorE2EKit.FindById(c.W, "Edt.Tb.Edit")!;
        var peer = (IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(toggle)!.GetPattern(PatternInterface.Toggle);
        if (toggle.IsChecked != true) peer.Toggle();
        Settle(c.W);
        var result = work(FindLogical(c.W, "Edt.Tb.Edit." + item) ?? throw new InvalidOperationException(item));
        Settle(c.W);
        if (toggle.IsChecked == true) peer.Toggle();
        Drain(c.W);
        return result;
    });

    private static void Toolbar(Ctx c, string item) => Flyout(c, item, el => { InvokePeer(el); return true; });
    private static bool Enabled(Ctx c, string item) => Flyout(c, item, el => el.IsEnabled);

    private static void ContextMenuItem(Ctx c, string item) => Do(c, () =>
    {
        var menu = c.W.BuildCanvasContextMenu();
        var el = (FrameworkElement)(FindLogical(menu, "Edt.Ctx.Edit." + item) ?? throw new InvalidOperationException(item));
        Settle(c.W);
        InvokePeer(el);
    });

    private static void Undo(Ctx c) => EditorE2EKit.Invoke(c.Ui, c.W, "Edt.Undo");

    private static uint[] CanvasPixels(Ctx c, EditorWindow w, string name) => c.Ui.Invoke(() =>
    {
        Drain(w);
        var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using (var fs = File.Create(Shot(name))) enc.Save(fs);
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        var px = new uint[bgra.PixelWidth * bgra.PixelHeight];
        bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
        return px;
    });

    private static uint[] Evidence(Ctx c, string tag)
    {
        EditorE2EKit.CaptureWindowPng(c.Ui, c.W, Shot($"e28-{tag}-window.png"));
        return CanvasPixels(c, c.W, $"e28-{tag}-canvas.png");
    }

    // Editor over an in-memory clipboard, coloured background (needed to save), no modal can ever show.
    private static void WithEditor(Action<Ctx> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        var dir = EditorE2EKit.TempDir();
        try
        {
            var c = new Ctx(ui, w, new MemoryStore(), new List<string>(), dir);
            Do(c, () =>
            {
                w.ShowNoticeOverride = _ => { };
                w.SaveChoiceOverride = () => 0;
                w.UnsavedChoiceOverride = () => 2;
                var vm = EditorE2EKit.Vm(w);
                var field = vm.GetType().GetField("_clipboard", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(field);
                field!.SetValue(vm, new ClipboardService(c.Clip));
                vm.MessageRaised += (k, _) => c.Said.Add(k);
                vm.SetBackgroundColour("#FF123456");
            });
            body(c);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    private static Item Add(Ctx c, string key = "Add.Text")
    {
        var before = Items(c).Select(i => i.Id).ToHashSet();
        Do(c, () => EditorE2EKit.Vm(c.W).MenuCommands[key]!.Execute(null));
        return Assert.Single(Items(c), i => !before.Contains(i.Id));
    }

    private static Item AddNamed(Ctx c, string title)
    {
        var id = Add(c).Id;
        Do(c, () => EditorE2EKit.Vm(c.W).Rename(id, title));
        return Assert.Single(Items(c), i => i.Id == id);
    }

    private static void AssertOffsetCopy(Item source, Item copy, int offset)
    {
        Assert.NotEqual(source.Id, copy.Id);
        Assert.Equal((source.X + offset, source.Y + offset), (copy.X, copy.Y));
        Assert.Equal((source.Kind, source.Size, source.Text), (copy.Kind, copy.Size, copy.Text));
    }

    private static void AssertSavedAndReopened(Ctx c, string tag)
    {
        var path = Path.Combine(c.Dir, tag + ".otheme");
        var before = Items(c);
        EditorE2EKit.SaveTo(c.Ui, c.W, path);
        Assert.DoesNotContain("edt.msg.save.empty", c.Said);
        var (reopened, _) = EditorE2EKit.ReopenAndLoad(c.Ui, path);
        try
        {
            Assert.NotSame(c.W, reopened);
            Assert.Equal(before, Items(c, reopened));
            var saved = CanvasPixels(c, reopened, $"e28-{tag}-reopened-canvas.png");
            Assert.True(saved.Distinct().Count() > 1, "reopened canvas is blank");
            EditorE2EKit.CaptureWindowPng(c.Ui, reopened, Shot($"e28-{tag}-reopened-window.png"));
        }
        finally { EditorE2EKit.CloseAll(c.Ui, null, reopened); }
    }

    [Fact]
    public void E28_Empty_Selection_And_Empty_Clipboard_Disable_Commands_And_Change_Nothing() => WithEditor(c =>
    {
        Add(c);
        Do(c, () => c.W.Document!.Selection.Clear());
        Assert.Empty(Selected(c));
        var (items, depth) = (Items(c), Depth(c));

        foreach (var item in new[] { "Copy", "Cut", "Paste", "Duplicate" })
        {
            Assert.False(Enabled(c, item), item + " enabled");
            Assert.Throws<ElementNotEnabledException>(() => Toolbar(c, item));
        }

        Assert.Null(c.Clip.Text);
        Assert.Equal(items, Items(c));
        Assert.Equal(depth, Depth(c));
    });

    [Fact]
    public void E28_Copy_Fills_Clipboard_Without_Model_Or_Undo_Change() => WithEditor(c =>
    {
        var source = Add(c);
        Pick(c, source.Id);
        var (items, depth) = (Items(c), Depth(c));

        Toolbar(c, "Copy");

        using (var json = JsonDocument.Parse(c.Clip.Text!))
            Assert.Equal(source.Id, Assert.Single(json.RootElement.GetProperty("elements").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(items, Items(c));
        Assert.Equal(depth, Depth(c));
        Assert.Equal(new[] { source.Id }, Selected(c));
        Assert.Contains("edt.msg.copied", c.Said);
        Assert.True(Enabled(c, "Paste"));
        Evidence(c, "copy");
    });

    [Fact]
    public void E28_Paste_Twice_Offsets_10_Then_20_With_New_Ids_One_Undo_Step_Each_And_Survives_Reopen() => WithEditor(c =>
    {
        var source = AddNamed(c, "Clock_07");
        Pick(c, source.Id);
        Toolbar(c, "Copy");
        var depth = Depth(c);
        var before = Evidence(c, "paste-before");

        Toolbar(c, "Paste");

        var first = Assert.Single(Items(c), i => i.Id != source.Id);
        AssertOffsetCopy(source, first, 10);
        Assert.Equal("Clock_01", first.Title);
        Assert.Equal(depth + 1, Depth(c));
        Assert.Equal(new[] { first.Id }, Selected(c));
        Assert.Equal(new[] { first.Id }, SelectedRows(c));
        Assert.Contains("edt.msg.pasted", c.Said);

        Toolbar(c, "Paste");

        var second = Assert.Single(Items(c), i => i.Id != source.Id && i.Id != first.Id);
        AssertOffsetCopy(source, second, 20);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("Clock_02", second.Title);
        Assert.Equal(depth + 2, Depth(c));
        Assert.Equal(new[] { second.Id }, Selected(c));
        Assert.NotEqual(before, Evidence(c, "paste-twice"));

        Undo(c);
        Assert.Equal(new[] { source, first }, Items(c));
        Undo(c);
        Assert.Equal(new[] { source }, Items(c));
        Assert.Equal(depth, Depth(c));

        Toolbar(c, "Paste");
        Toolbar(c, "Paste");
        Assert.Equal(3, Items(c).Length);
        AssertSavedAndReopened(c, "paste");
    });

    [Fact]
    public void E28_Cut_Removes_In_One_Undo_Step_Then_Paste_Brings_It_Back_Offset_And_Survives_Reopen() => WithEditor(c =>
    {
        var other = Add(c, "Add.StatusBar");
        var source = Add(c);
        Pick(c, source.Id);
        var depth = Depth(c);

        Toolbar(c, "Cut");

        Assert.Equal(new[] { other }, Items(c));
        Assert.Empty(Selected(c));
        Assert.Empty(SelectedRows(c));
        Assert.Equal(depth + 1, Depth(c));
        Assert.Contains(source.Id, c.Clip.Text!);
        Assert.Contains("edt.msg.cut", c.Said);
        Evidence(c, "cut");

        Undo(c);
        Assert.Equal(source, Assert.Single(Items(c), i => i.Id == source.Id));
        Assert.Equal(depth, Depth(c));

        Pick(c, source.Id);
        Toolbar(c, "Cut");
        Toolbar(c, "Paste");

        // The source id is free after the cut, so only uniqueness applies to the pasted id.
        var pasted = Assert.Single(Items(c), i => i.Id != other.Id);
        Assert.Equal((source.X + 10, source.Y + 10), (pasted.X, pasted.Y));
        Assert.Equal((source.Kind, source.Size, source.Text), (pasted.Kind, pasted.Size, pasted.Text));
        Assert.Equal(new[] { pasted.Id }, Selected(c));
        Assert.Equal(depth + 2, Depth(c));
        Evidence(c, "cut-paste");
        AssertSavedAndReopened(c, "cut-paste");

        Undo(c);
        Assert.Equal(new[] { other }, Items(c));
        Undo(c);
        Assert.Equal(source, Assert.Single(Items(c), i => i.Id == source.Id));
        Assert.Equal(depth, Depth(c));
    });

    [Fact]
    public void E28_Duplicate_Offsets_10_With_New_Id_And_Name_One_Undo_Step_And_Survives_Reopen() => WithEditor(c =>
    {
        var source = AddNamed(c, "Clock_07");
        Pick(c, source.Id);
        var depth = Depth(c);

        Toolbar(c, "Duplicate");

        var copy = Assert.Single(Items(c), i => i.Id != source.Id);
        AssertOffsetCopy(source, copy, 10);
        Assert.Equal("Clock_01", copy.Title);
        Assert.Equal(depth + 1, Depth(c));
        Assert.Equal(new[] { copy.Id }, Selected(c));
        Assert.Equal(new[] { copy.Id }, SelectedRows(c));
        Assert.Null(c.Clip.Text);
        Assert.Contains("edt.msg.duplicated", c.Said);
        Evidence(c, "duplicate");

        Undo(c);
        Assert.Equal(new[] { source }, Items(c));
        Assert.Equal(depth, Depth(c));

        Pick(c, source.Id);
        Toolbar(c, "Duplicate");
        AssertSavedAndReopened(c, "duplicate");
    });

    [Fact]
    public void E28_Duplicate_MultiSelection_Is_One_Undo_Step_With_Distinct_Ids() => WithEditor(c =>
    {
        var bar = Add(c, "Add.StatusBar");
        var text = Add(c);
        Pick(c, bar.Id, text.Id);
        var (items, depth) = (Items(c), Depth(c));

        Toolbar(c, "Duplicate");

        var copies = Items(c).Where(i => i.Id != bar.Id && i.Id != text.Id).ToArray();
        Assert.Equal(2, copies.Length);
        Assert.Equal(4, Items(c).Select(i => i.Id).Distinct().Count());
        AssertOffsetCopy(bar, Assert.Single(copies, i => i.Kind == bar.Kind), 10);
        AssertOffsetCopy(text, Assert.Single(copies, i => i.Kind == text.Kind), 10);
        Assert.Equal(copies.Select(i => i.Id).OrderBy(i => i, StringComparer.Ordinal).ToArray(), Selected(c));
        Assert.Equal(depth + 1, Depth(c));
        Evidence(c, "duplicate-multi");

        Undo(c);
        Assert.Equal(items, Items(c));
        Assert.Equal(depth, Depth(c));
    });

    [Fact]
    public void E28_CanvasContextMenu_Copy_Paste_Duplicate_Cut_Act_Like_Toolbar() => WithEditor(c =>
    {
        var source = Add(c);
        Pick(c, source.Id);
        var depth = Depth(c);

        ContextMenuItem(c, "Copy");
        Assert.NotNull(c.Clip.Text);
        Assert.Equal(depth, Depth(c));

        ContextMenuItem(c, "Paste");
        var pasted = Assert.Single(Items(c), i => i.Id != source.Id);
        AssertOffsetCopy(source, pasted, 10);
        Assert.Equal(depth + 1, Depth(c));

        Pick(c, source.Id);
        ContextMenuItem(c, "Duplicate");
        var dup = Assert.Single(Items(c), i => i.Id != source.Id && i.Id != pasted.Id);
        AssertOffsetCopy(source, dup, 10);
        Assert.Equal(depth + 2, Depth(c));

        Pick(c, dup.Id);
        ContextMenuItem(c, "Cut");
        Assert.DoesNotContain(Items(c), i => i.Id == dup.Id);
        Assert.Equal(depth + 3, Depth(c));
        Evidence(c, "context");
    });

    // S15 E2: an element without a title is copied under its display name (OLD SmartCopy.EffectiveName), not "_01".
    [Theory]
    [InlineData("Duplicate")]
    [InlineData("Paste")]
    public void E28_Copy_Of_Unnamed_Element_Is_Named_After_Its_Display_Name(string route) => WithEditor(c =>
    {
        var source = Add(c);
        Assert.True(string.IsNullOrWhiteSpace(source.Title), "fixture: Add.Text element is expected to be unnamed");
        Pick(c, source.Id);
        if (route == "Paste") Toolbar(c, "Copy");

        Toolbar(c, route);

        var copy = Assert.Single(Items(c), i => i.Id != source.Id);
        Assert.Matches("^[^_].*_01$", copy.Title);
    });
}
