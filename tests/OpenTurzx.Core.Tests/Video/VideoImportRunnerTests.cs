// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Video;
using Xunit;

namespace OpenTurzx.Core.Tests.Video;

// S39 1.3 runner values (T196). Fake host only: no real ffmpeg, no real IO.
public class VideoImportRunnerTests
{
    private const string App = @"C:\app";
    private const string Path1 = @"C:\tools;C:\bin";
    private const string OutDir = @"C:\app\video\theme1";
    private static readonly DateTime T = new(2026, 12, 24, 5, 33, 20);
    private const string OutFile = @"C:\app\video\theme1\clip.mp424053320.mp4";

    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Exe, List<string> Args, TimeSpan? Timeout)> Runs = new();
        public List<string> Deleted = new();
        public Func<string, IReadOnlyList<string>, VideoToolOutput> Handler = (_, _) => new VideoToolOutput(0, "", "");
        public Exception? DeleteThrows;
        public Exception? ExistsThrows;
        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            Runs.Add((exePath, args.ToList(), timeout));
            return Handler(exePath, args);
        }
        public bool FileExists(string path) => ExistsThrows != null ? throw ExistsThrows : Files.Contains(path);
        public void DeleteFile(string path)
        {
            if (DeleteThrows != null) throw DeleteThrows;
            Deleted.Add(path);
        }
    }

    private static FakeHost Host()
    {
        var h = new FakeHost();
        h.Files.Add(@"C:\app\ffmpeg.exe");
        h.Files.Add(@"C:\app\ffprobe.exe");
        return h;
    }

    private static VideoImportRunner R(FakeHost h, string? path = Path1) => new(h, App, path);

    private static VideoToolOutput Probe(string stdout, int exit = 0) => new(exit, stdout, "");

    private static bool IsProbe(string exe) => exe.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase);

    // First probe (source) = src, second probe (result) = res, ffmpeg = convert.
    private static void Script(FakeHost h, VideoToolOutput src, VideoToolOutput convert, VideoToolOutput res)
    {
        var probes = 0;
        h.Handler = (exe, _) => IsProbe(exe) ? (probes++ == 0 ? src : res) : convert;
    }

    private const string ImageOut = @"C:\app\video\theme1\pic.jpg24053320.png";

    [Theory]
    [InlineData(true, "color=c=black:s=480x1920[bg];[0:v]scale=480:1920:force_original_aspect_ratio=decrease:flags=lanczos[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2,format=rgb24")]
    [InlineData(false, "color=c=black:s=480x1920[bg];[0:v]scale=480:1920:flags=lanczos[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2,format=rgb24")]
    public void ImageResizeArgs_ExactTokens(bool keepAspect, string filter)
    {
        Assert.Equal(new[] { "-i", "in.png", "-filter_complex", filter, "-frames:v", "1", "out.png", "-y" },
            VideoImportRunner.ImageResizeArgs("in.png", "out.png", 480, 1920, keepAspect));
    }

    [Theory]
    [InlineData("png")]
    [InlineData("JPG")]
    [InlineData("jpeg")]
    [InlineData("bmp")]
    public void ImportImage_SupportedFormat_ConvertsToPng(string ext)
    {
        var h = Host();
        var output = Path.Combine(OutDir, "pic." + ext + "24053320.png");
        h.Files.Add(output);
        var res = R(h).ImportImage(@"C:\x\pic." + ext, 480, 1920, T, OutDir);
        Assert.True(res.Success);
        Assert.Equal(VideoImportRunError.None, res.Error);
        Assert.Equal(output, res.FinalPath);
        Assert.Equal("pic." + ext + "24053320.png", res.TargetFileName);
        var run = Assert.Single(h.Runs);
        Assert.Equal(@"C:\app\ffmpeg.exe", run.Exe);
        Assert.Equal(VideoImportRunner.ImageResizeArgs(@"C:\x\pic." + ext, output, 480, 1920, true), run.Args);
        Assert.Equal(TimeSpan.FromSeconds(15), run.Timeout);
        Assert.Empty(h.Deleted);
    }

    [Theory]
    [InlineData("", 480, 1920, OutDir)]
    [InlineData(@"C:\x\pic.jpg", 0, 1920, OutDir)]
    [InlineData(@"C:\x\pic.jpg", 480, -1, OutDir)]
    [InlineData(@"C:\x\pic.jpg", 480, 1920, "")]
    public void ImportImage_InvalidArguments_NoRun(string source, int w, int ht, string dir)
    {
        var h = Host();
        var res = R(h).ImportImage(source, w, ht, T, dir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.InvalidArgument, res.Error);
        Assert.Empty(h.Runs);
    }

    [Theory]
    [InlineData(@"C:\x\note.txt")]
    [InlineData(@"C:\x\clip.mp4")]
    [InlineData(@"C:\x\noext")]
    public void ImportImage_UnsupportedFormat_NoRun(string source)
    {
        var h = Host();
        var res = R(h).ImportImage(source, 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.UnsupportedImageFormat, res.Error);
        Assert.Empty(h.Runs);
    }

    [Fact]
    public void ImportImage_NoFfmpeg()
    {
        var res = R(new FakeHost()).ImportImage(@"C:\x\pic.jpg", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.FfmpegNotFound, res.Error);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void ImportImage_FfmpegFailsOrNoOutput_DeletesOutput(int exit, bool outputExists)
    {
        var h = Host();
        if (outputExists) h.Files.Add(ImageOut);
        h.Handler = (_, _) => new VideoToolOutput(exit, "", "a\nbad image\n");
        var res = R(h).ImportImage(@"C:\x\pic.jpg", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ConvertFailed, res.Error);
        Assert.Equal("bad image", res.Detail);
        Assert.Equal(new[] { ImageOut }, h.Deleted);
    }

    [Fact]
    public void ImportImage_HostThrows_ProcessError()
    {
        var h = Host();
        h.Handler = (_, _) => throw new IOException("boom");
        var res = R(h).ImportImage(@"C:\x\pic.jpg", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ProcessError, res.Error);
        Assert.Equal("boom", res.Detail);
        Assert.Equal(new[] { ImageOut }, h.Deleted);
    }

    [Fact]
    public void ProbeTimeout_Is15()
    {
        Assert.Equal(15, VideoImportRunner.ProbeTimeoutSeconds);
    }

    [Fact]
    public void ProbeArgs_ExactTokens()
    {
        Assert.Equal(new[]
        {
            "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=s=x:p=0", @"C:\x\a b.mp4"
        }, VideoImportRunner.ProbeArgs(@"C:\x\a b.mp4"));
    }

    [Theory]
    [InlineData("480x1920\r\n", 480, 1920)]
    [InlineData("320x240\r\n", 320, 240)]
    [InlineData("\r\n  480x1920 \nignored", 480, 1920)]
    public void TryParseSize_Good(string s, int w, int h)
    {
        Assert.True(VideoImportRunner.TryParseSize(s, out var rw, out var rh));
        Assert.Equal(w, rw);
        Assert.Equal(h, rh);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("N/A")]
    [InlineData("320x")]
    [InlineData("axb")]
    [InlineData("-1x5")]
    [InlineData("0x5")]
    [InlineData("5x0")]
    [InlineData("1x2x3")]
    [InlineData("99999999999x5")]
    [InlineData("+5x5")]
    public void TryParseSize_Bad(string? s)
    {
        Assert.False(VideoImportRunner.TryParseSize(s, out var w, out var h));
        Assert.Equal(0, w);
        Assert.Equal(0, h);
    }

    [Fact]
    public void Locate_AppDirWinsOverPath()
    {
        var h = Host();
        h.Files.Add(@"C:\tools\ffmpeg.exe");
        Assert.Equal(@"C:\app\ffmpeg.exe", R(h).LocateTool("ffmpeg.exe"));
    }

    [Fact]
    public void Locate_PathOrder_FirstWins()
    {
        var h = new FakeHost();
        h.Files.Add(@"C:\bin\ffmpeg.exe");
        h.Files.Add(@"C:\tools\ffmpeg.exe");
        Assert.Equal(Path.Combine(@"C:\tools", "ffmpeg.exe"), R(h).LocateTool("ffmpeg.exe"));
    }

    [Fact]
    public void Locate_PathQuotedTrimmedEmptyEntries()
    {
        var h = new FakeHost();
        h.Files.Add(@"C:\bin\ffmpeg.exe");
        var p = $" ;\"C:\\nope\" {Path.PathSeparator} \"C:\\bin\" {Path.PathSeparator}";
        Assert.Equal(Path.Combine(@"C:\bin", "ffmpeg.exe"), R(h, p).LocateTool("ffmpeg.exe"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Locate_NoPath_NothingFound(string? path)
    {
        Assert.Null(R(new FakeHost(), path).LocateTool("ffmpeg.exe"));
    }

    [Fact]
    public void Locate_PreferredDirectoryFirst()
    {
        var h = new FakeHost();
        h.Files.Add(@"C:\app\ffprobe.exe");
        h.Files.Add(@"C:\tools\ffprobe.exe");
        Assert.Equal(Path.Combine(@"C:\tools", "ffprobe.exe"), R(h).LocateTool("ffprobe.exe", @"C:\tools"));
    }

    [Fact]
    public void Import_InvalidArguments()
    {
        var r = R(Host());
        Assert.Equal(VideoImportRunError.InvalidArgument, r.Import("", 480, 1920, T, OutDir).Error);
        Assert.Equal(VideoImportRunError.InvalidArgument, r.Import(@"C:\x\a.mp4", 480, 1920, T, "").Error);
        Assert.Equal(VideoImportRunError.InvalidArgument, r.Import(@"C:\x\a.mp4", 0, 1920, T, OutDir).Error);
        Assert.Equal(VideoImportRunError.InvalidArgument, r.Import(@"C:\x\a.mp4", 480, -1, T, OutDir).Error);
        var res = r.Import(@"C:\x\a.mp4", 0, 1920, T, OutDir);
        Assert.False(res.Success);
    }

    [Theory]
    [InlineData(@"C:\x\a.txt", VideoImportRunError.NotVideo, VideoImportKind.NotVideo)]
    [InlineData(@"C:\x\my clip.mp4", VideoImportRunError.InvalidName, VideoImportKind.InvalidName)]
    public void Import_NotVideoOrBadName_NoToolCall(string src, VideoImportRunError err, VideoImportKind kind)
    {
        var h = new FakeHost(); // no tools at all: pre-plan must win over tool lookup
        var res = R(h).Import(src, 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(err, res.Error);
        Assert.Equal(kind, res.Kind);
        Assert.Empty(h.Runs);
    }

    [Fact]
    public void Import_NoFfmpeg_FfmpegNotFound()
    {
        var h = new FakeHost();
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.FfmpegNotFound, res.Error);
        Assert.Empty(h.Runs);
    }

    [Fact]
    public void Import_FfprobeMissing_NoRun()
    {
        var h = new FakeHost();
        h.Files.Add(@"C:\app\ffmpeg.exe");
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.FfprobeNotFound, res.Error);
        Assert.Empty(h.Runs);
    }

    [Fact]
    public void Import_FfprobeSiblingOfPathFfmpeg()
    {
        var h = new FakeHost();
        h.Files.Add(@"C:\tools\ffmpeg.exe");
        h.Files.Add(@"C:\tools\ffprobe.exe");
        h.Files.Add(@"C:\bin\ffprobe.exe");
        Script(h, Probe("480x1920\r\n"), new VideoToolOutput(0, "", ""), Probe(""));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.True(res.Success);
        Assert.Equal(Path.Combine(@"C:\tools", "ffprobe.exe"), h.Runs[0].Exe);
    }

    [Fact]
    public void Import_ExactSizeMp4_UseInPlace_OnlyOneProbe()
    {
        var h = Host();
        Script(h, Probe("480x1920\r\n"), new VideoToolOutput(0, "", ""), Probe(""));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.True(res.Success);
        Assert.Equal(VideoImportRunError.None, res.Error);
        Assert.Equal(VideoImportKind.UseInPlace, res.Kind);
        Assert.Equal(@"C:\x\clip.mp4", res.FinalPath);
        Assert.Equal("clip.mp4", res.TargetFileName);
        Assert.Equal(480, res.SourceWidth);
        Assert.Equal(1920, res.SourceHeight);
        var run = Assert.Single(h.Runs);
        Assert.Equal(@"C:\app\ffprobe.exe", run.Exe);
        Assert.Equal(VideoImportRunner.ProbeArgs(@"C:\x\clip.mp4"), run.Args);
        Assert.Equal(TimeSpan.FromSeconds(15), run.Timeout);
        Assert.Empty(h.Deleted);
    }

    [Fact]
    public void Import_WrongSizeMp4_Converts_Success()
    {
        var h = Host();
        Script(h, Probe("320x240\r\n"), new VideoToolOutput(0, "", ""), Probe("480x1920\r\n"));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.True(res.Success);
        Assert.Equal(VideoImportRunError.None, res.Error);
        Assert.Equal(VideoImportKind.Convert, res.Kind);
        Assert.Equal("clip.mp424053320.mp4", res.TargetFileName);
        Assert.Equal(OutFile, res.FinalPath);
        Assert.Equal(320, res.SourceWidth);
        Assert.Equal(240, res.SourceHeight);
        Assert.Equal(480, res.ResultWidth);
        Assert.Equal(1920, res.ResultHeight);
        Assert.False(res.CleanupFailed);
        Assert.Equal(3, h.Runs.Count);
        Assert.Equal(@"C:\app\ffmpeg.exe", h.Runs[1].Exe);
        Assert.Null(h.Runs[1].Timeout);
        Assert.Equal(VideoImportPlanner.Plan(@"C:\x\clip.mp4", 320, 240, 480, 1920, T, OutDir).FfmpegArgs, h.Runs[1].Args);
        Assert.Equal(VideoImportRunner.ProbeArgs(OutFile), h.Runs[2].Args);
        Assert.Equal(TimeSpan.FromSeconds(15), h.Runs[2].Timeout);
        Assert.Empty(h.Deleted);
    }

    [Fact]
    public void Import_ExactSizeMp4_WithRotate_Converts()
    {
        var h = Host();
        var tf = new VideoTransform(1);
        Script(h, Probe("480x1920\r\n"), new VideoToolOutput(0, "", ""), Probe("480x1920\r\n"));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir, tf);
        Assert.True(res.Success);
        Assert.Equal(VideoImportKind.Convert, res.Kind);
        Assert.Equal(3, h.Runs.Count);
        Assert.Equal(VideoImportPlanner.Plan(@"C:\x\clip.mp4", 480, 1920, 480, 1920, T, OutDir, tf).FfmpegArgs, h.Runs[1].Args);
        Assert.Equal("transpose=1,scale=480:1920,setsar=1:1", h.Runs[1].Args[3]);
    }

    [Fact]
    public void Import_PlacementOutside_CropOutside_NoToolRun()
    {
        var h = Host();
        var tf = new VideoTransform(0, new System.Drawing.Rectangle(1, 0, 480, 1920));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir, tf);
        Assert.False(res.Success);
        Assert.Equal(VideoImportKind.CropOutside, res.Kind);
        Assert.Equal(VideoImportRunError.CropOutside, res.Error);
        Assert.Empty(h.Runs);
        Assert.Empty(h.Deleted);
        // Rejected before the tool lookup: no tools present still reports CropOutside.
        Assert.Equal(VideoImportRunError.CropOutside, R(new FakeHost()).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir, tf).Error);
    }

    [Fact]
    public void Import_SourceProbeFails_TransformStillApplied()
    {
        var h = Host();
        var tf = new VideoTransform(0, new System.Drawing.Rectangle(-1466, 0, 3413, 1920));
        Script(h, Probe("", 1), new VideoToolOutput(0, "", ""), Probe("480x1920\r\n"));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir, tf);
        Assert.True(res.Success);
        Assert.Equal("crop=iw*480/3413:ih*1920/1920:iw*1466/3413:ih*0/1920,scale=480:1920,setsar=1:1", h.Runs[1].Args[3]);
    }

    [Fact]
    public void Import_Gif_AlwaysConverts_GifArgs()
    {
        var h = Host();
        Script(h, Probe("480x1920\r\n"), new VideoToolOutput(0, "", ""), Probe("480x1920\r\n"));
        var res = R(h).Import(@"C:\x\clip.gif", 480, 1920, T, OutDir);
        Assert.True(res.Success);
        Assert.Equal(VideoImportKind.Convert, res.Kind);
        var args = h.Runs[1].Args;
        Assert.Contains("-r", args);
        Assert.Contains("yuv420p", args);
        Assert.Equal(@"C:\app\video\theme1\clip.gif24053320.mp4", res.FinalPath);
    }

    [Theory]
    [InlineData(1, "garbage")]
    [InlineData(0, "garbage")]
    [InlineData(1, "320x240\r\n")]
    public void Import_ProbeUnusable_TreatedAsUnknown_Converts(int exit, string stdout)
    {
        var h = Host();
        Script(h, Probe(stdout, exit), new VideoToolOutput(0, "", ""), Probe("480x1920\r\n"));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.True(res.Success);
        Assert.Equal(VideoImportKind.Convert, res.Kind);
        Assert.Equal(0, res.SourceWidth);
        Assert.Equal(0, res.SourceHeight);
        Assert.Equal(VideoImportPlanner.Plan(@"C:\x\clip.mp4", 0, 0, 480, 1920, T, OutDir).FfmpegArgs, h.Runs[1].Args);
    }

    [Fact]
    public void Import_ProbeThrows_TreatedAsUnknown_Converts()
    {
        var h = Host();
        var probes = 0;
        h.Handler = (exe, _) =>
        {
            if (!IsProbe(exe)) return new VideoToolOutput(0, "", "");
            if (probes++ == 0) throw new TimeoutException("probe");
            return Probe("480x1920\r\n");
        };
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.True(res.Success);
        Assert.Equal(VideoImportKind.Convert, res.Kind);
        Assert.Equal(0, res.SourceWidth);
    }

    [Fact]
    public void Import_ConvertExit1_ConvertFailed_DeletesOutput_LastStderrLine()
    {
        var h = Host();
        Script(h, Probe("320x240\r\n"), new VideoToolOutput(1, "", "line one\r\nboom failure\r\n"), Probe(""));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ConvertFailed, res.Error);
        Assert.Equal("boom failure", res.Detail);
        Assert.Equal(new[] { OutFile }, h.Deleted);
        Assert.Equal(2, h.Runs.Count);
    }

    [Fact]
    public void Import_ConvertRunThrowsTimeout_ProcessError()
    {
        var h = Host();
        h.Handler = (exe, _) => IsProbe(exe) ? Probe("320x240\r\n") : throw new TimeoutException("too slow");
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ProcessError, res.Error);
        Assert.Contains("too slow", res.Detail);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(Win32Exception))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void Import_ConvertRunThrowsOther_ProcessError(Type t)
    {
        var h = Host();
        h.Handler = (exe, _) => IsProbe(exe) ? Probe("320x240\r\n") : throw (Exception)Activator.CreateInstance(t)!;
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ProcessError, res.Error);
    }

    [Fact]
    public void Import_ResultWrongSize_ResolutionMismatch_DeletesOutput()
    {
        var h = Host();
        Script(h, Probe("320x240\r\n"), new VideoToolOutput(0, "", ""), Probe("480x1919\r\n"));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ResolutionMismatch, res.Error);
        Assert.Equal(480, res.ResultWidth);
        Assert.Equal(1919, res.ResultHeight);
        Assert.Equal(new[] { OutFile }, h.Deleted);
    }

    [Theory]
    [InlineData("garbage", 0)]
    [InlineData("480x1920", 1)]
    public void Import_ResultProbeUnusable_ResultProbeFailed_DeletesOutput(string stdout, int exit)
    {
        var h = Host();
        Script(h, Probe("320x240\r\n"), new VideoToolOutput(0, "", ""), Probe(stdout, exit));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ResultProbeFailed, res.Error);
        Assert.Equal(new[] { OutFile }, h.Deleted);
    }

    [Fact]
    public void Import_DeleteThrows_CleanupFailed_NoThrow()
    {
        var h = Host();
        h.DeleteThrows = new IOException("locked");
        Script(h, Probe("320x240\r\n"), new VideoToolOutput(0, "", ""), Probe("480x1919\r\n"));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ResolutionMismatch, res.Error);
        Assert.True(res.CleanupFailed);
    }

    [Fact]
    public void Import_SuccessImpliesNoError()
    {
        var h = Host();
        Script(h, Probe("320x240\r\n"), new VideoToolOutput(1, "", "x"), Probe(""));
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.Equal(res.Success, res.Error == VideoImportRunError.None);
        Assert.False(res.Success);
    }

    [Theory]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(Win32Exception))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void Import_FileExistsThrows_ProcessError_NoThrow(Type t)
    {
        var h = Host();
        h.ExistsThrows = (Exception)Activator.CreateInstance(t)!;
        var res = R(h).Import(@"C:\x\clip.mp4", 480, 1920, T, OutDir);
        Assert.False(res.Success);
        Assert.Equal(VideoImportRunError.ProcessError, res.Error);
        Assert.False(string.IsNullOrEmpty(res.Detail));
        Assert.Empty(h.Runs);
    }

    [Fact]
    public void LocateTool_FileExistsThrows_NoThrow_Null()
    {
        var h = Host();
        h.ExistsThrows = new TimeoutException();
        Assert.Null(R(h).LocateTool("ffmpeg.exe"));
    }
}
