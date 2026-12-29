// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T530 (S50 E20): Background > Image and Background > Adjust through the real EditorWindow via peers.
// OLD behaviour: ThemeStudio MainViewModel.Background.cs SetBackground("image") (bad file -> msg.imgfail with the
// file name, adjust cancel = abort, one undo step, msg.bgset); MainViewModel.Adjust.cs ReAdjustImage (re-fit from
// the original file, cancel = no change). The real ImgAdjustDialog bakes the PNG (never shown).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E20BgImageAdjustE2ETests
{
    private const uint Red = 0xFFFF0000;
    private const uint Blue = 0xFF0000FF;

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Blank() => new(new OpenThemeDocument
    {
        Name = "E2E20",
        Canvas = new OpenCanvas { Width = 320, Height = 240 },
    }, new FixedClock());

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E20"), name);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static int Count(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Elements.Count);
    private static int AssetCount(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Model.Assets.Count);
    private static OpenImageElement Background(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => Assert.IsType<OpenImageElement>(w.Document!.Elements[0]));
    private static byte[] Asset(UiSession ui, EditorWindow w, string name) => ui.Invoke(() => w.Document!.Model.Assets[name]);

    // Top half red, bottom half blue, square: cover-fit on 320x240 crops it, Stretch shows all of it.
    private static byte[] TwoTonePng()
    {
        var px = Enumerable.Range(0, 64 * 64).Select(i => i < 64 * 32 ? Red : Blue).ToArray();
        var bmp = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, px, 64 * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static (int Width, int Height, uint[] Pixels) Decode(byte[] png)
    {
        using var ms = new MemoryStream(png);
        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var px = new uint[bgra.PixelWidth * bgra.PixelHeight];
        bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
        return (bgra.PixelWidth, bgra.PixelHeight, px);
    }

    private static string WriteFile(string dir, string name, byte[] bytes)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    private static void Press(DependencyObject root, string id)
    {
        var el = (UIElement)(FindLogical(root, id) ?? throw new InvalidOperationException(id));
        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(el)!.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    // Presses the given buttons of the real, never shown ImgAdjustDialog and returns its result.
    private static byte[]? DriveDialog(BitmapSource src, int width, int height, string[] buttons)
    {
        var dlg = new ImgAdjustDialog(src, width, height);
        foreach (var button in buttons) Press(dlg, "Edt.Dlg.ImgAdjust." + button);
        return dlg.Result == true ? dlg.PngBytes : null;
    }

    private sealed class Probe
    {
        public int Picks;
        public string? Path;
        public string[] Buttons = { "Apply" };
        public readonly List<(int SourceWidth, int SourceHeight, int Width, int Height)> Adjusts = new();
    }

    // Every modal path is replaced, so that no dialog can ever block the run.
    private static Probe Seams(UiSession ui, EditorWindow w, string? path)
    {
        var probe = new Probe { Path = path };
        ui.Invoke(() =>
        {
            w.PickImageOverride = () => { probe.Picks++; return probe.Path; };
            w.AdjustOverride = (src, width, height) =>
            {
                probe.Adjusts.Add((src.PixelWidth, src.PixelHeight, width, height));
                return DriveDialog(src, width, height, probe.Buttons);
            };
            w.ShowNoticeOverride = _ => { };
            return true;
        });
        return probe;
    }

    private static void Drain(EditorWindow w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    // Toolbar: open the Background flyout, then invoke the item.
    private static void BackgroundMenu(UiSession ui, EditorWindow w, string item)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Background");
        ui.Invoke(() =>
        {
            Drain(w);
            Press(w, "Edt.Tb.Background." + item);
            Drain(w);
            return true;
        });
    }

    private static void Menu(UiSession ui, EditorWindow w, string command) =>
        ui.Invoke(() => { EditorE2EKit.Vm(w).MenuCommands[command]!.Execute(null); Drain(w); return true; });

    private static string Message(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            Drain(w);
            return (EditorE2EKit.FindById(w, "Edt.Status.Message") as TextBlock)?.Text ?? "";
        });

    // Native 1:1 canvas bitmap pixels; also written as PNG evidence.
    private static uint[] Canvas(UiSession ui, EditorWindow w, string name) =>
        ui.Invoke(() =>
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

    private static void WithEditor(Action<UiSession, EditorWindow, string> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Blank());
        var dir = EditorE2EKit.TempDir();
        try { body(ui, w, dir); }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    [Fact]
    public void E20_Background_Image_Sets_Baked_Theme_Sized_One_Undo_Step() => WithEditor((ui, w, dir) =>
    {
        var probe = Seams(ui, w, WriteFile(dir, "pic.png", TwoTonePng()));
        Assert.NotNull(ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
        Assert.False(ui.Invoke(() => EditorE2EKit.Vm(w).MenuCommands["Background.Adjust"]!.CanExecute(null)));
        var d0 = UndoDepth(ui, w);

        BackgroundMenu(ui, w, "Image");
        var canvas = Canvas(ui, w, "E20-canvas-set.png");
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E20-after-set.png"));

        Assert.Equal(1, probe.Picks);
        Assert.Equal((64, 64, 320, 240), Assert.Single(probe.Adjusts));
        Assert.Equal(1, Count(ui, w));
        var bg = Background(ui, w);
        Assert.Equal((0, 0, 320, 240), ((int)bg.X, (int)bg.Y, (int)bg.Width, (int)bg.Height));
        var baked = Decode(Asset(ui, w, bg.Source));
        Assert.Equal((320, 240), (baked.Width, baked.Height));
        Assert.Contains(Red, canvas);
        Assert.Equal(d0 + 1, UndoDepth(ui, w));
        Assert.Equal("Background image set", Message(ui, w)); // old msg.bgset wording: "Background set"
        Assert.Null(ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
        Menu(ui, w, "History.Undo");
        Assert.Equal(0, Count(ui, w));
    });

    [Fact]
    public void E20_Adjust_ReBakes_Background_From_Original_One_Undo_Step() => WithEditor((ui, w, dir) =>
    {
        var probe = Seams(ui, w, WriteFile(dir, "pic.png", TwoTonePng()));
        BackgroundMenu(ui, w, "Image");
        var first = Asset(ui, w, Background(ui, w).Source);
        var before = Canvas(ui, w, "E20-canvas-fit.png");
        var d0 = UndoDepth(ui, w);

        probe.Buttons = new[] { "Stretch", "Apply" };
        BackgroundMenu(ui, w, "Adjust");
        var after = Canvas(ui, w, "E20-canvas-adjusted.png");
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E20-after-adjust.png"));

        Assert.Equal(1, probe.Picks);
        Assert.Equal(2, probe.Adjusts.Count);
        Assert.Equal((64, 64, 320, 240), probe.Adjusts[1]); // the original file, not the baked 320x240 asset
        Assert.Equal(1, Count(ui, w));
        var second = Asset(ui, w, Background(ui, w).Source);
        Assert.NotEqual(first, second);
        var baked = Decode(second);
        Assert.Equal((320, 240), (baked.Width, baked.Height));
        Assert.Contains(Blue, baked.Pixels);
        Assert.NotEqual(before, after);
        Assert.Equal(d0 + 1, UndoDepth(ui, w));
        Menu(ui, w, "History.Undo");
        Assert.Equal(first, Asset(ui, w, Background(ui, w).Source));
    });

    [Fact]
    public void E20_Adjust_Cancel_Changes_Nothing() => WithEditor((ui, w, dir) =>
    {
        var probe = Seams(ui, w, WriteFile(dir, "pic.png", TwoTonePng()));
        BackgroundMenu(ui, w, "Image");
        var source = Background(ui, w).Source;
        int d0 = UndoDepth(ui, w), a0 = AssetCount(ui, w);
        var message = Message(ui, w);

        probe.Buttons = new[] { "Stretch", "Cancel" };
        BackgroundMenu(ui, w, "Adjust");

        Assert.Equal(2, probe.Adjusts.Count);
        Assert.Equal(source, Background(ui, w).Source);
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Equal(a0, AssetCount(ui, w));
        Assert.Equal(message, Message(ui, w));
    });

    [Fact]
    public void E20_Picker_Cancel_And_Adjust_Cancel_On_Pick_Change_Nothing() => WithEditor((ui, w, dir) =>
    {
        var probe = Seams(ui, w, null);
        var d0 = UndoDepth(ui, w);
        var message = Message(ui, w);

        BackgroundMenu(ui, w, "Image");
        Assert.Equal(1, probe.Picks);
        Assert.Empty(probe.Adjusts);

        probe.Path = WriteFile(dir, "pic.png", TwoTonePng());
        probe.Buttons = new[] { "Cancel" };
        BackgroundMenu(ui, w, "Image");

        Assert.Single(probe.Adjusts);
        Assert.Equal(0, Count(ui, w));
        Assert.Equal(0, AssetCount(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Equal(message, Message(ui, w));
    });

    [Fact]
    public void E20_Bad_Image_Shows_Msg_With_File_Name_And_Leaves_Model() => WithEditor((ui, w, dir) =>
    {
        var probe = Seams(ui, w, WriteFile(dir, "bad.png", new byte[] { 1, 2, 3, 4, 5 }));
        var d0 = UndoDepth(ui, w);

        BackgroundMenu(ui, w, "Image");
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E20-badfile.png"));

        Assert.Empty(probe.Adjusts);
        Assert.Equal(0, Count(ui, w));
        Assert.Equal(0, AssetCount(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Contains("bad.png", Message(ui, w));
    });

    [Fact]
    public void E20_Unreadable_File_Shows_Msg_And_Does_Not_Throw() => WithEditor((ui, w, dir) =>
    {
        Seams(ui, w, Path.Combine(dir, "gone.png")); // picked file no longer exists
        var d0 = UndoDepth(ui, w);

        // Command executed directly: a throw stays catchable here instead of killing the dispatcher.
        var error = Record.Exception(() => Menu(ui, w, "Background.Image"));

        Assert.Null(error);
        Assert.Equal(0, Count(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Contains("gone.png", Message(ui, w));
    });

    [Fact]
    public void E20_Save_Reopen_Keeps_Background_Bytes() => WithEditor((ui, w, dir) =>
    {
        var probe = Seams(ui, w, WriteFile(dir, "pic.png", TwoTonePng()));
        BackgroundMenu(ui, w, "Image");
        probe.Buttons = new[] { "Stretch", "Apply" };
        BackgroundMenu(ui, w, "Adjust");
        var before = Background(ui, w);
        var bytes = Asset(ui, w, before.Source);
        var canvas = Canvas(ui, w, "E20-canvas-before-save.png");

        var saved = Path.Combine(dir, "e20.otheme");
        EditorE2EKit.SaveTo(ui, w, saved);
        var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, saved);
        try
        {
            var after = Assert.IsType<OpenImageElement>(ui.Invoke(() => Assert.Single(doc2.Elements)));
            Assert.Equal((before.Id, before.Source, before.X, before.Y, before.Width, before.Height),
                (after.Id, after.Source, after.X, after.Y, after.Width, after.Height));
            Assert.Equal(bytes, ui.Invoke(() => doc2.Model.Assets[after.Source]));
            Assert.Equal(canvas, Canvas(ui, w2, "E20-reopen-canvas.png"));
            EditorE2EKit.CaptureWindowPng(ui, w2, Shot("E20-reopen.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, null, w2); }
    });
}
