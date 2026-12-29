// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T512 (S50 E02): background gate on a blank theme, driven through the real EditorWindow via peers + product seams.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E02BgGateE2ETests
{
    private static readonly string[] GatedIds = { "Edt.Save", "Edt.SaveAs", "Edt.Export" };
    private const string Prompt = "Edt.BgPrompt";

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private sealed class Rig : IDisposable
    {
        public UiSession Ui = new();
        public EditorWindowOpener Opener;
        public EditorWindow W = null!;
        public string Dir = EditorE2EKit.TempDir();

        public Rig()
        {
            EditorDocument New() => new(new OpenThemeDocument { Name = "E2E02", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());
            Opener = new EditorWindowOpener(() => null, _ => New(), () => New(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
            Ui.Invoke(() => { Opener.OpenNew(); return true; });
            W = Ui.Invoke(() => Opener.Windows.ToList()).Last();
            Ui.Invoke(() => { W.Left = StudioTestHost.OffscreenCoord; W.Top = StudioTestHost.OffscreenCoord; return true; });
        }

        public EditorViewModel Vm => EditorE2EKit.Vm(W);
        public OpenThemeDocument Model => Ui.Invoke(() => W.Document!.Model);
        public int UndoDepth => Ui.Invoke(() => W.Document!.History.UndoDepth);
        public bool Enabled(string id) => Ui.Invoke(() => (EditorE2EKit.FindById(W, id) ?? throw new InvalidOperationException(id)).IsEnabled);
        public Visibility PromptVisibility => Ui.Invoke(() => (EditorE2EKit.FindById(W, Prompt) ?? throw new InvalidOperationException(Prompt)).Visibility);
        public bool PromptShown => Ui.Invoke(() => EditorE2EKit.FindById(W, Prompt)!.IsVisible);
        public void Invoke(string id) { EditorE2EKit.Invoke(Ui, W, id); }
        // Command CanExecute refresh runs at Background priority: Settle is only for direct VM command Execute paths (kit Invoke drains on its own).
        public void Settle() => Ui.Invoke(() => { W.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        public string Evidence(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E02"), name);

        public void AssertGate(bool open)
        {
            foreach (var id in GatedIds) Assert.Equal(open, Enabled(id));
            Assert.Equal(open ? Visibility.Collapsed : Visibility.Visible, PromptVisibility);
            Assert.Equal(!open, PromptShown);
            Assert.Equal(open, Ui.Invoke(() => Vm.HasBackground));
        }

        public void Dispose()
        {
            try { EditorE2EKit.CloseAll(Ui, Opener, W); }
            finally
            {
                Ui.Dispose();
                try { Directory.Delete(Dir, true); } catch (IOException) { /* temp cleanup only */ }
            }
        }
    }

    // ---- private Colour dialog hook (modal, no product seam): class handler registered once, no-op without a hook ----
    private static volatile Action<Window>? _dlgHook;
    private static int _handlerRegistered;

    private static void EnsureHandler()
    {
        if (Interlocked.Exchange(ref _handlerRegistered, 1) == 1) return;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            var hook = _dlgHook;
            if (hook is null || sender is not Window w) return;
            if (AutomationProperties.GetAutomationId(w) != "Edt.Dlg.BgColor") return;
            w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => hook(w)));
        }));
    }

    private static int RunColourDialog(Rig r, Color? colour, bool ok)
    {
        EnsureHandler();
        int shown = 0;
        _dlgHook = w =>
        {
            shown++;
            try
            {
                if (colour is { } c)
                {
                    var picker = w.GetType().GetField("_picker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;
                    picker.GetType().GetProperty("Value")!.SetValue(picker, c);
                }
                var btn = (Button)EditorE2EKit.FindById(w, ok ? "Edt.Dlg.BgColor.Ok" : "Edt.Dlg.BgColor.Cancel")!;
                btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            finally { if (w.IsLoaded) w.Close(); }
        };
        try { r.Invoke("Edt.BgPrompt.Colour"); }
        finally { _dlgHook = null; }
        return shown;
    }

    private static readonly Color Fixture = Color.FromArgb(0xFF, 0x12, 0x34, 0x56);

    private static string WritePng(string path, int w, int h)
    {
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 0x80; pixels[i + 1] = 0x40; pixels[i + 2] = 0x20; pixels[i + 3] = 0xFF; }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4)));
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    private static byte[] PngBytes(int w, int h)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "e02-" + Guid.NewGuid().ToString("N") + ".png");
        try { WritePng(tmp, w, h); return File.ReadAllBytes(tmp); }
        finally { File.Delete(tmp); }
    }

    private static void UseImage(Rig r)
    {
        var src = WritePng(Path.Combine(r.Dir, "pick.png"), 4, 4);
        r.Ui.Invoke(() =>
        {
            r.W.PickImageOverride = () => src;
            r.W.AdjustOverride = (_, w, h) => PngBytes(w, h);
            return true;
        });
    }

    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"), Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"),
        };
        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase)) return new VideoToolOutput(0, "320x240\r\n", "");
            var output = args[^2];
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            if (output.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) { File.WriteAllBytes(output, PngBytes(320, 240)); _files.Add(output); }
            else File.WriteAllBytes(output, Mp4());
            return new VideoToolOutput(0, "", "");
        }
        public bool FileExists(string path) => _files.Contains(path);
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private static byte[] Mp4()
    {
        var b = new byte[16];
        b[4] = (byte)'f'; b[5] = (byte)'t'; b[6] = (byte)'y'; b[7] = (byte)'p'; b[8] = 1;
        return b;
    }

    private static void UseVideo(Rig r)
    {
        var src = Path.Combine(r.Dir, "clip.mp4");
        File.WriteAllBytes(src, Mp4());
        var outDir = Path.Combine(r.Dir, "out");
        Directory.CreateDirectory(outDir);
        r.Ui.Invoke(() =>
        {
            r.W.VideoToolHostOverride = new FakeHost();
            r.W.VideoOutputDirectoryOverride = outDir;
            r.W.PickBackgroundVideoOverride = () => src;
            r.W.VideoAdjustOverride = (_, _, _) => new VideoTransform(); // T617: answer Apply (identity), no modal dialog
            return true;
        });
    }

    // ---- scenarios ----

    [Fact]
    public void E02_Blank_GateClosed_PromptShown_SaveInvokeRefused()
    {
        using var r = new Rig();
        r.AssertGate(false);
        foreach (var id in new[] { "Edt.BgPrompt.Colour", "Edt.BgPrompt.Transparent", "Edt.BgPrompt.Image", "Edt.BgPrompt.Video" })
            Assert.True(r.Enabled(id), id);
        Assert.Equal("#000000", r.Model.Background);
        Assert.Empty(r.Model.Elements);
        Assert.ThrowsAny<Exception>(() => r.Invoke("Edt.Save"));
        Assert.False(File.Exists(Path.Combine(r.Dir, "none.otheme")));
        Assert.True(File.Exists(EditorE2EKit.CaptureWindowPng(r.Ui, r.W, r.Evidence("E02-blank-prompt.png"))));
    }

    [Fact]
    public void E02_Colour_OpensGate_PromptCollapses_OneUndoStep()
    {
        using var r = new Rig();
        int before = r.UndoDepth;
        Assert.Equal(1, RunColourDialog(r, Fixture, ok: true));
        Assert.Equal("#FF123456", r.Model.Background);
        r.AssertGate(true);
        Assert.Equal(before + 1, r.UndoDepth);
        Assert.True(File.Exists(EditorE2EKit.CaptureWindowPng(r.Ui, r.W, r.Evidence("E02-after-colour.png"))));
        var canvas = r.Ui.Invoke(() => EditorE2EKit.FindById(r.W, "Edt.Canvas"));
        if (canvas is not null) Assert.True(File.Exists(EditorE2EKit.CapturePng(r.Ui, canvas, r.Evidence("E02-canvas-colour.png"))));
    }

    [Fact]
    public void E02_Colour_Cancel_ChangesNothing()
    {
        using var r = new Rig();
        int before = r.UndoDepth;
        Assert.Equal(1, RunColourDialog(r, Fixture, ok: false));
        Assert.Equal("#000000", r.Model.Background);
        r.AssertGate(false);
        Assert.Equal(before, r.UndoDepth);
    }

    [Fact]
    public void E02_Transparent_OpensGate_PromptCollapses_OneUndoStep()
    {
        using var r = new Rig();
        int before = r.UndoDepth;
        r.Invoke("Edt.BgPrompt.Transparent");
        Assert.Equal("#00000000", r.Model.Background);
        r.AssertGate(true);
        Assert.Equal(before + 1, r.UndoDepth);
        Assert.True(File.Exists(EditorE2EKit.CaptureWindowPng(r.Ui, r.W, r.Evidence("E02-after-transparent.png"))));
    }

    [Fact]
    public void E02_Image_BecomesElementZero_OpensGate_OneUndoStep()
    {
        using var r = new Rig();
        UseImage(r);
        int before = r.UndoDepth;
        r.Invoke("Edt.BgPrompt.Image");
        var m = r.Model;
        var img = Assert.IsType<OpenImageElement>(m.Elements[0]);
        Assert.False(string.IsNullOrEmpty(img.Source));
        Assert.True(m.Assets.ContainsKey(img.Source));
        Assert.Equal((320, 240), (img.Width, img.Height));
        r.AssertGate(true);
        Assert.Equal(before + 1, r.UndoDepth);
        Assert.True(File.Exists(EditorE2EKit.CaptureWindowPng(r.Ui, r.W, r.Evidence("E02-after-image.png"))));
    }

    [Fact]
    public void E02_Image_NullPick_ChangesNothing()
    {
        using var r = new Rig();
        r.Ui.Invoke(() => { r.W.PickImageOverride = () => null; return true; });
        r.Invoke("Edt.BgPrompt.Image");
        Assert.Empty(r.Model.Elements);
        r.AssertGate(false);
    }

    [Fact]
    public void E02_Video_BecomesElementZero_OpensGate()
    {
        using var r = new Rig();
        UseVideo(r);
        r.Invoke("Edt.BgPrompt.Video");
        var vid = Assert.IsType<OpenVideoElement>(r.Model.Elements[0]);
        Assert.False(string.IsNullOrEmpty(vid.Source));
        r.AssertGate(true);
        Assert.True(File.Exists(EditorE2EKit.CaptureWindowPng(r.Ui, r.W, r.Evidence("E02-after-video.png"))));
    }

    [Theory]
    [InlineData("colour")]
    [InlineData("transparent")]
    [InlineData("image")]
    public void E02_Undo_ReshowsPrompt_Redo_HidesIt(string choice)
    {
        using var r = new Rig();
        UseImage(r);
        if (choice == "colour") RunColourDialog(r, Fixture, ok: true);
        else if (choice == "transparent") r.Invoke("Edt.BgPrompt.Transparent");
        else r.Invoke("Edt.BgPrompt.Image");
        r.AssertGate(true);

        r.Invoke("Edt.Undo");
        r.AssertGate(false);
        Assert.Equal("#000000", r.Model.Background);
        Assert.Empty(r.Model.Elements);

        r.Invoke("Edt.Redo");
        r.AssertGate(true);
    }

    [Fact]
    public void E02_Image_SaveAs_Reopen_KeepsImageAtIndexZero()
    {
        using var r = new Rig();
        UseImage(r);
        r.Invoke("Edt.BgPrompt.Image");
        var path = Path.Combine(r.Dir, "e02-image.otheme");
        EditorE2EKit.SaveTo(r.Ui, r.W, path);
        var (w2, doc2) = EditorE2EKit.ReopenAndLoad(r.Ui, path);
        try
        {
            var img = Assert.IsType<OpenImageElement>(doc2.Model.Elements[0]);
            Assert.True(doc2.Model.Assets.TryGetValue(img.Source, out var bytes));
            Assert.NotEmpty(bytes);
        }
        finally { EditorE2EKit.CloseAll(r.Ui, null, w2); }
    }

    [Theory]
    [InlineData("colour", "#FF123456")]
    [InlineData("transparent", "#00000000")]
    public void E02_Colour_Or_Transparent_PlusOneElement_SaveAs_Reopen_KeepsBackground(string choice, string expected)
    {
        using var r = new Rig();
        if (choice == "colour") RunColourDialog(r, Fixture, ok: true);
        else r.Invoke("Edt.BgPrompt.Transparent");
        r.Ui.Invoke(() => { r.Vm.MenuCommands["Add.Text"]!.Execute(null); return true; });
        r.Settle();
        Assert.Single(r.Model.Elements);
        var path = Path.Combine(r.Dir, "e02-" + choice + ".otheme");
        EditorE2EKit.SaveTo(r.Ui, r.W, path);
        var (w2, doc2) = EditorE2EKit.ReopenAndLoad(r.Ui, path);
        try
        {
            Assert.Equal(expected, doc2.Model.Background);
            Assert.Single(doc2.Model.Elements);
        }
        finally { EditorE2EKit.CloseAll(r.Ui, null, w2); }
    }

    // Documents the known difference vs the old app (old saved a colour-only theme); rule owned by T534 (E24).
    [Fact]
    public void E02_ColourOnly_Save_IsRefused_NoFileWritten()
    {
        using var r = new Rig();
        RunColourDialog(r, Fixture, ok: true);
        r.AssertGate(true);
        var path = Path.Combine(r.Dir, "e02-colour-only.otheme");
        var said = new List<string>();
        r.Ui.Invoke(() => { r.Vm.MessageRaised += (k, _) => said.Add(k); ((EditorWindow)r.W).SavePathOverride = () => path; ((EditorWindow)r.W).ShowNoticeOverride = _ => { }; r.Vm.MenuCommands["File.SaveAs"]!.Execute(null); return true; });
        Assert.False(File.Exists(path));
        Assert.Contains("edt.msg.save.empty", said);
    }
}
