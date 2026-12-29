// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T522 (S50 E12): Add > Animation through the real EditorWindow via peers.
// OLD behaviour: ThemeStudio MainViewModel.Items.cs:262,289,307: pick a file, convert with progress, add the video;
// only one animation per theme (second add = notice). S: state + progress dialog percent/cancel. F: one video asset.
// The video tool is the only double (external ffmpeg/ffprobe boundary).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E12AddVideoE2ETests
{
    private const int WaitMs = 5000;

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public int ConvertExit;
        public double ReportPercent = 50;
        public ManualResetEventSlim? Gate;
        public readonly byte[] Converted = Mp4(1);
        private int _probes;

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                // Source differs from the 320x240 canvas (forces a convert); the converted result matches it.
                return new VideoToolOutput(0, _probes++ == 0 ? "640x480\r\n" : "320x240\r\n", "");
            if (args.Contains("-frames:v")) // T617: still extraction before the adjust dialog
            {
                var png = args[^2];
                Directory.CreateDirectory(Path.GetDirectoryName(png)!);
                File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg=="));
                return new VideoToolOutput(0, "", "");
            }
            Progress?.Report(ReportPercent);
            Gate?.Wait(TimeSpan.FromSeconds(20));
            if (ConvertExit != 0) return new VideoToolOutput(ConvertExit, "", "boom");
            var output = args[^2];
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, Converted);
            return new VideoToolOutput(0, "", "");
        }

        public bool FileExists(string path) =>
            path == Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe") || path == Path.Combine(AppContext.BaseDirectory, "ffprobe.exe") || File.Exists(path);

        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private sealed class Run
    {
        public readonly FakeHost Host = new();
        public readonly ManualResetEventSlim Closed = new();
        public VideoProgressWindow? Dialog;
        public int Picks;
        public string? PickPath;
    }

    private static byte[] Mp4(byte salt)
    {
        var b = new byte[16];
        b[4] = (byte)'f'; b[5] = (byte)'t'; b[6] = (byte)'y'; b[7] = (byte)'p'; b[8] = salt;
        return b;
    }

    private static EditorDocument Fixture(bool withVideo = false)
    {
        var model = new OpenThemeDocument
        {
            Name = "E2E12",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = withVideo ? new Dictionary<string, byte[]> { ["old.mp4"] = Mp4(3) } : new Dictionary<string, byte[]>(),
            Elements = withVideo
                ? new OpenElement[] { new OpenVideoElement { Kind = "video", Id = "v1", Title = "v1", Source = "old.mp4", Fit = "cover", Visible = true, Alpha = 255 } }
                : Array.Empty<OpenElement>(),
        };
        return new EditorDocument(model, new FixedClock());
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E12"), name);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static int Count(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Elements.Count);
    private static int Assets(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Model.Assets.Count);
    private static OpenVideoElement[] Videos(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => w.Document!.Elements.OfType<OpenVideoElement>().ToArray());

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    private static void Invoke(UIElement el) =>
        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(el)!.GetPattern(PatternInterface.Invoke)).Invoke();

    // Peer Invoke only posts the click, so a modal progress dialog never blocks this call.
    private static void AddAnimation(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Add");
        ui.Invoke(() =>
        {
            Invoke((UIElement)(FindLogical(w, "Edt.Tb.Add.Animation") ?? throw new InvalidOperationException("Edt.Tb.Add.Animation")));
            return true;
        });
        Drain(ui, w);
    }

    // Called from the test thread (not nested in ui.Invoke): returns even while the modal progress dialog is open.
    private static void Drain(UiSession ui, EditorWindow w) =>
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static bool Wait(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddMilliseconds(WaitMs);
        while (DateTime.UtcNow < end)
        {
            if (condition()) return true;
            Thread.Sleep(25);
        }
        return condition();
    }

    private static string Message(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => (EditorE2EKit.FindById(w, "Edt.Status.Message") as TextBlock)?.Text ?? "");

    private static void CanvasPng(UiSession ui, EditorWindow w, string name) =>
        ui.Invoke(() =>
        {
            var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var fs = File.Create(Shot(name));
            enc.Save(fs);
            return true;
        });

    private static void WithEditor(EditorDocument doc, Action<UiSession, EditorWindow, Run, string> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, doc);
        var dir = EditorE2EKit.TempDir();
        var run = new Run();
        try
        {
            run.PickPath = Path.Combine(dir, "clip.mp4");
            File.WriteAllBytes(run.PickPath, Mp4(2));
            // All seams are always set, so that no file dialog can block the run.
            ui.Invoke(() =>
            {
                w.VideoToolHostOverride = run.Host;
                w.VideoOutputDirectoryOverride = Path.Combine(dir, "out");
                w.AddAssetPathOverride = () => { run.Picks++; return run.PickPath; };
                w.ShowNoticeOverride = _ => { };
                w.VideoAdjustOverride = (_, _, _) => new VideoTransform(); // T617: answer Apply (identity), no modal dialog
                w.VideoProgressDialogFactory = d => { run.Dialog = d; d.Closed += (_, _) => run.Closed.Set(); };
                return true;
            });
            body(ui, w, run, dir);
        }
        finally
        {
            run.Host.Gate?.Set();
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    [Fact]
    public void E12_AddVideo_Picks_File_Adds_Video_With_Asset_One_Undo_Step() => WithEditor(Fixture(), (ui, w, run, _) =>
    {
        int n0 = Count(ui, w), d0 = UndoDepth(ui, w);

        AddAnimation(ui, w);
        var imported = Wait(() => run.Closed.IsSet && Videos(ui, w).Length == 1);
        Drain(ui, w);
        CanvasPng(ui, w, "E12-canvas.png");
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E12-after-add.png"));

        Assert.Equal(1, run.Picks);
        Assert.True(imported, "no import: progress dialog / video element missing");
        Assert.Equal(n0 + 1, Count(ui, w));
        var video = Assert.Single(Videos(ui, w));
        Assert.False(string.IsNullOrEmpty(video.Source), "video element has no source");
        Assert.Equal(run.Host.Converted, ui.Invoke(() => w.Document!.Model.Assets[video.Source!]));
        Assert.Equal("cover", video.Fit);
        Assert.Equal(d0 + 1, UndoDepth(ui, w));
        ui.Invoke(() => { EditorE2EKit.Vm(w).MenuCommands["History.Undo"]!.Execute(null); return true; });
        Assert.Equal(n0, Count(ui, w));
    });

    [Fact]
    public void E12_Progress_Dialog_Shows_Percent_And_Cancel_Changes_Nothing() => WithEditor(Fixture(), (ui, w, run, _) =>
    {
        var gate = run.Host.Gate = new ManualResetEventSlim();
        int n0 = Count(ui, w), d0 = UndoDepth(ui, w), a0 = Assets(ui, w);

        AddAnimation(ui, w);

        Assert.True(Wait(() => run.Dialog is not null && ui.Invoke(() => run.Dialog!.IsVisible)), "progress dialog did not open");
        var dlg = run.Dialog!;
        Assert.True(Wait(() => ui.Invoke(() => ((ProgressBar)dlg.FindName("ProgressBar")).Value == 50)), "percent not shown");
        Assert.Contains("50", ui.Invoke(() => ((TextBlock)dlg.FindName("PercentText")).Text));
        EditorE2EKit.CaptureWindowPng(ui, dlg, Shot("E12-progress.png"));

        ui.Invoke(() => { Invoke((Button)dlg.FindName("CancelButton")); return true; });
        gate.Set();
        Assert.True(run.Closed.Wait(WaitMs), "cancel did not close the dialog");
        Drain(ui, w);

        Assert.Equal(n0, Count(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Equal(a0, Assets(ui, w));
    });

    [Fact]
    public void E12_Convert_Failure_Shows_Error_And_Leaves_Model() => WithEditor(Fixture(), (ui, w, run, _) =>
    {
        run.Host.ConvertExit = 1;
        int n0 = Count(ui, w), d0 = UndoDepth(ui, w), a0 = Assets(ui, w);

        AddAnimation(ui, w);
        var reported = Wait(() => run.Closed.IsSet && Message(ui, w).Contains("clip.mp4"));
        Drain(ui, w);
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E12-convert-fail.png"));

        Assert.True(reported, "no convert error message");
        Assert.Equal(n0, Count(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Equal(a0, Assets(ui, w));
    });

    [Fact]
    public void E12_Picker_Cancel_Changes_Nothing() => WithEditor(Fixture(), (ui, w, run, _) =>
    {
        run.PickPath = null;
        int n0 = Count(ui, w), d0 = UndoDepth(ui, w), a0 = Assets(ui, w);

        AddAnimation(ui, w);

        Assert.Equal(1, run.Picks);
        Assert.Null(run.Dialog);
        Assert.Equal(n0, Count(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Equal(a0, Assets(ui, w));
    });

    [Fact]
    public void E12_Second_Animation_Shows_Notice_And_Adds_Nothing() => WithEditor(Fixture(withVideo: true), (ui, w, run, _) =>
    {
        int n0 = Count(ui, w), d0 = UndoDepth(ui, w), a0 = Assets(ui, w);
        var message = Message(ui, w);

        AddAnimation(ui, w);
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E12-second.png"));

        Assert.NotEqual(message, Message(ui, w));
        Assert.Equal(ui.Invoke(() => OpenTurzx.App.Editor.Infrastructure.DialogHelper.T("edt.msg.animexists")), Message(ui, w));
        Assert.Null(run.Dialog);
        Assert.Equal(n0, Count(ui, w));
        Assert.Equal(d0, UndoDepth(ui, w));
        Assert.Equal(a0, Assets(ui, w));
    });

    [Fact]
    public void E12_Save_Reopen_Keeps_One_Video_Asset_And_Properties() => WithEditor(Fixture(), (ui, w, run, dir) =>
    {
        AddAnimation(ui, w);
        Wait(() => run.Closed.IsSet && Videos(ui, w).Length == 1);
        Drain(ui, w);
        var before = Assert.Single(Videos(ui, w));

        var saved = Path.Combine(dir, "e12.otheme");
        EditorE2EKit.SaveTo(ui, w, saved);
        var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, saved);
        try
        {
            var after = Assert.Single(ui.Invoke(() => doc2.Elements.OfType<OpenVideoElement>().ToArray()));
            Assert.False(string.IsNullOrEmpty(after.Source), "saved video element has no source");
            Assert.Equal((before.Id, before.Source, before.X, before.Y, before.Fit, before.Turn),
                (after.Id, after.Source, after.X, after.Y, after.Fit, after.Turn));
            Assert.Equal((before.CropX, before.CropY, before.CropW, before.CropH, before.PortraitMode),
                (after.CropX, after.CropY, after.CropW, after.CropH, after.PortraitMode));
            Assert.Equal(run.Host.Converted, doc2.Model.Assets[after.Source!]);
            Assert.Single(doc2.Model.Assets.Keys, k => k.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
            CanvasPng(ui, w2, "E12-reopen-canvas.png");
        }
        finally { EditorE2EKit.CloseAll(ui, null, w2); }
    });
}
