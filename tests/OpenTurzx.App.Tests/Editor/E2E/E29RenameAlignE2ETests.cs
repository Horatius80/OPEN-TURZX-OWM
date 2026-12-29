// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T539 (S50 E29): rename layer through the real text prompt dialog, and the multi-align panel.
// S: title applied on OK, kept on Cancel; align Left sets equal x. F: reopen -> title/x equal.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E29RenameAlignE2ETests
{
    private const string DialogId = "Edt.Dlg.TextPrompt";

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
    }

    // Class handler cannot be unregistered: registered once; it no-ops unless a test installed a hook.
    private static volatile Action<Window>? _dialogHook;
    private static int _handlerRegistered;

    private static void EnsureDialogHandler()
    {
        if (Interlocked.Exchange(ref _handlerRegistered, 1) == 1) return;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            var hook = _dialogHook;
            if (hook is null || sender is not Window w || AutomationProperties.GetAutomationId(w) != DialogId) return;
            w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => hook(w)));
        }));
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E29"), name);
    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static string?[] Titles(UiSession ui, EditorDocument d) => ui.Invoke(() => d.Elements.Select(e => e.Title).ToArray());
    private static double[] Xs(UiSession ui, EditorDocument d) => ui.Invoke(() => d.Elements.Select(e => (double)e.X).ToArray());
    private static double[] Ys(UiSession ui, EditorDocument d) => ui.Invoke(() => d.Elements.Select(e => (double)e.Y).ToArray());

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    private sealed record Ctx(UiSession Ui, EditorWindow W, EditorDocument Doc, string[] Ids, string Dir, List<string> Said);

    // Three labels at x = 10, 80, 150 on an opaque background; every modal seam is set before any action.
    private static void WithEditor(Action<Ctx> body)
    {
        using var ui = new UiSession();
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new Clock());
        var list = new List<OpenElement>();
        for (var i = 0; i < 3; i++)
        {
            var el = ElementFactory.Create(doc, "label")!;
            el.X = 10 + i * 70; el.Y = 20 + i * 50; ((OpenLabelElement)el).Width = 40 + i * 10;
            list.Add(el);
            doc.Model.Elements = list;
        }
        doc.Model.Background = "#FF202020";
        var (w, opener) = EditorE2EKit.OpenEditor(ui, doc);
        var dir = EditorE2EKit.TempDir();
        var said = new List<string>();
        try
        {
            var ids = ui.Invoke(() =>
            {
                w.ShowNoticeOverride = _ => { };
                w.SaveChoiceOverride = () => 0;
                w.UnsavedChoiceOverride = () => 2; // discard on close
                EditorE2EKit.Vm(w).MessageRaised += (k, _) => said.Add(k);
                return doc.Elements.Select(e => e.Id).ToArray();
            });
            Assert.Equal(3, ids.Distinct().Count());
            body(new Ctx(ui, w, doc, ids, dir, said));
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    // Multi-select cannot be done reliably through peers: same seam as T50.
    private static void Select(Ctx c, params string[] ids) => c.Ui.Invoke(() =>
    {
        c.Doc.Selection.Clear();
        foreach (var id in ids) c.Doc.Selection.Toggle(id);
        typeof(EditorWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(c.W, null);
        Drain(c.W);
        return true;
    });

    // Toolbar Edit flyout -> Rename; the modal dialog runs inside the drain and is driven by the hook.
    // Returns how many times the dialog appeared and the initial text of its box.
    private static (int Shown, string? Initial) Rename(Ctx c, string text, string button)
    {
        EnsureDialogHandler();
        var shown = 0;
        string? initial = null;
        Exception? failure = null;
        _dialogHook = dlg =>
        {
            shown++;
            try
            {
                initial = ((TextBox)EditorE2EKit.FindById(dlg, DialogId + ".Text")!).Text;
                EditorE2EKit.SetValue(c.Ui, dlg, DialogId + ".Text", text);
                var btn = (Button)EditorE2EKit.FindById(dlg, DialogId + "." + button)!;
                // WPF Button peer Invoke is deferred; raise Click directly while the modal loop runs.
                btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            catch (Exception ex) { failure = ex; }
            finally { if (dlg.IsLoaded) dlg.Close(); }
        };
        try
        {
            EditorE2EKit.Toggle(c.Ui, c.W, "Edt.Tb.Edit");
            c.Ui.Invoke(() =>
            {
                Drain(c.W);
                var el = (UIElement)(FindLogical(c.W, "Edt.Tb.Edit.Rename") ?? throw new InvalidOperationException("Rename item"));
                ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(el)!.GetPattern(PatternInterface.Invoke)).Invoke();
                Drain(c.W);
                return true;
            });
        }
        finally { _dialogHook = null; }
        Assert.Null(failure);
        return (shown, initial);
    }

    private static void Capture(Ctx c, EditorWindow w, string tag)
    {
        c.Ui.Invoke(() =>
        {
            Drain(w);
            var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
            Assert.Equal((320, 240), (src.PixelWidth, src.PixelHeight));
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var fs = File.Create(Shot($"e29-{tag}-canvas.png"));
            enc.Save(fs);
            return true;
        });
        EditorE2EKit.CaptureWindowPng(c.Ui, w, Shot($"e29-{tag}-window.png"));
    }

    private static void SaveReopenAndCompare(Ctx c, string tag)
    {
        var titles = Titles(c.Ui, c.Doc);
        var xs = Xs(c.Ui, c.Doc);
        var ys = Ys(c.Ui, c.Doc);
        var path = Path.Combine(c.Dir, tag + ".otheme");
        EditorE2EKit.SaveTo(c.Ui, c.W, path);

        var (reopened, doc) = EditorE2EKit.ReopenAndLoad(c.Ui, path);
        try
        {
            Assert.NotSame(c.W, reopened);
            c.Ui.Invoke(() => { reopened.UnsavedChoiceOverride = () => 2; return true; });
            Assert.Equal(titles, Titles(c.Ui, doc));
            Assert.Equal(xs, Xs(c.Ui, doc));
            Assert.Equal(ys, Ys(c.Ui, doc));
            Capture(c, reopened, tag + "-reopened");
        }
        finally { EditorE2EKit.CloseAll(c.Ui, null, reopened); }
    }

    [Fact]
    public void E29_Rename_Ok_Applies_Title_One_Undo_Step_And_Survives_Reopen() => WithEditor(c =>
    {
        Select(c, c.Ids[1]);
        var before = Titles(c.Ui, c.Doc);
        var depth = UndoDepth(c.Ui, c.W);

        var (shown, initial) = Rename(c, "NewTitle", "Ok");

        Assert.Equal(1, shown);
        Assert.Equal(before[1] ?? c.Ids[1], initial);
        Assert.Equal(new[] { before[0], "NewTitle", before[2] }, Titles(c.Ui, c.Doc));
        Assert.Equal(depth + 1, UndoDepth(c.Ui, c.W));
        Assert.Contains("edt.msg.renamed", c.Said);
        Capture(c, c.W, "rename-ok");
        SaveReopenAndCompare(c, "rename-ok");
    });

    [Theory]
    [InlineData("Discarded", "Cancel")]
    [InlineData("", "Ok")]
    [InlineData("   ", "Ok")]
    public void E29_Rename_Cancel_Or_Blank_Keeps_Title_And_Undo(string text, string button) => WithEditor(c =>
    {
        Select(c, c.Ids[1]);
        Assert.Equal(1, Rename(c, "Kept", "Ok").Shown);
        var before = Titles(c.Ui, c.Doc);
        var depth = UndoDepth(c.Ui, c.W);
        c.Said.Clear();

        var (shown, initial) = Rename(c, text, button);

        Assert.Equal(1, shown);
        Assert.Equal("Kept", initial);
        Assert.Equal(before, Titles(c.Ui, c.Doc));
        Assert.Equal("Kept", before[1]);
        Assert.Equal(depth, UndoDepth(c.Ui, c.W));
        Assert.DoesNotContain("edt.msg.renamed", c.Said);
        SaveReopenAndCompare(c, "rename-kept");
    });

    [Fact]
    public void E29_Rename_Without_Selection_Shows_No_Dialog() => WithEditor(c =>
    {
        Select(c);
        var before = Titles(c.Ui, c.Doc);
        var depth = UndoDepth(c.Ui, c.W);
        EnsureDialogHandler();
        var shown = 0;
        _dialogHook = dlg => { shown++; dlg.Close(); };
        try
        {
            c.Ui.Invoke(() =>
            {
                var cmd = EditorE2EKit.Vm(c.W).MenuCommands["Edit.Rename"]!;
                Assert.False(cmd.CanExecute(null));
                cmd.Execute(null); // the window-side guard must also hold
                Drain(c.W);
                return true;
            });
        }
        finally { _dialogHook = null; }
        Assert.Equal(0, shown);
        Assert.Equal(before, Titles(c.Ui, c.Doc));
        Assert.Equal(depth, UndoDepth(c.Ui, c.W));
    });

    [Theory]
    [InlineData(2, "align2")]
    [InlineData(3, "align3")]
    public void E29_Align_Left_Sets_Equal_X_One_Undo_Step_And_Survives_Reopen(int count, string tag) => WithEditor(c =>
    {
        Assert.Equal(new double[] { 10, 80, 150 }, Xs(c.Ui, c.Doc));
        var ys = Ys(c.Ui, c.Doc);
        Select(c, c.Ids.Skip(3 - count).ToArray());
        Assert.True(c.Ui.Invoke(() => EditorE2EKit.FindById(c.W, "Edt.Multi.Panel")!.IsVisible));
        var depth = UndoDepth(c.Ui, c.W);

        EditorE2EKit.Invoke(c.Ui, c.W, "Edt.Multi.Align.Left");

        // 2 selected = the last two (min x 80, first label untouched); 3 selected = min x 10.
        var expected = count == 2 ? new double[] { 10, 80, 80 } : new double[] { 10, 10, 10 };
        Assert.Equal(expected, Xs(c.Ui, c.Doc));
        Assert.Equal(ys, Ys(c.Ui, c.Doc));
        Assert.Equal(depth + 1, UndoDepth(c.Ui, c.W));
        Assert.Contains("edt.msg.arranged", c.Said);
        Capture(c, c.W, tag);
        SaveReopenAndCompare(c, tag);
    });

    [Fact]
    public void E29_Single_Selection_Hides_Multi_Align_Panel() => WithEditor(c =>
    {
        Select(c, c.Ids[0], c.Ids[1]);
        Assert.True(c.Ui.Invoke(() => EditorE2EKit.FindById(c.W, "Edt.Multi.Panel")!.IsVisible));

        Select(c, c.Ids[0]);

        Assert.False(c.Ui.Invoke(() => EditorE2EKit.FindById(c.W, "Edt.Multi.Panel")!.IsVisible));
    });
}
