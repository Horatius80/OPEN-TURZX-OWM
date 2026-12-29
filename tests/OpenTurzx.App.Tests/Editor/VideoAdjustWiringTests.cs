// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T617: every video pick asks the adjust dialog (VideoAdjustOverride seam) before any conversion.
[Collection("Views")]
public class VideoAdjustWiringTests
{
    private const string AssetPick = "asset";
    private const string AnimationPick = "Add.Animation";
    private const string BackgroundPick = "Background.Video";

    private sealed class MemClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero); }

    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string Exe, List<string> Args)> Runs = new();
        public int SrcW = 320, SrcH = 240, ResW = 480, ResH = 1920;
        public int StillExit;
        public int StillsBeforeFail;
        private int _probes;
        public Thread? StillThread;
        public ManualResetEventSlim? StillGate;
        public readonly ManualResetEventSlim StillStarted = new();

        public FakeHost()
        {
            Files.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
            Files.Add(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"));
        }

        private IEnumerable<List<string>> Ffmpeg => Runs.Where(r => r.Exe.EndsWith("ffmpeg.exe", StringComparison.OrdinalIgnoreCase)).Select(r => r.Args);
        public List<List<string>> Stills => Ffmpeg.Where(a => a.Contains("-frames:v")).ToList();
        public List<List<string>> Conversions => Ffmpeg.Where(a => !a.Contains("-frames:v")).ToList();

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            Runs.Add((exePath, args.ToList()));
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                return _probes++ == 0 ? new VideoToolOutput(0, SrcW + "x" + SrcH + "\r\n", "") : new VideoToolOutput(0, ResW + "x" + ResH + "\r\n", "");
            var still = args.Contains("-frames:v");
            if (still)
            {
                StillThread = Thread.CurrentThread;
                StillStarted.Set();
                StillGate?.Wait(10000);
            }
            if (still && StillExit != 0 && Stills.Count > StillsBeforeFail) return new VideoToolOutput(StillExit, "", "boom");
            var output = args[^2];
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, still ? Png(SrcW, SrcH) : Mp4(7));
            Files.Add(output);
            return new VideoToolOutput(0, "", "");
        }

        public bool FileExists(string path) => Files.Contains(path);
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private static byte[] Png(int w, int h)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, new byte[w * h * 4], w * 4);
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

    private sealed record AdjustCall(int SourceW, int SourceH, int ThemeW, int ThemeH, bool OnUiThread, int ConversionsBefore);

    private sealed class Rig : IDisposable
    {
        public readonly UiSession Ui = new();
        public EditorWindowOpener Opener = null!;
        public EditorWindow W = null!;
        public EditorDocument Doc = null!;
        public readonly string Dir = Path.Combine(Path.GetTempPath(), "t617-" + Guid.NewGuid().ToString("N"));
        public string OutDir => Path.Combine(Dir, "out");
        public readonly List<AdjustCall> Calls = new();
        public string? BgBefore;
        public int ElementsBefore;

        public Rig(FakeHost host, VideoTransform? answer, string fileName = "clip.mp4")
        {
            Directory.CreateDirectory(OutDir);
            var file = Path.Combine(Dir, fileName);
            File.WriteAllBytes(file, Mp4(2));
            EditorDocument New() => new(new OpenThemeDocument { Name = "T617", Canvas = new OpenCanvas { Width = 480, Height = 1920 } }, new MemClock());
            Opener = new EditorWindowOpener(() => null, _ => New(), () => New(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
            Ui.Invoke(() =>
            {
                Opener.OpenTheme("Alpha");
                W = Opener.Windows[0];
                Doc = W.Document!;
                W.VideoToolHostOverride = host;
                W.VideoOutputDirectoryOverride = OutDir;
                W.AddAssetPathOverride = () => file;
                W.PickBackgroundVideoOverride = () => file;
                W.ShowProgressDialog = _ => null;
                W.VideoAdjustOverride = (src, w, h) =>
                {
                    Calls.Add(new AdjustCall(src.PixelWidth, src.PixelHeight, w, h, W.Dispatcher.CheckAccess(), host.Conversions.Count));
                    return answer;
                };
                BgBefore = Doc.Model.Background;
                ElementsBefore = Doc.Model.Elements.Count;
                return true;
            });
        }

        public void Pick(string pick) => Ui.Invoke(() =>
        {
            if (pick == AssetPick)
            {
                Find(W, "Edt.Assets.Import")!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return true;
            }
            var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(W)!;
            vm.MenuCommands[pick]!.Execute(null);
            return true;
        });

        public int Assets => Ui.Invoke(() => Doc.Model.Assets.Count);
        public int Elements => Ui.Invoke(() => Doc.Model.Elements.Count);
        public string Background => Ui.Invoke(() => Doc.Model.Background);
        public bool CanUndo => Ui.Invoke(() => Doc.History.CanUndo);
        public string Report => Ui.Invoke(() => ((TextBox)W.FindName("ReportBox")).Text);

        public void AssertNothingImported()
        {
            Assert.Equal(0, Assets);
            Assert.Equal(BgBefore, Background);
            Assert.Equal(ElementsBefore, Elements);
            Assert.False(CanUndo);
            Assert.Empty(Directory.GetFileSystemEntries(OutDir));
        }

        public void Dispose()
        {
            Ui.Invoke(() => { Opener.CloseAll(); return true; });
            Ui.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(c, id) is { } r) return r;
        return null;
    }

    [Theory]
    [InlineData(AssetPick)]
    [InlineData(AnimationPick)]
    [InlineData(BackgroundPick)]
    public void Cancel_NoConversion_NothingImported(string pick)
    {
        var host = new FakeHost();
        using var rig = new Rig(host, answer: null);
        rig.Pick(pick);
        Assert.Single(rig.Calls);
        Assert.Single(host.Stills);
        Assert.Empty(host.Conversions);
        rig.AssertNothingImported();
    }

    [Theory]
    [InlineData(AssetPick)]
    [InlineData(AnimationPick)]
    [InlineData(BackgroundPick)]
    public void Apply_Rotation_ReachesConverterArgs_DialogGetsStillAndThemeSize(string pick)
    {
        var host = new FakeHost();
        using var rig = new Rig(host, new VideoTransform(1));
        rig.Pick(pick);
        Assert.Equal(new AdjustCall(320, 240, 480, 1920, true, 0), Assert.Single(rig.Calls));
        var args = Assert.Single(host.Conversions);
        Assert.StartsWith("transpose=1,", args[args.IndexOf("-vf") + 1]);
        Assert.True(rig.Assets > 0, "nothing imported");
    }

    [Theory]
    [InlineData(AssetPick)]
    [InlineData(AnimationPick)]
    [InlineData(BackgroundPick)]
    public void Apply_Placement_ReachesConverterArgsAsCrop(string pick)
    {
        var host = new FakeHost();
        using var rig = new Rig(host, new VideoTransform(0, new System.Drawing.Rectangle(-240, 0, 960, 1920)));
        rig.Pick(pick);
        var args = Assert.Single(host.Conversions);
        Assert.StartsWith("crop=iw*480/960:ih*1920/1920:iw*240/960:ih*0/1920,", args[args.IndexOf("-vf") + 1]);
        Assert.True(rig.Assets > 0, "nothing imported");
    }

    [Theory]
    [InlineData(AssetPick, 1)]
    [InlineData(AnimationPick, 1)]
    [InlineData(BackgroundPick, 2)] // video + still frame
    public void Apply_Identity_RightSizeMp4_NoConversion_Imported(string pick, int assets)
    {
        var host = new FakeHost { SrcW = 480, SrcH = 1920 };
        using var rig = new Rig(host, new VideoTransform());
        rig.Pick(pick);
        Assert.Single(rig.Calls);
        Assert.Empty(host.Conversions);
        Assert.Equal(assets, rig.Assets);
    }

    [Theory]
    [InlineData(AssetPick)]
    [InlineData(AnimationPick)]
    [InlineData(BackgroundPick)]
    public void StillFailure_NoDialog_ErrorReported_NothingImported(string pick)
    {
        var host = new FakeHost { StillExit = 1 };
        using var rig = new Rig(host, new VideoTransform(1));
        rig.Pick(pick);
        Assert.Empty(rig.Calls);
        Assert.Empty(host.Conversions);
        Assert.Contains("Check the video format", rig.Report);
        rig.AssertNothingImported();
    }

    [Fact]
    public void BackgroundStillFailureAfterConversion_ErrorReported_NothingImported()
    {
        var host = new FakeHost { StillExit = 1, StillsBeforeFail = 1 };
        using var rig = new Rig(host, new VideoTransform(1));
        rig.Pick(BackgroundPick);
        Assert.Single(rig.Calls);
        Assert.Single(host.Conversions);
        Assert.Contains("Check the video format", rig.Report);
        rig.AssertNothingImported();
    }

    // T741: Cancel/Close mapping of the adjust dialog outcome (no modal dialog in tests).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void VideoAdjustOutcome_TrueReturnsTransform_FalseAndNullReturnNull(bool? result)
    {
        var transform = new VideoTransform(1);
        var outcome = EditorWindow.VideoAdjustOutcome(result, transform);
        if (result == true)
        {
            Assert.NotNull(outcome);
            Assert.Equal(transform, outcome);
        }
        else
        {
            Assert.Null(outcome);
        }
    }

    [Fact]
    public void NonVideoAsset_NoDialog_NoStill_RawBytesImported()
    {
        var host = new FakeHost();
        using var rig = new Rig(host, answer: null, fileName: "pic.png");
        rig.Pick(AssetPick);
        Assert.Empty(rig.Calls);
        Assert.Empty(host.Runs);
        Assert.Equal(1, rig.Assets);
    }

    [Fact]
    public void StillExtraction_RunsOffUiThread()
    {
        var host = new FakeHost();
        using var rig = new Rig(host, answer: null);
        rig.Pick(AssetPick);
        var uiThread = rig.Ui.Invoke(() => Thread.CurrentThread);
        Assert.NotNull(host.StillThread);
        Assert.NotSame(uiThread, host.StillThread);
        Assert.True(Assert.Single(rig.Calls).OnUiThread);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowStillExtraction_UiStaysResponsive_CloseCancels(bool close)
    {
        var host = new FakeHost { StillGate = new ManualResetEventSlim() };
        using var rig = new Rig(host, new VideoTransform(1));
        Window? progress = null;
        rig.Ui.Invoke(() =>
        {
            rig.W.ShowProgressDialog = d => { progress ??= d; d.ShowActivated = false; return d.ShowDialog(); };
            return true;
        });
        var pick = Task.Run(() => rig.Pick(AssetPick));
        Assert.True(host.StillStarted.Wait(5000), "still extraction never started");

        var probe = Task.Run(() => rig.Ui.Invoke(() =>
        {
            if (close) progress!.Close();
            return progress!.IsVisible;
        }));
        var responsive = await Task.WhenAny(probe, Task.Delay(3000)) == probe;
        host.StillGate.Set();

        Assert.True(responsive, "UI thread blocked while the still is extracted");
        Assert.True(await probe, "progress dialog not open (or closed before the worker ended)");
        await pick.WaitAsync(TimeSpan.FromSeconds(10));
        if (!close)
        {
            Assert.Single(rig.Calls);
            Assert.True(rig.Assets > 0, "nothing imported");
            return;
        }
        Assert.Empty(rig.Calls);
        Assert.Empty(host.Conversions);
        Assert.DoesNotContain("Check the video format", rig.Report);
        rig.AssertNothingImported();
    }
}
