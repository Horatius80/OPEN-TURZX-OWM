// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.ComponentModel;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Video;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T440 S1: first-frame still extraction (ffmpeg, fake host) + SetVideo still asset.
public sealed class T440VideoStillTests
{
    private const uint Block = 0xFF80C0FFu;
    private static readonly string Ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
    private static readonly byte[] DummyVideo = { 0x00, 0x00, 0x00, 0x00 };
    private static readonly byte[] Png1x1 =
    {
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82,
    };

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private sealed class FakeHost : IVideoToolHost
    {
        public IProgress<double>? Progress { get; set; }
        public HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Exe, List<string> Args, TimeSpan? Timeout)> Runs = new();
        public List<string> Deleted = new();
        public List<string> Lookups = new();
        public int Exit;
        public string StdErr = "";
        public bool WriteOutput = true;
        public Exception? RunThrows;
        public Exception? DeleteThrows;

        public FakeHost(bool tools = true)
        {
            if (tools) Files.Add(Ffmpeg);
        }

        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            Runs.Add((exePath, args.ToList(), timeout));
            if (RunThrows != null) throw RunThrows;
            if (Exit == 0 && WriteOutput) Files.Add(args[^2]);
            return new VideoToolOutput(Exit, "", StdErr);
        }

        public bool FileExists(string path)
        {
            Lookups.Add(path);
            return Files.Contains(path);
        }

        public void DeleteFile(string path)
        {
            Deleted.Add(path);
            if (DeleteThrows != null) throw DeleteThrows;
        }
    }

    private static VideoImportRunner Runner(FakeHost host) => new(host, AppContext.BaseDirectory, null);

    [Fact]
    public void Happy_runs_ffmpeg_once_with_still_args_and_timeout()
    {
        var host = new FakeHost();
        var r = Runner(host).ExtractStill("in.mp4", "out.png");
        Assert.True(r.Success);
        Assert.Equal(VideoImportRunError.None, r.Error);
        Assert.Equal("out.png", r.OutputPath);
        var run = Assert.Single(host.Runs);
        Assert.Equal(Ffmpeg, run.Exe);
        Assert.Equal(VideoImportRunner.StillArgs("in.mp4", "out.png"), run.Args);
        Assert.Equal(TimeSpan.FromSeconds(15), run.Timeout);
    }

    [Fact]
    public void StillArgs_are_exact_first_frame_no_seek()
    {
        Assert.Equal(new[] { "-i", "in.mp4", "-frames:v", "1", "-an", "out.png", "-y" }, VideoImportRunner.StillArgs("in.mp4", "out.png"));
    }

    [Fact]
    public void StillArgs_keep_spaces_and_non_ascii_as_one_element()
    {
        var video = @"C:\My Videos\klip ěšč.mp4";
        var png = @"C:\Out Dir\snímek 1.png";
        var args = VideoImportRunner.StillArgs(video, png);
        Assert.Equal(video, args[1]);
        Assert.Equal(png, args[5]);
        Assert.Equal(7, args.Count);
    }

    [Fact]
    public void Ffmpeg_missing_returns_FfmpegNotFound_without_run()
    {
        var host = new FakeHost(tools: false);
        var r = Runner(host).ExtractStill("in.mp4", "out.png");
        Assert.False(r.Success);
        Assert.Equal(VideoImportRunError.FfmpegNotFound, r.Error);
        Assert.Empty(host.Runs);
    }

    [Fact]
    public void Nonzero_exit_returns_StillFailed_deletes_output_and_reports_last_stderr_line()
    {
        var host = new FakeHost { Exit = 1, StdErr = "first line\r\nboom\r\n" };
        var r = Runner(host).ExtractStill("in.mp4", "out.png");
        Assert.False(r.Success);
        Assert.Equal(VideoImportRunError.StillFailed, r.Error);
        Assert.Equal("boom", r.Detail);
        Assert.Contains("out.png", host.Deleted);
    }

    [Fact]
    public void Exit_zero_but_output_absent_returns_StillFailed()
    {
        var host = new FakeHost { WriteOutput = false };
        var r = Runner(host).ExtractStill("in.mp4", "out.png");
        Assert.False(r.Success);
        Assert.Equal(VideoImportRunError.StillFailed, r.Error);
        Assert.Contains("out.png", host.Deleted);
    }

    [Theory]
    [MemberData(nameof(HostFailures))]
    public void Host_failure_returns_ProcessError_without_throwing(Exception ex)
    {
        var host = new FakeHost { RunThrows = ex };
        var r = Runner(host).ExtractStill("in.mp4", "out.png");
        Assert.False(r.Success);
        Assert.Equal(VideoImportRunError.ProcessError, r.Error);
    }

    public static IEnumerable<object[]> HostFailures()
    {
        yield return new object[] { new IOException("io") };
        yield return new object[] { new Win32Exception(2, "w32") };
        yield return new object[] { new TimeoutException("t") };
    }

    [Fact]
    public void Delete_failure_while_cleaning_does_not_escape()
    {
        var host = new FakeHost { Exit = 1, StdErr = "x", DeleteThrows = new IOException("locked") };
        var r = Runner(host).ExtractStill("in.mp4", "out.png");
        Assert.False(r.Success);
        Assert.Equal(VideoImportRunError.StillFailed, r.Error);
    }

    [Theory]
    [InlineData(null, "out.png")]
    [InlineData("", "out.png")]
    [InlineData("in.mp4", null)]
    [InlineData("in.mp4", "")]
    public void Empty_arguments_return_InvalidArgument_without_host_calls(string? video, string? png)
    {
        var host = new FakeHost();
        var r = Runner(host).ExtractStill(video!, png!);
        Assert.False(r.Success);
        Assert.Equal(VideoImportRunError.InvalidArgument, r.Error);
        Assert.Empty(host.Runs);
        Assert.Empty(host.Lookups);
    }

    private static EditorDocument Doc() => GeometryKit.Doc(new FakeClock(), 64, 64,
        GeometryKit.Image("bg", 0, 0, 64, 64),
        EditorTestKit.Label("t"));

    private static EditorDocument DocWithVideoAssets() => new(PreviewTestKit.Load(
        """{"schemaVersion":"1.0","name":"t","canvas":{"width":64,"height":64},"elements":[]}""",
        ("v.mp4", DummyVideo), ("v.png", Png1x1), ("w.mp4", DummyVideo)), new FakeClock());

    [Fact]
    public void SetVideo_with_still_sets_source_still_cover_origin_visible_one_undo_step()
    {
        var doc = DocWithVideoAssets();
        var before = doc.Elements.ToList();
        var cmd = BackgroundTool.SetVideo(doc, "v.mp4", "v.png");
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        var v = Assert.IsType<OpenVideoElement>(doc.Elements[0]);
        Assert.Equal("v.mp4", v.Source);
        Assert.Equal("v.png", v.Still);
        Assert.Equal("cover", v.Fit);
        Assert.Equal((0, 0), (v.X, v.Y));
        Assert.True(v.Visible);
        Assert.Equal(1, doc.History.UndoDepth);
        doc.History.Undo();
        Assert.Equal(before.Count, doc.Elements.Count);
    }

    [Fact]
    public void SetVideo_null_still_and_two_arg_overload_leave_still_null()
    {
        var doc = DocWithVideoAssets();
        doc.Execute(BackgroundTool.SetVideo(doc, "v.mp4", null)!);
        Assert.Null(Assert.IsType<OpenVideoElement>(doc.Elements[0]).Still);
        doc.Execute(BackgroundTool.SetVideo(doc, "w.mp4")!);
        var v = Assert.IsType<OpenVideoElement>(doc.Elements[0]);
        Assert.Equal("w.mp4", v.Source);
        Assert.Null(v.Still);
    }

    [Fact]
    public void Second_SetVideo_replaces_first_including_its_still()
    {
        var doc = DocWithVideoAssets();
        doc.Execute(BackgroundTool.SetVideo(doc, "v.mp4", "v.png")!);
        doc.Execute(BackgroundTool.SetVideo(doc, "w.mp4", null)!);
        var v = Assert.IsType<OpenVideoElement>(Assert.Single(doc.Elements.OfType<OpenVideoElement>()));
        Assert.Equal("w.mp4", v.Source);
        Assert.Null(v.Still);
    }

    [Fact]
    public void Preview_draws_still_set_by_SetVideo_at_origin()
    {
        var doc = DocWithVideoAssets();
        doc.Execute(BackgroundTool.SetVideo(doc, "v.mp4", "v.png")!);
        var img = new PreviewRenderer(new PreviewImageDecoder()).Render(doc.Model, new NoData(), PreviewTestKit.Now);
        Assert.Equal(Block, img.GetPixel(0, 0));
    }
}
