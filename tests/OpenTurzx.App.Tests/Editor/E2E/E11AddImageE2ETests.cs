// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T521 (S50 E11): Add > Image through the real EditorWindow via peers.
// OLD behaviour: ThemeStudio MainViewModel.Items.cs:239-262 AddItem("Image"): pick a file (cancel = nothing);
// unreadable file -> msg.imgfail, no model change; layer keeps the file name; on an empty theme the
// image is fitted as background (cancel = abort). S: state. F: save -> reopen keeps the asset bytes.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E11AddImageE2ETests
{
    private const uint Red = 0xFFFF0000;

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    // Fixture with a background colour so that File.SaveAs is not gated.
    private static EditorDocument Fixture() => new(new OpenThemeDocument
    {
        Name = "E2E11",
        Canvas = new OpenCanvas { Width = 320, Height = 240 },
        Background = "#FF101010",
    }, new FixedClock());

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E11"), name);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static int Count(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Elements.Count);
    private static OpenImageElement[] Images(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => w.Document!.Elements.OfType<OpenImageElement>().ToArray());

    private static byte[] RedPng(int width, int height)
    {
        var px = Enumerable.Repeat(Red, width * height).ToArray();
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, px, width * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static string WriteFile(string dir, string name, byte[] bytes)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // Both seams are always set, so that no modal dialog can ever block the run.
    private static void Seams(UiSession ui, EditorWindow w, Func<string?> pick, Func<byte[]?>? adjust = null) =>
        ui.Invoke(() =>
        {
            w.PickImageOverride = pick;
            w.AdjustOverride = (_, _, _) => adjust?.Invoke();
            w.ShowNoticeOverride = _ => { };
            return true;
        });

    private static void AddImage(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Add");
        ui.Invoke(() =>
        {
            var item = (UIElement)(FindLogical(w, "Edt.Tb.Add.Image") ?? throw new InvalidOperationException("Edt.Tb.Add.Image"));
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(item)!.GetPattern(PatternInterface.Invoke)).Invoke();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static void Menu(UiSession ui, EditorWindow w, string command) =>
        ui.Invoke(() => { EditorE2EKit.Vm(w).MenuCommands[command]!.Execute(null); return true; });

    private static string Message(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return (EditorE2EKit.FindById(w, "Edt.Status.Message") as TextBlock)?.Text ?? "";
        });

    // Native 1:1 canvas bitmap pixels; also written as PNG evidence.
    private static uint[] Canvas(UiSession ui, EditorWindow w, string name) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using (var fs = File.Create(Shot(name))) enc.Save(fs);
            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            var px = new uint[bgra.PixelWidth * bgra.PixelHeight];
            bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
            return px;
        });

    private static void WithEditor(EditorDocument? doc, Action<UiSession, EditorWindow, string> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, doc);
        var dir = EditorE2EKit.TempDir();
        try { body(ui, w, dir); }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    [Fact]
    public void E11_AddImage_Adds_Layer_With_Picked_File_One_Undo_Step() => WithEditor(Fixture(), (ui, w, dir) =>
    {
        var bytes = RedPng(64, 48);
        var path = WriteFile(dir, "pic.png", bytes);
        var picks = 0;
        Seams(ui, w, () => { picks++; return path; });
        Menu(ui, w, "Add.Text"); // non-empty list: the background rule does not apply
        int n0 = Count(ui, w), d0 = UndoDepth(ui, w);

        AddImage(ui, w);
        var after = Canvas(ui, w, "E11-canvas.png");
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E11-after-add.png"));

        Assert.Equal(1, picks);
        Assert.Equal(n0 + 1, Count(ui, w));
        var img = Assert.Single(Images(ui, w));
        Assert.Equal("pic.png", img.Source);
        Assert.Equal(bytes, ui.Invoke(() => w.Document!.Model.Assets[img.Source]));
        Assert.Contains(Red, after);
        Assert.Equal(d0 + 1, UndoDepth(ui, w));
        Menu(ui, w, "History.Undo");
        Assert.Equal(n0, Count(ui, w));
    });

    [Fact]
    public void E11_Picker_Cancel_Changes_Nothing() => WithEditor(Fixture(), (ui, w, _) =>
    {
        var picks = 0;
        Seams(ui, w, () => { picks++; return null; });
        int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
        var message = Message(ui, w);

        AddImage(ui, w);

        Assert.Equal(1, picks);
        Assert.Equal(n0, Count(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Equal(message, Message(ui, w));
    });

    [Fact]
    public void E11_Bad_File_Shows_ImgFail_And_Leaves_Model() => WithEditor(Fixture(), (ui, w, dir) =>
    {
        var path = WriteFile(dir, "bad.png", new byte[] { 1, 2, 3, 4, 5 });
        Seams(ui, w, () => path);
        int n0 = Count(ui, w), d0 = UndoDepth(ui, w), a0 = ui.Invoke(() => w.Document!.Model.Assets.Count);

        AddImage(ui, w);
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E11-badfile.png"));

        Assert.Equal(n0, Count(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Equal(a0, ui.Invoke(() => w.Document!.Model.Assets.Count));
        Assert.Contains("bad.png", Message(ui, w));
    });

    [Fact]
    public void E11_First_Item_Is_Fitted_As_Background() => WithEditor(null, (ui, w, dir) =>
    {
        var path = WriteFile(dir, "bg.png", RedPng(64, 48));
        var baked = RedPng(320, 240);
        var adjusts = 0;
        Seams(ui, w, () => path, () => { adjusts++; return baked; });

        AddImage(ui, w);

        Assert.Equal(1, adjusts);
        var img = Assert.IsType<OpenImageElement>(ui.Invoke(() => Assert.Single(w.Document!.Elements)));
        Assert.Equal(baked, ui.Invoke(() => w.Document!.Model.Assets[img.Source]));
        Assert.Null(ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
    });

    [Fact]
    public void E11_First_Item_Adjust_Cancel_Aborts_And_Save_Stays_Gated() => WithEditor(null, (ui, w, dir) =>
    {
        var path = WriteFile(dir, "bg.png", RedPng(64, 48));
        var adjusts = 0;
        Seams(ui, w, () => path, () => { adjusts++; return null; });
        var d0 = UndoDepth(ui, w);

        AddImage(ui, w);

        Assert.Equal(1, adjusts);
        Assert.Equal(0, Count(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.NotNull(ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
    });

    [Fact]
    public void E11_Save_Reopen_Keeps_Image_Asset_Bytes() => WithEditor(Fixture(), (ui, w, dir) =>
    {
        var bytes = RedPng(64, 48);
        var path = WriteFile(dir, "pic.png", bytes);
        Seams(ui, w, () => path);
        Menu(ui, w, "Add.Text");
        AddImage(ui, w);
        var before = Assert.Single(Images(ui, w));
        Assert.Equal("pic.png", before.Source);

        var saved = Path.Combine(dir, "e11.otheme");
        EditorE2EKit.SaveTo(ui, w, saved);
        var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, saved);
        try
        {
            var after = Assert.Single(ui.Invoke(() => doc2.Elements.OfType<OpenImageElement>().ToArray()));
            Assert.Equal((before.Id, before.Source, before.X, before.Y, before.Width, before.Height),
                (after.Id, after.Source, after.X, after.Y, after.Width, after.Height));
            Assert.Equal(bytes, doc2.Model.Assets[after.Source]);
            Assert.Contains(Red, Canvas(ui, w2, "E11-reopen-canvas.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, null, w2); }
    });
}
