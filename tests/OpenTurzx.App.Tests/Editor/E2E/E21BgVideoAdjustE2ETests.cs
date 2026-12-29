// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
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
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T531 (S50 E21): Background > Video (with the adjust step) through the real EditorWindow via peers/seams.
// OLD behaviour: ThemeStudio MainViewModel.Items.cs LoadAnimation(background) (video is the background, one only);
// MainViewModel.Adjust.cs ReAdjustVideo (Adjust on an existing background video re-encodes it, cancel = no change).
// ffmpeg is faked (IVideoToolHost), the adjust and progress dialogs are replaced by the product seams.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E21BgVideoAdjustE2ETests
{
    private const uint Red = 0xFFFF0000;
    private const uint Blue = 0xFF0000FF;

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Blank() => new(new OpenThemeDocument
    {
        Name = "E2E21",
        Canvas = new OpenCanvas { Width = 320, Height = 240 },
    }, new FixedClock());

    private static byte[] TwoTonePng(int width, int height)
    {
        var px = Enumerable.Range(0, width * height).Select(i => i < width * (height / 2) ? Red : Blue).ToArray();
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, px, width * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static byte[] Mp4(byte salt)
    {
        var b = new byte[16];
        b[4] = (byte)'f'; b[5] = (byte)'t'; b[6] = (byte)'y'; b[7] = (byte)'p'; b[8] = salt;
        return b;
    }

    // Source and result are both 320x240; a still run writes a red-over-blue frame, a convert run a marked blob.
    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public readonly List<List<string>> Converts = new();
        public int StillExit;
        public readonly byte[] Converted = Mp4(9);
        private readonly byte[] _still = TwoTonePng(320, 240);
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"),
        };

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                return new VideoToolOutput(0, "320x240\r\n", "");
            var output = args[^2];
            var still = output.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            if (still && StillExit != 0) return new VideoToolOutput(StillExit, "", "boom");
            if (!still) Converts.Add(args.ToList());
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, still ? _still : Converted);
            _files.Add(output);
            return new VideoToolOutput(0, "", "");
        }

        public bool FileExists(string path) => _files.Contains(path);
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private sealed class Rig
    {
        public required UiSession Ui;
        public required EditorWindow W;
        public required string Dir;
        public readonly FakeHost Host = new();
        public string? Video;
        public VideoTransform? Transform = new();
        public readonly List<(int Width, int Height)> Adjusts = new();

        public string Pick(string name, byte salt)
        {
            var path = Path.Combine(Dir, name);
            File.WriteAllBytes(path, Mp4(salt));
            return Video = path;
        }

        public T Read<T>(Func<EditorDocument, T> read) => Ui.Invoke(() => read(W.Document!));
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E21"), name);

    private static void WithEditor(Action<Rig> body)
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Blank());
        var dir = EditorE2EKit.TempDir();
        var rig = new Rig { Ui = ui, W = w, Dir = dir };
        try
        {
            ui.Invoke(() =>
            {
                w.VideoToolHostOverride = rig.Host;
                w.VideoOutputDirectoryOverride = Path.Combine(dir, "out");
                w.PickBackgroundVideoOverride = () => rig.Video;
                w.VideoAdjustOverride = (_, width, height) => { rig.Adjusts.Add((width, height)); return rig.Transform; };
                w.ShowProgressDialog = _ => true;
                w.ShowNoticeOverride = _ => { };
                return true;
            });
            body(rig);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    private static void Drain(EditorWindow w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    // Toolbar: open the Background flyout, then invoke the item.
    private static void BackgroundMenu(UiSession ui, EditorWindow w, string item)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Background");
        ui.Invoke(() =>
        {
            Drain(w);
            var el = FindLogical(w, "Edt.Tb.Background." + item) ?? throw new InvalidOperationException(item);
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(el)!.GetPattern(PatternInterface.Invoke)).Invoke();
            Drain(w);
            return true;
        });
    }

    private static void Scrub(UiSession ui, EditorWindow w, double minutes) => ui.Invoke(() =>
    {
        var slider = (UIElement)EditorE2EKit.FindById(w, "Edt.Scrub")!;
        ((IRangeValueProvider)UIElementAutomationPeer.CreatePeerForElement(slider)!.GetPattern(PatternInterface.RangeValue)).SetValue(minutes);
        Drain(w);
        return true;
    });

    // (pixel near the top, pixel near the bottom) of the rendered editor canvas.
    private static (uint Top, uint Bottom) Canvas(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        Drain(w);
        var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        var px = new uint[bgra.PixelWidth * bgra.PixelHeight];
        bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
        int x = bgra.PixelWidth / 2;
        return (px[bgra.PixelHeight / 10 * bgra.PixelWidth + x], px[bgra.PixelHeight * 9 / 10 * bgra.PixelWidth + x]);
    });

    private static void Capture(UiSession ui, EditorWindow w, string prefix)
    {
        EditorE2EKit.CaptureWindowPng(ui, w, Shot(prefix + "-window.png"));
        var canvas = ui.Invoke(() => (FrameworkElement)EditorE2EKit.FindById(w, "Edt.Canvas")!);
        EditorE2EKit.CapturePng(ui, canvas, Shot(prefix + "-canvas.png"));
    }

    private static OpenVideoElement Video(Rig r) => r.Read(d => Assert.IsType<OpenVideoElement>(d.Elements[0]));

    private static object Fields(OpenVideoElement v) =>
        (v.Source, v.Still, v.ExternalPath, v.Fit, v.CropX, v.CropY, v.CropW, v.CropH, v.Turn, v.PortraitMode, v.X, v.Y, v.Visible);

    [Fact]
    public void E21_Video_Is_Index0_Replaces_Other_Background_And_Scrub_Keeps_Frame_Shown() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        var picture = Path.Combine(r.Dir, "photo.png");
        File.WriteAllBytes(picture, TwoTonePng(64, 64));
        ui.Invoke(() => { w.PickImageOverride = () => picture; w.AdjustOverride = (_, _, _) => File.ReadAllBytes(picture); return true; });
        BackgroundMenu(ui, w, "Image");
        r.Read(d => Assert.IsType<OpenImageElement>(d.Elements[0]));

        r.Pick("clip.mp4", 1);
        var depth = r.Read(d => d.History.UndoDepth);
        BackgroundMenu(ui, w, "Video");

        var first = Video(r);
        Assert.Equal("clip.mp4", first.Source);
        Assert.Equal("clip.still.png", first.Still);
        Assert.Equal("cover", first.Fit);
        Assert.Single(r.Read(d => d.Elements.ToList()));
        Assert.Equal(Mp4(1), r.Read(d => d.Model.Assets["clip.mp4"]));
        Assert.Equal(depth + 1, r.Read(d => d.History.UndoDepth));
        Assert.Equal((320, 240), Assert.Single(r.Adjusts));
        Assert.Equal((Red, Blue), Canvas(ui, w));

        Scrub(ui, w, 360);
        Assert.Equal(TimeSpan.FromHours(6), ui.Invoke(() => w.PreviewLocalNow().TimeOfDay));
        Assert.Equal((Red, Blue), Canvas(ui, w));
        Capture(ui, w, "e21-video");

        r.Pick("other.mp4", 2);
        BackgroundMenu(ui, w, "Video");
        Assert.Equal("other.mp4", Video(r).Source);
        Assert.Single(r.Read(d => d.Elements.OfType<OpenVideoElement>().ToList()));
        Assert.Single(r.Read(d => d.Elements.ToList()));

        ui.Invoke(() => { EditorE2EKit.Vm(w).MenuCommands["History.Undo"]!.Execute(null); return true; });
        Assert.Equal("clip.mp4", Video(r).Source);
        ui.Invoke(() => { EditorE2EKit.Vm(w).MenuCommands["History.Undo"]!.Execute(null); return true; });
        r.Read(d => Assert.IsType<OpenImageElement>(d.Elements[0]));
    });

    [Fact]
    public void E21_Adjust_Transform_Is_Baked_And_Save_Reopen_Keeps_Video() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        r.Transform = new VideoTransform(1, new System.Drawing.Rectangle(-160, -60, 640, 480));
        r.Pick("clip.mp4", 1);
        BackgroundMenu(ui, w, "Video");

        var args = Assert.Single(r.Host.Converts);
        var filter = args[args.IndexOf("-vf") + 1];
        Assert.Equal("transpose=1,crop=iw*320/640:ih*240/480:iw*160/640:ih*60/480,scale=320:240,setsar=1:1", filter);

        var before = Video(r);
        Assert.StartsWith("clip.mp4", before.Source);
        Assert.NotEqual("clip.mp4", before.Source);
        Assert.Equal(r.Host.Converted, r.Read(d => d.Model.Assets[before.Source!]));

        var path = Path.Combine(r.Dir, "e21.otheme");
        EditorE2EKit.SaveTo(ui, w, path);
        var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
        try
        {
            var after = ui.Invoke(() => Assert.IsType<OpenVideoElement>(doc2.Elements[0]));
            Assert.Equal(Fields(before), Fields(after));
            Assert.Equal(r.Host.Converted, ui.Invoke(() => doc2.Model.Assets[after.Source!]));
            Assert.True(ui.Invoke(() => doc2.Model.Assets.ContainsKey(after.Still!)));
            Assert.Equal((Red, Blue), Canvas(ui, w2));
            Capture(ui, w2, "e21-reopened");
        }
        finally { EditorE2EKit.CloseAll(ui, null, w2); }
    });

    [Fact]
    public void E21_Adjust_Cancel_Leaves_Model_Unchanged() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        r.Transform = null;
        r.Pick("clip.mp4", 1);
        var depth = r.Read(d => d.History.UndoDepth);
        BackgroundMenu(ui, w, "Video");

        Assert.Single(r.Adjusts);
        Assert.Empty(r.Read(d => d.Elements.ToList()));
        Assert.Empty(r.Read(d => d.Model.Assets.Keys.ToList()));
        Assert.Equal(depth, r.Read(d => d.History.UndoDepth));
        Assert.Empty(r.Host.Converts);
    });

    [Fact]
    public void E21_Unreadable_Video_Shows_Msg_With_File_Name_And_Leaves_Model() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        r.Host.StillExit = 1;
        r.Pick("broken.mp4", 1);
        var depth = r.Read(d => d.History.UndoDepth);
        BackgroundMenu(ui, w, "Video");

        var message = ui.Invoke(() => (EditorE2EKit.FindById(w, "Edt.Status.Message") as TextBlock)?.Text ?? "");
        Assert.Contains("broken.mp4", message);
        Assert.Empty(r.Adjusts);
        Assert.Empty(r.Read(d => d.Elements.ToList()));
        Assert.Equal(depth, r.Read(d => d.History.UndoDepth));
    });

    private static (List<string> Assets, object Video, int Depth) Snapshot(Rig r) =>
        (r.Read(d => d.Model.Assets.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList()), Fields(Video(r)), r.Read(d => d.History.UndoDepth));

    private static void AssertUnchanged(Rig r, (List<string> Assets, object Video, int Depth) before)
    {
        var after = Snapshot(r);
        Assert.Equal(before.Assets, after.Assets);
        Assert.Equal(before.Video, after.Video);
        Assert.Equal(before.Depth, after.Depth);
    }

    private static void AssertNoRunDirectories(Rig r)
    {
        var outDir = Path.Combine(r.Dir, "out");
        if (Directory.Exists(outDir)) Assert.Empty(Directory.GetDirectories(outDir));
    }

    private static string InputOf(List<string> args) => args[args.IndexOf("-i") + 1];

    [Fact]
    public void E21_Readjust_Cancel_Or_Still_Failure_Changes_Nothing() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        var picked = r.Pick("clip.mp4", 1);
        BackgroundMenu(ui, w, "Video");
        var before = Snapshot(r);

        r.Transform = null;
        BackgroundMenu(ui, w, "Adjust");
        Assert.Equal(2, r.Adjusts.Count);
        AssertUnchanged(r, before);

        r.Host.StillExit = 1;
        BackgroundMenu(ui, w, "Adjust");
        var message = ui.Invoke(() => (EditorE2EKit.FindById(w, "Edt.Status.Message") as TextBlock)?.Text ?? "");
        Assert.Contains("clip.mp4", message);
        AssertUnchanged(r, before);
        Assert.Empty(r.Host.Converts);
        AssertNoRunDirectories(r);
        Assert.True(File.Exists(picked));
    });

    [Fact]
    public void E21_Readjust_Unwritable_Temp_Shows_Msg_And_Changes_Nothing() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        var picked = r.Pick("clip.mp4", 1);
        BackgroundMenu(ui, w, "Video");
        var before = Snapshot(r);
        File.Delete(picked);
        var blocker = Path.Combine(r.Dir, "blocker");
        File.WriteAllBytes(blocker, Mp4(3));
        ui.Invoke(() => w.VideoOutputDirectoryOverride = blocker);

        BackgroundMenu(ui, w, "Adjust");

        var message = ui.Invoke(() => (EditorE2EKit.FindById(w, "Edt.Status.Message") as TextBlock)?.Text ?? "");
        Assert.Contains("clip.mp4", message);
        Assert.Single(r.Adjusts);
        AssertUnchanged(r, before);
    });

    [Fact]
    public void E21_Readjust_Is_One_Undo_Step_From_The_Picked_File() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        var picked = r.Pick("clip.mp4", 1);
        BackgroundMenu(ui, w, "Video");
        var first = Video(r);
        var depth = r.Read(d => d.History.UndoDepth);

        r.Transform = new VideoTransform(1);
        BackgroundMenu(ui, w, "Adjust");

        Assert.Equal(picked, InputOf(Assert.Single(r.Host.Converts)));
        var second = Video(r);
        Assert.NotEqual(first.Source, second.Source);
        Assert.Equal(r.Host.Converted, r.Read(d => d.Model.Assets[second.Source!]));
        Assert.True(r.Read(d => d.Model.Assets.ContainsKey(second.Still!)));
        Assert.Single(r.Read(d => d.Elements.ToList()));
        Assert.Equal(depth + 1, r.Read(d => d.History.UndoDepth));
        Assert.True(File.Exists(picked));
        AssertNoRunDirectories(r);

        ui.Invoke(() => { EditorE2EKit.Vm(w).MenuCommands["History.Undo"]!.Execute(null); return true; });
        Assert.Equal((first.Source, first.Still), (Video(r).Source, Video(r).Still));
    });

    [Fact]
    public void E21_Readjust_Reopened_Theme_Uses_Temp_Copy_Of_Asset() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        var picked = r.Pick("clip.mp4", 1);
        BackgroundMenu(ui, w, "Video");
        File.Delete(picked);
        var path = Path.Combine(r.Dir, "readjust.otheme");
        EditorE2EKit.SaveTo(ui, w, path);
        var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
        try
        {
            var outDir = Path.Combine(r.Dir, "out");
            ui.Invoke(() =>
            {
                w2.VideoToolHostOverride = r.Host;
                w2.VideoOutputDirectoryOverride = outDir;
                w2.VideoAdjustOverride = (_, width, height) => { r.Adjusts.Add((width, height)); return r.Transform; };
                w2.ShowProgressDialog = _ => true;
                w2.ShowNoticeOverride = _ => { };
                return true;
            });
            r.Transform = new VideoTransform(1);
            BackgroundMenu(ui, w2, "Adjust");

            var input = InputOf(Assert.Single(r.Host.Converts));
            Assert.StartsWith(outDir, input);
            Assert.False(File.Exists(input));
            Assert.Empty(Directory.GetDirectories(outDir));
            var source = ui.Invoke(() => Assert.IsType<OpenVideoElement>(doc2.Elements[0]).Source!);
            Assert.StartsWith("clip.mp4", source);
            Assert.NotEqual("clip.mp4", source);
            Assert.Equal(r.Host.Converted, ui.Invoke(() => doc2.Model.Assets[source]));
        }
        finally { EditorE2EKit.CloseAll(ui, null, w2); }
    });

    // Old ReAdjustVideo re-adjusts the existing background video through Background > Adjust.
    [Fact]
    public void E21_Background_Adjust_Readjusts_Existing_Video() => WithEditor(r =>
    {
        var (ui, w) = (r.Ui, r.W);
        r.Pick("clip.mp4", 1);
        BackgroundMenu(ui, w, "Video");
        Assert.Equal("clip.mp4", Video(r).Source);

        // Picture for the user decision: the Background flyout with a video background.
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Background");
        var (flyout, enabled) = ui.Invoke(() =>
        {
            Drain(w);
            var button = FindLogical(w, "Edt.Tb.Background.Adjust")!;
            DependencyObject node = button;
            while (node is not Popup) node = LogicalTreeHelper.GetParent(node);
            return ((FrameworkElement)((Popup)node).Child, button.IsEnabled);
        });
        EditorE2EKit.CapturePng(ui, flyout, Shot("e21-adjust-menu-video-bg.png"));
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Background");

        Assert.True(enabled, "Background > Adjust is disabled for a background video (old Theme Studio re-adjusts it).");
        r.Transform = new VideoTransform(1);
        BackgroundMenu(ui, w, "Adjust");
        Assert.Equal(2, r.Adjusts.Count);
        Assert.NotEqual("clip.mp4", Video(r).Source);
    });
}
