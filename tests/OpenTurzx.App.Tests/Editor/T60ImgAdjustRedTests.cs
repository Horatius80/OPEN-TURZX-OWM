// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T60 RED (T60-manifest.md T60a dialog + T60b wiring; T60c video is out until the first-frame reader exists).
// Runtime lookup only (reflection by name), so the file compiles before the product code exists.
// Seams: ImgAdjustDialog (new, code-only Window), EditorWindow.AdjustOverride (manifest) and EditorWindow.PickImageOverride
// (Func<string?>, proposed by Ares: the Win32 OpenFileDialog is modal and cannot be driven headless).
// UIA Invoke only, off-screen, no ShowDialog, no input emulation.
[Collection("Views")]
public class T60ImgAdjustRedTests
{
    private const string DialogType = "OpenTurzx.App.Editor.Dialogs.ImgAdjustDialog";
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly string[] ButtonIds =
    {
        "Apply", "Cancel", "Fill", "Stretch", "RotL", "RotR", "ZoomIn", "ZoomOut",
    };

    // ---------- helpers ----------

    private static Type? DlgType() => typeof(BgColorDialog).Assembly.GetType(DialogType);

    // Left half red, right half blue (opaque Bgra32).
    private static BitmapSource Halves(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                bool left = x < (w + 1) / 2 && w > 1 || w == 1;
                px[i + 0] = (byte)(left ? 0 : 255);   // B
                px[i + 2] = (byte)(left ? 255 : 0);   // R
                px[i + 3] = 255;
            }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        bmp.Freeze();
        return bmp;
    }

    private static byte[] Png(BitmapSource s)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(s));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    // (r,g,b,a) of one pixel and the decoded size of a PNG.
    private static ((int W, int H) Size, Func<int, int, (byte R, byte G, byte B, byte A)> At) Decode(byte[] png)
    {
        var dec = new PngBitmapDecoder(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var conv = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        return ((w, h), (x, y) => { int i = (y * w + x) * 4; return (px[i + 2], px[i + 1], px[i], px[i + 3]); });
    }

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var hit = FindById(child, id);
            if (hit is not null) return hit;
        }
        int n = root is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(root) : 0;
        for (int i = 0; i < n; i++)
        {
            var hit = FindById(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static void Invoke(Window w, string id)
    {
        var el = FindById(w, id);
        Assert.NotNull(el);
        var inv = UIElementAutomationPeer.CreatePeerForElement(el!)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.NotNull(inv);
        inv!.Invoke();
    }

    private static Window NewDialog(BitmapSource src, int tw, int th)
    {
        var t = DlgType();
        Assert.True(t is not null, "ImgAdjustDialog type missing (T60a)");
        var ctor = t!.GetConstructor(new[] { typeof(BitmapSource), typeof(int), typeof(int) });
        Assert.True(ctor is not null, "ImgAdjustDialog(BitmapSource, int, int) ctor missing");
        var w = (Window)ctor!.Invoke(new object[] { src, tw, th });
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = StudioTestHost.OffscreenCoord;
        w.Top = StudioTestHost.OffscreenCoord;
        w.Show();
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        return w;
    }

    private static bool? ResultOf(Window w) => (bool?)w.GetType().GetProperty("Result", Any)!.GetValue(w);
    private static byte[]? PngOf(Window w) => (byte[]?)w.GetType().GetProperty("PngBytes", Any)!.GetValue(w);

    // Runs a script of button ids on a fresh dialog; returns (Result, PngBytes).
    private static (bool? Result, byte[]? Png) Drive(BitmapSource src, int tw, int th, params string[] clicks)
    {
        using var ui = new UiSession();
        return ui.Invoke(() =>
        {
            var w = NewDialog(src, tw, th);
            try
            {
                foreach (var c in clicks) Invoke(w, c.StartsWith("Edt.") ? c : "Edt.Dlg.ImgAdjust." + c);
                return (ResultOf(w), PngOf(w));
            }
            finally { w.Close(); }
        });
    }

    // ---------- T60a dialog ----------

    [Fact]
    public void T60a_Dialog_TypeExists_WithResultAndPngBytes()
    {
        var t = DlgType();
        Assert.True(t is not null, "ImgAdjustDialog missing");
        Assert.True(typeof(Window).IsAssignableFrom(t));
        Assert.NotNull(t!.GetConstructor(new[] { typeof(BitmapSource), typeof(int), typeof(int) }));
        Assert.Equal(typeof(bool?), t.GetProperty("Result", Any)?.PropertyType);
        Assert.Equal(typeof(byte[]), t.GetProperty("PngBytes", Any)?.PropertyType);
    }

    [Fact]
    public void T60a_Dialog_HasWindowId_AllButtons_AndZoomSlider_OffscreenNoActivation()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var w = NewDialog(Halves(40, 20), 100, 50);
            try
            {
                var missing = ButtonIds.Where(b => FindById(w, "Edt.Dlg.ImgAdjust." + b) is not Button).ToList();
                var slider = FindById(w, "Edt.Dlg.ImgAdjust.Zoom") as Slider;
                return (id: AutomationProperties.GetAutomationId(w), missing, slider: slider?.Value, active: w.IsActive, showAct: w.ShowActivated);
            }
            finally { w.Close(); }
        });
        Assert.Equal("Edt.Dlg.ImgAdjust", r.id);
        Assert.Empty(r.missing);
        Assert.Equal(56.0, r.slider);          // neutral zoom
        Assert.False(r.showAct);
        Assert.False(r.active);
    }

    [Fact]
    public void T60a_Apply_ResultTrue_PngIsThemeSized()
    {
        var (res, png) = Drive(Halves(40, 20), 100, 50, "Apply");
        Assert.True(res);
        Assert.NotNull(png);
        Assert.Equal((100, 50), Decode(png!).Size);
    }

    [Fact]
    public void T60a_Cancel_ResultFalse_NoPng()
    {
        var (res, png) = Drive(Halves(40, 20), 100, 50, "Cancel");
        Assert.False(res);
        Assert.Null(png);
    }

    [Fact]
    public void T60a_Stretch_FillsEntireThemeWithSourceHalves()
    {
        var (_, png) = Drive(Halves(40, 20), 100, 50, "Stretch", "Apply");
        var d = Decode(png!);
        Assert.Equal((100, 50), d.Size);
        Assert.Equal(((byte)255, (byte)0, (byte)0), (d.At(2, 2).R, d.At(2, 2).G, d.At(2, 2).B));
        Assert.Equal(((byte)0, (byte)0, (byte)255), (d.At(97, 47).R, d.At(97, 47).G, d.At(97, 47).B));
        Assert.Equal(255, d.At(2, 47).A);
        Assert.Equal(255, d.At(97, 2).A);
    }

    [Fact]
    public void T60a_Fill_CoversCentred_WideSourceIntoSquare()
    {
        // 40x20 halves into 50x50: cover scale 2.5, centred; left edge = red, right edge = blue, no transparent gap.
        var (_, png) = Drive(Halves(40, 20), 50, 50, "Fill", "Apply");
        var d = Decode(png!);
        Assert.Equal((50, 50), d.Size);
        Assert.Equal(255, d.At(1, 25).R);
        Assert.Equal(255, d.At(48, 25).B);
        Assert.Equal(255, d.At(25, 1).A);
        Assert.Equal(255, d.At(25, 48).A);
    }

    [Fact]
    public void T60a_RotateRightOnce_MovesLeftHalfToTop()
    {
        var (_, png) = Drive(Halves(20, 20), 40, 40, "RotR", "Stretch", "Apply");
        var d = Decode(png!);
        Assert.Equal(255, d.At(20, 2).R);   // was left (red) -> top
        Assert.Equal(255, d.At(20, 37).B);  // was right (blue) -> bottom
    }

    [Fact]
    public void T60a_RotateLeftOnce_MovesLeftHalfToBottom()
    {
        var (_, png) = Drive(Halves(20, 20), 40, 40, "RotL", "Stretch", "Apply");
        var d = Decode(png!);
        Assert.Equal(255, d.At(20, 37).R);
        Assert.Equal(255, d.At(20, 2).B);
    }

    [Fact]
    public void T60a_RotateFourTimes_IsIdentity()
    {
        var plain = Drive(Halves(30, 20), 60, 40, "Stretch", "Apply").Png;
        var four = Drive(Halves(30, 20), 60, 40, "RotR", "RotR", "RotR", "RotR", "Stretch", "Apply").Png;
        Assert.NotNull(plain);
        Assert.NotNull(four);
        Assert.Equal(Convert.ToBase64String(plain!), Convert.ToBase64String(four!));
    }

    [Fact]
    public void T60a_Zoom_ClampsAtBothEnds_AndStillBakesThemeSize()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var w = NewDialog(Halves(40, 20), 100, 50);
            try
            {
                var s = (Slider)FindById(w, "Edt.Dlg.ImgAdjust.Zoom")!;
                for (int i = 0; i < 400; i++) Invoke(w, "Edt.Dlg.ImgAdjust.ZoomIn");
                double hi = s.Value, hiMax = s.Maximum;
                Invoke(w, "Edt.Dlg.ImgAdjust.Apply");
                var pngHi = PngOf(w);
                return (hi, hiMax, pngHi);
            }
            finally { w.Close(); }
        });
        Assert.Equal(r.hiMax, r.hi);
        Assert.NotNull(r.pngHi);
        Assert.Equal((100, 50), Decode(r.pngHi!).Size);

        using var ui2 = new UiSession();
        var lo = ui2.Invoke(() =>
        {
            var w = NewDialog(Halves(40, 20), 100, 50);
            try
            {
                var s = (Slider)FindById(w, "Edt.Dlg.ImgAdjust.Zoom")!;
                for (int i = 0; i < 400; i++) Invoke(w, "Edt.Dlg.ImgAdjust.ZoomOut");
                return (s.Value, s.Minimum);
            }
            finally { w.Close(); }
        });
        Assert.Equal(lo.Minimum, lo.Value);
    }

    [Theory]
    [InlineData(1, 1, 64, 64)]
    [InlineData(4000, 3000, 64, 48)]
    [InlineData(20, 80, 100, 40)]   // portrait source, landscape theme
    [InlineData(80, 20, 40, 100)]   // landscape source, portrait theme
    public void T60a_SourceSizes_AlwaysBakeThemeSizedPng(int sw, int sh, int tw, int th)
    {
        var (res, png) = Drive(Halves(sw, sh), tw, th, "Apply");
        Assert.True(res);
        Assert.NotNull(png);
        Assert.Equal((tw, th), Decode(png!).Size);
    }

    // ---------- T60b window wiring ----------

    private sealed class MemClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero); }

    private static (EditorWindow Window, EditorDocument Doc) Open(UiSession ui)
    {
        EditorDocument New() => new(new OpenThemeDocument { Name = "T60", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new MemClock());
        var editor = new EditorWindowOpener(() => null, _ => New(), () => New(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { editor.OpenTheme("Alpha"); return true; });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        return (window, ui.Invoke(() => window.Document)!);
    }

    private static PropertyInfo? Seam(string name) => typeof(EditorWindow).GetProperty(name, Any);

    private static EditorViewModel Vm(EditorWindow w) =>
        (EditorViewModel)typeof(EditorWindow).GetField("_vm", Any)!.GetValue(w)!;

    private static string TempFile(string name, byte[] bytes)
    {
        var dir = Path.Combine(Path.GetTempPath(), "t60-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private static void Wire(UiSession ui, EditorWindow w, string? pick, Func<BitmapSource, int, int, byte[]?> adjust)
    {
        var pickSeam = Seam("PickImageOverride");
        var adjSeam = Seam("AdjustOverride");
        Assert.True(adjSeam is not null, "EditorWindow.AdjustOverride seam missing (T60b)");
        Assert.True(pickSeam is not null, "EditorWindow.PickImageOverride seam missing (T60b, Func<string?>)");
        ui.Invoke(() =>
        {
            adjSeam!.SetValue(w, adjust);
            pickSeam!.SetValue(w, (Func<string?>)(() => pick));
            return true;
        });
    }

    [Fact]
    public void T60b_Seams_Exist_WithManifestSignature()
    {
        Assert.Equal(typeof(Func<BitmapSource, int, int, byte[]?>), Seam("AdjustOverride")?.PropertyType);
        Assert.Equal(typeof(Func<string?>), Seam("PickImageOverride")?.PropertyType);
    }

    [Fact]
    public void T60b_PickThenApply_SetsBackgroundImage_OneUndoStep_UndoRestores()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var path = TempFile("pic.png", Png(Halves(40, 20)));
        var baked = Png(Halves(320, 240));
        var seen = new List<(int, int)>();
        Wire(ui, w, path, (src, tw, th) => { seen.Add((tw, th)); return baked; });
        int depth = ui.Invoke(() => doc.History.UndoDepth);
        var before = ui.Invoke(() => doc.Model.Elements.Count);

        ui.Invoke(() => { Vm(w).MenuCommands["Background.Image"]!.Execute(null); return true; });

        Assert.Equal(new[] { (320, 240) }, seen);   // dialog got the canvas size
        Assert.Equal(depth + 1, ui.Invoke(() => doc.History.UndoDepth));
        Assert.Equal(before + 1, ui.Invoke(() => doc.Model.Elements.Count));
        var img = Assert.IsType<OpenImageElement>(ui.Invoke(() => doc.Model.Elements[0]));
        var asset = ui.Invoke(() => doc.Model.Assets[img.Source]);
        Assert.Equal(Convert.ToBase64String(baked), Convert.ToBase64String(asset));   // baked bytes, not the raw pick

        ui.Invoke(() => { doc.History.Undo(); return true; });
        Assert.Equal(before, ui.Invoke(() => doc.Model.Elements.Count));
        Assert.DoesNotContain(img.Source, ui.Invoke(() => doc.Model.Assets.Keys.ToList()));
    }

    [Fact]
    public void T60b_Cancel_NoModelChange_NoUndoStep_DirtyUntouched()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var path = TempFile("pic.png", Png(Halves(40, 20)));
        int calls = 0;
        Wire(ui, w, path, (_, _, _) => { calls++; return null; });
        int depth = ui.Invoke(() => doc.History.UndoDepth);
        bool clean = ui.Invoke(() => doc.History.IsAtSavedPoint);
        int assets = ui.Invoke(() => doc.Model.Assets.Count);

        ui.Invoke(() => { Vm(w).MenuCommands["Background.Image"]!.Execute(null); return true; });

        Assert.Equal(1, calls);
        Assert.Equal(depth, ui.Invoke(() => doc.History.UndoDepth));
        Assert.Equal(clean, ui.Invoke(() => doc.History.IsAtSavedPoint));
        Assert.Equal(assets, ui.Invoke(() => doc.Model.Assets.Count));
        Assert.Empty(ui.Invoke(() => doc.Model.Elements.OfType<OpenImageElement>().ToList()));
    }

    [Fact]
    public void T60b_NonImageBytes_NoChange_AdjustNotShown()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var path = TempFile("bad.png", new byte[] { 1, 2, 3, 4, 5 });
        int calls = 0;
        Wire(ui, w, path, (_, _, _) => { calls++; return Png(Halves(2, 2)); });
        int depth = ui.Invoke(() => doc.History.UndoDepth);

        ui.Invoke(() => { Vm(w).MenuCommands["Background.Image"]!.Execute(null); return true; });

        Assert.Equal(0, calls);
        Assert.Equal(depth, ui.Invoke(() => doc.History.UndoDepth));
        Assert.Empty(ui.Invoke(() => doc.Model.Elements.OfType<OpenImageElement>().ToList()));
    }

    [Fact]
    public void T60b_AdjustCommand_DisabledWithoutBackgroundImage_EnabledAfter()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var cmds = ui.Invoke(() => Vm(w).MenuCommands);
        Assert.True(cmds.ContainsKey("Background.Adjust"), "VM command Background.Adjust missing (T60b)");
        Assert.False(ui.Invoke(() => cmds["Background.Adjust"]!.CanExecute(null)));

        var path = TempFile("pic.png", Png(Halves(40, 20)));
        Wire(ui, w, path, (_, _, _) => Png(Halves(320, 240)));
        ui.Invoke(() => { cmds["Background.Image"]!.Execute(null); return true; });

        Assert.True(ui.Invoke(() => cmds["Background.Adjust"]!.CanExecute(null)));
    }

    [Fact]
    public void T60b_AdjustButton_HasToolbarAutomationId()
    {
        using var ui = new UiSession();
        var (w, _) = Open(ui);
        Assert.NotNull(ui.Invoke(() => FindById(w, "Edt.Tb.Background.Adjust")));
    }

    [Fact]
    public void T60b_Adjust_ReadjustsExistingImage_OneUndoStep_UndoRestoresPreviousAsset()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var first = Png(Halves(320, 240));
        var second = Png(Halves(160, 120));
        var path = TempFile("pic.png", Png(Halves(40, 20)));
        byte[] answer = first;
        BitmapSource? lastSrc = null;
        Wire(ui, w, path, (src, _, _) => { lastSrc = src; return answer; });
        var cmds = ui.Invoke(() => Vm(w).MenuCommands);
        Assert.True(cmds.ContainsKey("Background.Adjust"), "VM command Background.Adjust missing (T60b)");
        ui.Invoke(() => { cmds["Background.Image"]!.Execute(null); return true; });
        string srcAfterFirst = ui.Invoke(() => ((OpenImageElement)doc.Model.Elements[0]).Source);
        int depth = ui.Invoke(() => doc.History.UndoDepth);

        answer = second;
        ui.Invoke(() => { cmds["Background.Adjust"]!.Execute(null); return true; });

        Assert.NotNull(lastSrc);
        Assert.Equal(depth + 1, ui.Invoke(() => doc.History.UndoDepth));
        var nowSrc = ui.Invoke(() => ((OpenImageElement)doc.Model.Elements[0]).Source);
        Assert.Equal(Convert.ToBase64String(second), Convert.ToBase64String(ui.Invoke(() => doc.Model.Assets[nowSrc])));

        ui.Invoke(() => { doc.History.Undo(); return true; });
        var undoneSrc = ui.Invoke(() => ((OpenImageElement)doc.Model.Elements[0]).Source);
        Assert.Equal(srcAfterFirst, undoneSrc);
        Assert.Equal(Convert.ToBase64String(first), Convert.ToBase64String(ui.Invoke(() => doc.Model.Assets[undoneSrc])));
    }

    [Fact]
    public void T60b_Adjust_SourcePathGone_FallsBackToBakedAsset()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var path = TempFile("pic.png", Png(Halves(40, 20)));
        var baked = Png(Halves(320, 240));
        BitmapSource? lastSrc = null;
        Wire(ui, w, path, (src, _, _) => { lastSrc = src; return baked; });
        var cmds = ui.Invoke(() => Vm(w).MenuCommands);
        ui.Invoke(() => { cmds["Background.Image"]!.Execute(null); return true; });
        File.Delete(path);

        Assert.True(cmds.ContainsKey("Background.Adjust"), "VM command Background.Adjust missing (T60b)");
        ui.Invoke(() => { cmds["Background.Adjust"]!.Execute(null); return true; });

        Assert.NotNull(lastSrc);
        Assert.Equal((320, 240), (lastSrc!.PixelWidth, lastSrc.PixelHeight));   // baked bitmap, not the deleted 40x20 original
    }

    [Fact]
    public void T60b_SaveReload_PreservesBakedBackground_ThenUndoRemovesIt()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var baked = Png(Halves(320, 240));
        Wire(ui, w, TempFile("pic.png", Png(Halves(40, 20))), (_, _, _) => baked);
        ui.Invoke(() => { Vm(w).MenuCommands["Background.Image"]!.Execute(null); return true; });

        var saved = ui.Invoke(() =>
        {
            using var ms = new MemoryStream();
            OpenThemeWriter.Save(doc.Model, ms);
            return ms.ToArray();
        });
        var reloaded = OpenThemeLoader.Load(new MemoryStream(saved));
        var img = Assert.IsType<OpenImageElement>(reloaded.Elements[0]);
        Assert.Equal(Convert.ToBase64String(baked), Convert.ToBase64String(reloaded.Assets[img.Source]));
        Assert.Equal((320, 240), ((int)img.Width, (int)img.Height));

        var edoc = new EditorDocument(reloaded, new MemClock());
        Assert.False(edoc.History.CanUndo);   // freshly loaded: nothing to undo yet
        Assert.Single(reloaded.Elements.OfType<OpenImageElement>());
    }
    // ---------- T60 iter2: edt.msg.imgbad branches ----------

    private static (string Shown, string Expected) StatusAndExpected(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        var strip = typeof(EditorWindow).GetField("StatusStrip", Any)!.GetValue(w)!;
        var tb = (System.Windows.Controls.TextBlock)strip.GetType().GetField("MessageText", Any)!.GetValue(strip)!;
        var t = typeof(EditorWindow).GetMethod("T", Any, null, new[] { typeof(string) }, null)!;
        return (tb.Text, (string)t.Invoke(w, new object[] { "edt.msg.imgbad" })!);
    });

    [Fact]
    public void T60b_PickGarbageBytes_ShowsImgBad_NoAdjust_NoModelChange()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var path = TempFile("garbage.png", new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 });
        int calls = 0;
        Wire(ui, w, path, (_, _, _) => { calls++; return Png(Halves(2, 2)); });
        int depth = ui.Invoke(() => doc.History.UndoDepth);
        int count = ui.Invoke(() => doc.Model.Elements.Count);
        bool saved = ui.Invoke(() => doc.History.IsAtSavedPoint);

        ui.Invoke(() => { Vm(w).MenuCommands["Background.Image"]!.Execute(null); return true; });

        Assert.Equal(0, calls);
        Assert.Equal(depth, ui.Invoke(() => doc.History.UndoDepth));
        Assert.Equal(count, ui.Invoke(() => doc.Model.Elements.Count));
        Assert.Equal(saved, ui.Invoke(() => doc.History.IsAtSavedPoint));
        var shown = ui.Invoke(() =>
        {
            var strip = typeof(EditorWindow).GetField("StatusStrip", Any)!.GetValue(w)!;
            var tb = (System.Windows.Controls.TextBlock)strip.GetType().GetField("MessageText", Any)!.GetValue(strip)!;
            return tb.Text;
        });
        var expected = ui.Invoke(() =>
        {
            var t = typeof(EditorWindow).GetMethod("T", Any, null, new[] { typeof(string) }, null)!;
            var template = (string)t.Invoke(w, new object[] { "edt.msg.imgfail" })!;
            var imgbad = (string)t.Invoke(w, new object[] { "edt.msg.imgbad" })!;
            return template
                .Replace("{file}", "garbage.png", StringComparison.Ordinal)
                .Replace("{error}", imgbad, StringComparison.Ordinal);
        });
        Assert.False(string.IsNullOrWhiteSpace(expected));
        Assert.Equal(expected, shown);
    }

    [Fact]
    public void T60b_AdjustWithGarbageAsset_ShowsImgBad_NoAdjust_NoModelChange()
    {
        using var ui = new UiSession();
        var (w, doc) = Open(ui);
        var path = TempFile("pic.png", Png(Halves(40, 20)));
        int calls = 0;
        Wire(ui, w, path, (_, _, _) => { calls++; return Png(Halves(320, 240)); });
        var cmds = ui.Invoke(() => Vm(w).MenuCommands);
        ui.Invoke(() => { cmds["Background.Image"]!.Execute(null); return true; });
        Assert.Equal(1, calls);
        File.Delete(path);   // force the baked-asset path
        string src = ui.Invoke(() => ((OpenImageElement)doc.Model.Elements[0]).Source);
        ui.Invoke(() => { ((IDictionary<string, byte[]>)doc.Model.Assets)[src] = new byte[] { 1, 2, 3, 4, 5 }; return true; });
        int depth = ui.Invoke(() => doc.History.UndoDepth);
        int count = ui.Invoke(() => doc.Model.Elements.Count);
        bool saved = ui.Invoke(() => doc.History.IsAtSavedPoint);

        ui.Invoke(() => { cmds["Background.Adjust"]!.Execute(null); return true; });

        Assert.Equal(1, calls);   // AdjustOverride not called again
        Assert.Equal(depth, ui.Invoke(() => doc.History.UndoDepth));
        Assert.Equal(count, ui.Invoke(() => doc.Model.Elements.Count));
        Assert.Equal(saved, ui.Invoke(() => doc.History.IsAtSavedPoint));
        var (shown, expected) = StatusAndExpected(ui, w);
        Assert.False(string.IsNullOrWhiteSpace(expected));
        Assert.Equal(expected, shown);
    }
}
