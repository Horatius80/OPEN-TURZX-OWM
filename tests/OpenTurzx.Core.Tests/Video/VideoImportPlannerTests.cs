// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Drawing;
using System.Globalization;
using System.Threading;
using OpenTurzx.Core.Video;
using Xunit;

namespace OpenTurzx.Core.Tests.Video;

// S39 1.1-1.3 planner values (T168). Pure planning: no IO, no ffmpeg execution.
public class VideoImportPlannerTests
{
    private const string OutDir = @"C:\app\video\theme1";
    private static readonly DateTime T = new(2026, 12, 24, 5, 33, 20);

    private static VideoImportPlan P(string path, int w = 480, int h = 1920, int pw = 480, int ph = 1920, DateTime? now = null, VideoTransform? tf = null)
        => VideoImportPlanner.Plan(path, w, h, pw, ph, now ?? T, OutDir, tf);

    private const string Tail = "scale=480:1920,setsar=1:1";

    // T319 transform: placement rectangle in panel pixels.
    private static VideoTransform Placed(int x, int y, int w, int h, int turns = 0) => new(turns, new Rectangle(x, y, w, h));

    [Theory]
    [InlineData(0, false)]
    [InlineData(4, false)]
    [InlineData(0, true)]
    public void Transform_Identity_ExactMp4_UseInPlace(int turns, bool fullPanel)
    {
        var tf = fullPanel ? Placed(0, 0, 480, 1920, turns) : new VideoTransform(turns);
        var p = P(@"C:\x\a.mp4", tf: tf);
        Assert.Equal(VideoImportKind.UseInPlace, p.Kind);
        Assert.Empty(p.FfmpegArgs);
    }

    [Fact]
    public void Transform_Default_WrongSize_SameArgsAsNoTransform()
    {
        var p = P(@"C:\x\a.mp4", 1920, 1080, tf: new VideoTransform());
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal(P(@"C:\x\a.mp4", 1920, 1080).FfmpegArgs, p.FfmpegArgs);
    }

    [Theory]
    [InlineData(1, "transpose=1")]
    [InlineData(2, "transpose=1,transpose=1")]
    [InlineData(3, "transpose=2")]
    [InlineData(-1, "transpose=2")]
    [InlineData(5, "transpose=1")]
    public void Transform_Rotate_ExactMp4_Converts(int turns, string rotate)
    {
        var p = P(@"C:\x\a.mp4", tf: new VideoTransform(turns));
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal(rotate + "," + Tail, p.FfmpegArgs[3]);
    }

    [Theory]
    [InlineData(0, -1466, 0, 3413, 1920, "crop=iw*480/3413:ih*1920/1920:iw*1466/3413:ih*0/1920,")]
    [InlineData(0, -1466, 0, 3481, 1958, "crop=iw*480/3481:ih*1920/1958:iw*1466/3481:ih*0/1958,")]
    [InlineData(0, -100, -38, 3481, 1958, "crop=iw*480/3481:ih*1920/1958:iw*100/3481:ih*38/1958,")]
    [InlineData(1, -300, 0, 1080, 1920, "transpose=1,crop=iw*480/1080:ih*1920/1920:iw*300/1080:ih*0/1920,")]
    public void Transform_Placement_CropBeforeScale(int turns, int x, int y, int w, int h, string prefix)
    {
        var p = P(@"C:\x\a.mp4", 1920, 1080, tf: Placed(x, y, w, h, turns));
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal(prefix + Tail, p.FfmpegArgs[3]);
    }

    [Fact]
    public void Transform_Stretch_Rotate_NoCrop()
    {
        var p = P(@"C:\x\a.mp4", 1920, 1080, tf: new VideoTransform(2));
        Assert.Equal("transpose=1,transpose=1," + Tail, p.FfmpegArgs[3]);
    }

    [Fact]
    public void Transform_Gif_ExactArgs()
    {
        var p = P(@"C:\x\a.gif", 1920, 1080, tf: Placed(-300, 0, 1080, 1920, 1));
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal("a.gif24053320.mp4", p.TargetFileName);
        Assert.Equal(new[]
        {
            "-i", @"C:\x\a.gif", "-vf", "transpose=1,crop=iw*480/1080:ih*1920/1920:iw*300/1080:ih*0/1920," + Tail,
            "-c:v", "libx264", "-crf", "20", "-r", "24", "-an", "-pix_fmt", "yuv420p", "-f", "mp4", p.OutputPath!, "-y"
        }, p.FfmpegArgs);
    }

    [Theory]
    [InlineData(1, 0, 480, 1920)]
    [InlineData(0, 1, 480, 1920)]
    [InlineData(-1, 0, 480, 1920)]
    [InlineData(0, -1, 480, 1920)]
    [InlineData(0, 0, 479, 1920)]
    [InlineData(0, 0, 480, 1919)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(0, 0, -480, 1920)]
    [InlineData(int.MinValue, 0, int.MaxValue, 1920)]
    public void Transform_NotCovering_CropOutside(int x, int y, int w, int h)
    {
        var tf = Placed(x, y, w, h);
        var p = P(@"C:\x\a.mp4", tf: tf);
        Assert.Equal(VideoImportKind.CropOutside, p.Kind);
        Assert.Null(p.TargetFileName);
        Assert.Null(p.OutputPath);
        Assert.Empty(p.FfmpegArgs);
        Assert.False(tf.Covers(480, 1920));
    }

    [Fact]
    public void Transform_LargerByOneEverySide_Converts()
    {
        var tf = Placed(-1, -1, 482, 1922);
        var p = P(@"C:\x\a.mp4", tf: tf);
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.True(tf.Covers(480, 1920));
    }

    [Theory]
    [InlineData("a.txt", VideoImportKind.NotVideo)]
    [InlineData("my clip.mp4", VideoImportKind.InvalidName)]
    public void Transform_NameChecksWinOverCropOutside(string name, VideoImportKind expected)
    {
        Assert.Equal(expected, P(@"C:\x\" + name, tf: Placed(1, 0, 480, 1920)).Kind);
    }

    [Fact]
    public void ExactSizeMp4_UseInPlace_NoSuffix()
    {
        var p = P(@"C:\x\bigeyecat.mp4");
        Assert.Equal(VideoImportKind.UseInPlace, p.Kind);
        Assert.Equal("bigeyecat.mp4", p.TargetFileName);
        Assert.Null(p.OutputPath);
        Assert.Empty(p.FfmpegArgs);
    }

    [Fact]
    public void WrongSizeMp4_Convert_SampleName_AndArgs()
    {
        var p = P(@"C:\x\bigeyecat.mp4", 1920, 1080);
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal("bigeyecat.mp424053320.mp4", p.TargetFileName);
        Assert.Equal(System.IO.Path.Combine(OutDir, "bigeyecat.mp424053320.mp4"), p.OutputPath);
        Assert.Equal(new[]
        {
            "-i", @"C:\x\bigeyecat.mp4", "-vf", "scale=480:1920,setsar=1:1", "-c:v", "libx264", "-crf", "20",
            "-an", "-f", "mp4", p.OutputPath!, "-y"
        }, p.FfmpegArgs);
    }

    [Fact]
    public void Gif_AlwaysConvert_ExactArgs_EvenAtPanelSize()
    {
        var p = P(@"C:\x\a.gif", 480, 1920);
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal("a.gif24053320.mp4", p.TargetFileName);
        Assert.Equal(new[]
        {
            "-i", @"C:\x\a.gif", "-vf", "scale=480:1920,setsar=1:1", "-c:v", "libx264", "-crf", "20",
            "-r", "24", "-an", "-pix_fmt", "yuv420p", "-f", "mp4", p.OutputPath!, "-y"
        }, p.FfmpegArgs);
    }

    [Fact]
    public void AltPanel_ScaleUsesPanelSize()
    {
        var p = P(@"C:\x\a.mp4", 480, 1920, 320, 960);
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal("scale=320:960,setsar=1:1", p.FfmpegArgs[3]);
    }

    [Theory]
    [InlineData("CLIP.MP4")]
    [InlineData("a.Gif")]
    [InlineData("a.mp4v")]
    [InlineData("x.gif2")]
    [InlineData("mp4")]
    [InlineData(".mp4")]
    public void ExtensionRule_CaseInsensitive_Substring(string name)
    {
        var p = P(@"C:\x\" + name, 1, 1);
        Assert.Equal(VideoImportKind.Convert, p.Kind);
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("a.png")]
    [InlineData("noext")]
    [InlineData("my file.png")]
    [InlineData("ümlaut.png")]
    public void NotVideo_NoNameCheck(string name)
    {
        var p = P(@"C:\x\" + name);
        Assert.Equal(VideoImportKind.NotVideo, p.Kind);
        Assert.Null(p.OutputPath);
        Assert.Empty(p.FfmpegArgs);
    }

    [Theory]
    [InlineData("my clip.mp4")]
    [InlineData("kočka.mp4")]
    [InlineData("a(1).mp4")]
    [InlineData("grün.gif")]
    public void BadName_InvalidName(string name)
    {
        var p = P(@"C:\x\" + name, 1, 1);
        Assert.Equal(VideoImportKind.InvalidName, p.Kind);
        Assert.Null(p.OutputPath);
        Assert.Empty(p.FfmpegArgs);
    }

    [Theory]
    [InlineData(1920, 480, VideoImportKind.Convert)]
    [InlineData(480, 1080, VideoImportKind.Convert)]
    [InlineData(500, 1920, VideoImportKind.Convert)]
    [InlineData(0, 1920, VideoImportKind.Convert)]
    [InlineData(480, -1, VideoImportKind.Convert)]
    [InlineData(-1, -1, VideoImportKind.Convert)]
    [InlineData(int.MaxValue, int.MaxValue, VideoImportKind.Convert)]
    [InlineData(480, 1920, VideoImportKind.UseInPlace)]
    public void Mp4Size_Decision(int w, int h, VideoImportKind expected)
    {
        Assert.Equal(expected, P(@"C:\x\a.mp4", w, h).Kind);
    }

    [Fact]
    public void DotOnlyMp4Name_InPlaceAtSize()
    {
        var p = P(@"C:\x\.mp4");
        Assert.Equal(VideoImportKind.UseInPlace, p.Kind);
        Assert.Equal(".mp4", p.TargetFileName);
    }

    [Theory]
    [InlineData(2026, 12, 24, 17, 33, 20, "24053320")]
    [InlineData(2026, 12, 24, 0, 5, 9, "24120509")]
    [InlineData(2026, 12, 24, 12, 0, 0, "24120000")]
    [InlineData(2026, 1, 5, 13, 1, 2, "05010102")]
    public void Timestamp_12Hour_ZeroPadded(int y, int mo, int d, int h, int mi, int s, string expected)
    {
        var p = P(@"C:\x\a.mp4", 1, 1, now: new DateTime(y, mo, d, h, mi, s));
        Assert.Equal("a.mp4" + expected + ".mp4", p.TargetFileName);
    }

    [Theory]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public void Timestamp_CultureInvariant(string culture)
    {
        var old = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
            var p = P(@"C:\x\a.mp4", 1, 1);
            Assert.Equal("a.mp424053320.mp4", p.TargetFileName);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = old;
        }
    }

    [Fact]
    public void PathWithSpaces_OneToken_OnlyFileNameChecked()
    {
        var p = P(@"C:\my videos\clip.mp4", 1, 1);
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal(@"C:\my videos\clip.mp4", p.FfmpegArgs[1]);
        Assert.Equal("clip.mp424053320.mp4", p.TargetFileName);
    }

    [Fact]
    public void PosixStylePath_UsesFileNamePart()
    {
        var p = P("/home/u s/clip.mp4", 1, 1);
        Assert.Equal(VideoImportKind.Convert, p.Kind);
        Assert.Equal("clip.mp424053320.mp4", p.TargetFileName);
    }

    [Fact]
    public void AlreadySuffixedName_GetsAnotherSuffix()
    {
        var p = P(@"C:\x\m04.mp424045157.mp4", 1, 1);
        Assert.Equal("m04.mp424045157.mp424053320.mp4", p.TargetFileName);
    }

    [Theory]
    [InlineData(0, 1920)]
    [InlineData(480, 0)]
    [InlineData(-1, 1920)]
    public void BadPanel_Throws(int pw, int ph)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => P(@"C:\x\a.mp4", pw: pw, ph: ph));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void BadSourcePath_Throws(string? path)
    {
        Assert.ThrowsAny<ArgumentException>(() => VideoImportPlanner.Plan(path!, 1, 1, 480, 1920, T, OutDir));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void BadOutputDirectory_Throws(string? dir)
    {
        Assert.ThrowsAny<ArgumentException>(() => VideoImportPlanner.Plan(@"C:\x\a.mp4", 1, 1, 480, 1920, T, dir!));
    }
}
