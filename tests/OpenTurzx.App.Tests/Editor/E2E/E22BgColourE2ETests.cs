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
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T532 (S50 E22): Background > Colour / Transparent through the real EditorWindow and its real colour dialog.
// OLD behaviour: ThemeStudio MainViewModel.Background.cs SetBackground("color"|"transparent") + BgColorDialog
// (OK applies, Cancel changes nothing, Transparent button = ARGB 0). S15 2.1: chosen colour has alpha forced FF.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E22BgColourE2ETests
{
    private const string DialogId = "Edt.Dlg.BgColor";
    private const uint Chosen = 0xFF123456;
    private const uint Black = 0xFF000000;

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

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E22"), name);
    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static string Background(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Model.Background);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    // Toolbar: open the Background flyout, then invoke the item (a modal dialog runs inside the drain).
    private static void BackgroundMenu(UiSession ui, EditorWindow w, string item)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Background");
        ui.Invoke(() =>
        {
            Drain(w);
            var el = (UIElement)(FindLogical(w, "Edt.Tb.Background." + item) ?? throw new InvalidOperationException(item));
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(el)!.GetPattern(PatternInterface.Invoke)).Invoke();
            Drain(w);
            return true;
        });
    }

    // Drives the real BgColorDialog: optionally sets its picker, then clicks a button. The dialog is always closed.
    private static void ColourDialog(UiSession ui, EditorWindow w, Color? pick, string button)
    {
        EnsureDialogHandler();
        var shown = 0;
        _dialogHook = dlg =>
        {
            shown++;
            try
            {
                if (pick is { } colour)
                {
                    var picker = dlg.GetType().GetField("_picker", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dlg)!;
                    picker.GetType().GetProperty("Value")!.SetValue(picker, colour);
                }
                var btn = (Button)(FindLogical(dlg, DialogId + "." + button) ?? throw new InvalidOperationException(button));
                // WPF Button peer Invoke is deferred; raise Click directly while the modal loop runs.
                btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            finally { if (dlg.IsLoaded) dlg.Close(); }
        };
        try { BackgroundMenu(ui, w, "Colour"); }
        finally { _dialogHook = null; }
        Assert.Equal(1, shown);
    }

    // Asserts that the whole native canvas bitmap is one colour (withElement: the four corners, outside the
    // element); also writes it as PNG evidence.
    private static void AssertCanvas(UiSession ui, EditorWindow w, uint expected, string name, bool withElement = false)
    {
        var (width, height, pixels) = ui.Invoke(() =>
        {
            Drain(w);
            var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using (var fs = File.Create(Shot(name))) enc.Save(fs);
            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            var px = new uint[bgra.PixelWidth * bgra.PixelHeight];
            bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
            return (bgra.PixelWidth, bgra.PixelHeight, px);
        });
        Assert.Equal((320, 240), (width, height));
        if (withElement)
            Assert.All(new[] { 0, width - 1, (height - 1) * width, height * width - 1 }, i => Assert.Equal(expected, pixels[i]));
        else
            Assert.Equal(new[] { expected }, pixels.Distinct().ToArray());
    }

    private static void WithEditor(Action<UiSession, EditorWindow, string> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        var dir = EditorE2EKit.TempDir();
        try { body(ui, w, dir); }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    // Save -> read the file -> reopen in a fresh EditorWindow -> compare model and canvas.
    private static void AssertSavedAndReopened(UiSession ui, EditorWindow w, string dir, string background, uint canvas, string tag)
    {
        var path = Path.Combine(dir, tag + ".otheme");
        var said = new List<string>();
        ui.Invoke(() =>
        {
            // An element-less theme is refused with a modal notice (E02_ColourOnly_Save_IsRefused, T534):
            // add one element, and never let a notice block the run.
            w.ShowNoticeOverride = _ => { };
            var vm = EditorE2EKit.Vm(w);
            vm.MessageRaised += (k, _) => said.Add(k);
            vm.MenuCommands["Add.Text"]!.Execute(null);
            Drain(w);
            return true;
        });
        Assert.Single(ui.Invoke(() => w.Document!.Model.Elements.ToArray()));
        EditorE2EKit.SaveTo(ui, w, path);
        Assert.DoesNotContain("edt.msg.save.empty", said);
        Assert.True(File.Exists(path), "save refused: " + string.Join(",", said));
        using (var fs = File.OpenRead(path)) Assert.Equal(background, OpenThemeLoader.Load(fs).Background);

        var (reopened, doc) = EditorE2EKit.ReopenAndLoad(ui, path);
        try
        {
            Assert.NotSame(w, reopened);
            Assert.Equal(background, ui.Invoke(() => doc.Model.Background));
            Assert.Single(ui.Invoke(() => doc.Model.Elements.ToArray()));
            AssertCanvas(ui, reopened, canvas, $"e22-{tag}-reopened-canvas.png", withElement: true);
            EditorE2EKit.CaptureWindowPng(ui, reopened, Shot($"e22-{tag}-reopened-window.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, null, reopened); }
    }

    // Picker alpha is dropped on purpose: S15 2.1 "chosen colour (alpha forced FF)".
    [Theory]
    [InlineData(0xFF, "opaque")]
    [InlineData(0x80, "half-alpha")]
    public void E22_Colour_Ok_Applies_Opaque_Colour_One_Undo_Step_And_Survives_Reopen(int alpha, string tag) => WithEditor((ui, w, dir) =>
    {
        Assert.Equal("#000000", Background(ui, w));
        var depth = UndoDepth(ui, w);

        ColourDialog(ui, w, Color.FromArgb((byte)alpha, 0x12, 0x34, 0x56), "Ok");

        Assert.Equal("#FF123456", Background(ui, w));
        Assert.Equal(depth + 1, UndoDepth(ui, w));
        AssertCanvas(ui, w, Chosen, $"e22-{tag}-canvas.png");
        EditorE2EKit.CaptureWindowPng(ui, w, Shot($"e22-{tag}-window.png"));
        AssertSavedAndReopened(ui, w, dir, "#FF123456", Chosen, tag);
    });

    [Fact]
    public void E22_Colour_Cancel_Leaves_Background_And_Undo_Unchanged() => WithEditor((ui, w, dir) =>
    {
        ColourDialog(ui, w, Color.FromArgb(0xFF, 0x12, 0x34, 0x56), "Ok");
        var depth = UndoDepth(ui, w);

        ColourDialog(ui, w, Color.FromArgb(0xFF, 0xAB, 0xCD, 0xEF), "Cancel");

        Assert.Equal("#FF123456", Background(ui, w));
        Assert.Equal(depth, UndoDepth(ui, w));
        AssertCanvas(ui, w, Chosen, "e22-cancel-canvas.png");
    });

    // Three routes to transparent: dialog button, OK with a fully transparent pick, toolbar item.
    [Theory]
    [InlineData("dialog-button")]
    [InlineData("ok-alpha-zero")]
    [InlineData("toolbar-item")]
    public void E22_Transparent_Sets_Zero_Argb_One_Undo_Step_And_Survives_Reopen(string route) => WithEditor((ui, w, dir) =>
    {
        ColourDialog(ui, w, Color.FromArgb(0xFF, 0x12, 0x34, 0x56), "Ok");
        var depth = UndoDepth(ui, w);

        if (route == "dialog-button") ColourDialog(ui, w, null, "Transparent");
        else if (route == "ok-alpha-zero") ColourDialog(ui, w, Color.FromArgb(0, 0x12, 0x34, 0x56), "Ok");
        else BackgroundMenu(ui, w, "Transparent");

        Assert.Equal("#00000000", Background(ui, w));
        Assert.Equal(depth + 1, UndoDepth(ui, w));
        AssertCanvas(ui, w, Black, $"e22-{route}-canvas.png"); // S03: background alpha ignored, black frame
        EditorE2EKit.CaptureWindowPng(ui, w, Shot($"e22-{route}-window.png"));
        AssertSavedAndReopened(ui, w, dir, "#00000000", Black, route);
    });
}
