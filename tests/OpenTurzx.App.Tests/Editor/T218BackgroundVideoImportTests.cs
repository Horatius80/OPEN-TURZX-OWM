// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows.Controls;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T218: Background.Video goes through VideoImportRunner (fake host, no ffmpeg, no dialog, off-screen window).
[Collection("Views")]
public class T218BackgroundVideoImportTests
{
    private sealed class MemClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero); }

    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Exe, List<string> Args)> Runs = new();
        public int ConvertExit;
        public int StillExit;
        public bool StillThrows;
        public Action? OnConvert;
        // T875: thread of every ffmpeg call, split into conversion and still extraction.
        public List<Thread> ConvertThreads = new();
        public List<Thread> StillThreads = new();
        public byte[] StillBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==");
        public int SrcW = 320, SrcH = 240, ResW = 480, ResH = 1920;
        public byte[] Converted = Mp4(1);
        private int _probes;
        public void RestartProbes() => _probes = 0; // T875: the next probe sees the source size again

        public FakeHost(bool tools = true)
        {
            if (!tools) return;
            Files.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
            Files.Add(Path.Combine(AppContext.BaseDirectory, "ffprobe.exe"));
        }

        // T617: not counted: the source still extracted before the adjust dialog (first ffmpeg run of a pick).
        public int Converts => Runs.Where(r => r.Exe.EndsWith("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
            .SkipWhile((r, i) => i == 0 && r.Args.Contains("-frames:v")).Count();

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            Runs.Add((exePath, args.ToList()));
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                return _probes++ == 0 ? new VideoToolOutput(0, SrcW + "x" + SrcH + "\r\n", "") : new VideoToolOutput(0, ResW + "x" + ResH + "\r\n", "");
            var output = args[^2];
            if (output.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                StillThreads.Add(Thread.CurrentThread);
                if (StillThrows) throw new IOException("gone");
                if (StillExit != 0) return new VideoToolOutput(StillExit, "", "boom");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.WriteAllBytes(output, StillBytes);
                Files.Add(output);
                return new VideoToolOutput(0, "", "");
            }
            ConvertThreads.Add(Thread.CurrentThread);
            OnConvert?.Invoke();
            if (ConvertExit != 0) return new VideoToolOutput(ConvertExit, "", "boom");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, Converted);
            return new VideoToolOutput(0, "", "");
        }

        public bool FileExists(string path) => Files.Contains(path);
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    private static byte[] Mp4(byte salt)
    {
        var b = new byte[16];
        b[4] = (byte)'f'; b[5] = (byte)'t'; b[6] = (byte)'y'; b[7] = (byte)'p'; b[8] = salt;
        return b;
    }

    private sealed class Rig : IDisposable
    {
        public UiSession Ui = new();
        public EditorWindowOpener Opener = null!;
        public EditorWindow W = null!;
        public EditorDocument Doc = null!;
        public string Dir = Path.Combine(Path.GetTempPath(), "t218-" + Guid.NewGuid().ToString("N"));
        public string OutDir => Path.Combine(Dir, "out");
        public string BgBefore = "";
        public int ElementsBefore;

        public Rig(FakeHost host, string? name, byte[]? bytes)
        {
            Directory.CreateDirectory(OutDir);
            string? file = null;
            if (name is not null) { file = Path.Combine(Dir, name); File.WriteAllBytes(file, bytes!); }
            EditorDocument New() => new(new OpenThemeDocument { Name = "T218", Canvas = new OpenCanvas { Width = 480, Height = 1920 } }, new MemClock());
            Opener = new EditorWindowOpener(() => null, _ => New(), () => New(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
            Ui.Invoke(() =>
            {
                Opener.OpenTheme("Alpha");
                W = Opener.Windows[0];
                Doc = W.Document!;
                W.VideoToolHostOverride = host;
                W.VideoOutputDirectoryOverride = OutDir;
                W.PickBackgroundVideoOverride = () => file;
                W.VideoAdjustOverride = (_, _, _) => new VideoTransform(); // T617: answer Apply (identity), no modal dialog
                BgBefore = Doc.Model.Background;
                ElementsBefore = Doc.Model.Elements.Count;
                return true;
            });
        }

        public void Pick()
        {
            Ui.Invoke(() =>
            {
                var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(W)!;
                vm.MenuCommands["Background.Video"]!.Execute(null);
                return true;
            });
        }

        // T875: count import progress dialogs and show them off-screen without activation.
        public int ImportDialogs;
        public Thread WatchImport() => Ui.Invoke(() =>
        {
            W.VideoProgressDialogFactory = _ => ImportDialogs++;
            W.ShowProgressDialog = d => { d.ShowActivated = false; UiSession.PlaceOffscreen(d); return d.ShowDialog(); };
            return Thread.CurrentThread;
        });

        public void Readjust()
        {
            Ui.Invoke(() =>
            {
                typeof(EditorWindow).GetMethod("ReadjustBackgroundVideo", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(W, null);
                return true;
            });
        }

        public void CancelImport() =>
            typeof(EditorWindow).GetMethod("CancelVideoImport", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(W, null);

        public int Assets => Ui.Invoke(() => Doc.Model.Assets.Count);
        public int Elements => Ui.Invoke(() => Doc.Model.Elements.Count);
        public string Background => Ui.Invoke(() => Doc.Model.Background);
        public string Report => Ui.Invoke(() => ((TextBox)W.FindName("ReportBox")).Text);

        public void Dispose()
        {
            Ui.Invoke(() => { Opener.CloseAll(); return true; });
            Ui.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private void AssertUnchanged(Rig rig)
    {
        Assert.Equal(0, rig.Assets);
        Assert.Equal(rig.BgBefore, rig.Background);
        Assert.Equal(rig.ElementsBefore, rig.Elements);
        Assert.Contains("Check the video format", rig.Report);
        Assert.Empty(Directory.GetFileSystemEntries(rig.OutDir));
    }

    [Fact]
    public void WrongSizeMp4_ConvertedBytesStoredAsBackground_TempRemoved()
    {
        var host = new FakeHost { Converted = Mp4(7) };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.Pick();
        Assert.Equal(2, host.Converts);
        Assert.Equal(2, rig.Assets);
        Assert.Equal(Convert.ToBase64String(Mp4(7)), Convert.ToBase64String(rig.Ui.Invoke(() => rig.Doc.Model.Assets[VideoOf(rig).Source!])));
        Assert.Equal(host.StillBytes, rig.Ui.Invoke(() => rig.Doc.Model.Assets[VideoOf(rig).Still!]));
        Assert.Equal(rig.ElementsBefore + 1, rig.Elements);
        Assert.Empty(Directory.GetFileSystemEntries(rig.OutDir));
    }

    private static OpenVideoElement VideoOf(Rig rig) => rig.Ui.Invoke(() => (OpenVideoElement)rig.Doc.Model.Elements[0]);

    [Fact]
    public void T447_Happy_ElementSourceAndStill_OneUndoRemovesAll()
    {
        var host = new FakeHost { Converted = Mp4(7) };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.Pick();
        var v = VideoOf(rig);
        Assert.EndsWith(".mp4", v.Source);
        Assert.Equal(Path.GetFileNameWithoutExtension(v.Source!) + ".still.png", v.Still);
        rig.Ui.Invoke(() => rig.Doc.History.Undo());
        Assert.Equal(0, rig.Assets);
        Assert.Equal(rig.ElementsBefore, rig.Elements);
    }

    [Fact]
    public void T447_RightSizeVideo_StillFromOriginalSource_OneConvert()
    {
        var host = new FakeHost { SrcW = 480, SrcH = 1920 };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.Pick();
        Assert.Equal(1, host.Converts);
        Assert.Equal(2, rig.Assets);
        var still = host.Runs.Last(r => r.Exe.EndsWith("ffmpeg.exe", StringComparison.OrdinalIgnoreCase)).Args;
        Assert.Equal(Path.Combine(rig.Dir, "clip.mp4"), still[still.IndexOf("-i") + 1]);
    }

    [Fact]
    public void T447_StillArgs_FirstFrame_NoSeek_PngInRunDir()
    {
        var host = new FakeHost { Converted = Mp4(7) };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.Pick();
        var a = host.Runs.Last(r => r.Exe.EndsWith("ffmpeg.exe", StringComparison.OrdinalIgnoreCase)).Args;
        Assert.Equal("-y", a[^1]);
        Assert.EndsWith(".png", a[^2]);
        Assert.Contains("-frames:v", a);
        Assert.Contains("1", a);
        Assert.DoesNotContain("-ss", a);
        Assert.StartsWith(rig.OutDir, a[^2]);
    }

    [Fact]
    public void T447_StillExitNonZero_ImgFail_VideoNotSet()
    {
        var host = new FakeHost { Converted = Mp4(7), StillExit = 1 };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.Pick();
        AssertUnchanged(rig);
    }

    [Fact]
    public void T447_StillRunThrows_ImgFail_NoCrash()
    {
        var host = new FakeHost { Converted = Mp4(7), StillThrows = true };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.Pick();
        AssertUnchanged(rig);
    }

    [Fact]
    public void ToolsMissing_ImgFail_BackgroundUnchanged_NoToolCall()
    {
        var host = new FakeHost(tools: false);
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.Pick();
        Assert.Empty(host.Runs);
        AssertUnchanged(rig);
    }

    [Fact]
    public void ConvertFails_ImgFail_BackgroundUnchanged_TempRemoved()
    {
        var host = new FakeHost { ConvertExit = 1 };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.Pick();
        Assert.Equal(1, host.Converts);
        AssertUnchanged(rig);
    }

    [Fact]
    public void NotVideo_Txt_ImgFail_NoRawFallback()
    {
        var host = new FakeHost();
        using var rig = new Rig(host, "note.txt", new byte[] { 1, 2, 3, 4 });
        rig.Pick();
        Assert.Equal(0, host.Converts);
        AssertUnchanged(rig);
    }

    [Fact]
    public void T875_PickAndReadjust_ConvertAndStillOffUiThread_BehindImportDialog()
    {
        var host = new FakeHost { Converted = Mp4(7) };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        var ui = rig.WatchImport();
        rig.Pick();
        Assert.Equal(1, rig.ImportDialogs);
        host.RestartProbes();
        rig.Readjust();
        Assert.Equal(2, rig.ImportDialogs);
        Assert.Equal(2, host.ConvertThreads.Count);
        Assert.DoesNotContain(ui, host.ConvertThreads);
        Assert.NotEmpty(host.StillThreads);
        Assert.DoesNotContain(ui, host.StillThreads);
    }

    [Fact]
    public void T875_CancelDuringConvert_DocumentUnchanged()
    {
        var host = new FakeHost { Converted = Mp4(7) };
        using var rig = new Rig(host, "clip.mp4", Mp4(2));
        rig.WatchImport();
        host.OnConvert = rig.CancelImport;
        rig.Pick();
        Assert.Single(host.ConvertThreads);
        Assert.Equal(0, rig.Assets);
        Assert.Equal(rig.BgBefore, rig.Background);
        Assert.Equal(rig.ElementsBefore, rig.Elements);
        Assert.Empty(Directory.GetFileSystemEntries(rig.OutDir));
    }

    [Fact]
    public void PickerCancelled_NoChange_NoToolCall()
    {
        var host = new FakeHost();
        using var rig = new Rig(host, null, null);
        rig.Pick();
        Assert.Empty(host.Runs);
        Assert.Equal(0, rig.Assets);
        Assert.Equal(rig.BgBefore, rig.Background);
        Assert.Equal(rig.ElementsBefore, rig.Elements);
    }
}
