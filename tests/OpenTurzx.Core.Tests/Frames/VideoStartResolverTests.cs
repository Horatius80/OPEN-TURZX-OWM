// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T104: production video resolver (bundled asset first, ExternalPath fallback).
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

public class VideoStartResolverTests
{
    private static readonly byte[] Bytes = { 1, 2, 3 };

    private static OpenVideoElement Vid(string id, bool visible, string? source, string? ext = null) =>
        new() { Kind = "video", Id = id, Title = "", Visible = visible, Alpha = 255, Fit = "fill", Source = source, ExternalPath = ext };

    private static OpenThemeDocument Doc(IDictionary<string, byte[]>? assets, params OpenElement[] els)
    {
        var d = new OpenThemeDocument { Name = "v", Background = "#336699", Canvas = new OpenCanvas { Width = 64, Height = 32 } };
        d.Elements = new List<OpenElement>(els);
        if (assets != null) d.Assets = new Dictionary<string, byte[]>(assets);
        return d;
    }

    private static string TempFile(string name, byte[] data)
    {
        var dir = Path.Combine(Path.GetTempPath(), "t104-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, data);
        return p;
    }

    private static Dictionary<string, byte[]> Abc(byte[]? b = null) => new() { ["assets/abc.mp4"] = b ?? Bytes };

    [Fact]
    public void NoVideoElement_ReturnsNull()
    {
        Assert.Null(ThemeVideoResolver.Resolve(Doc(null)));
        Assert.Null(ThemeVideoResolver.Resolve(Doc(Abc(), new OpenImageElement { Kind = "image", Id = "i", Title = "", Visible = true })));
    }

    [Fact]
    public void HiddenVideo_ReturnsNull() =>
        Assert.Null(ThemeVideoResolver.Resolve(Doc(Abc(), Vid("v1", false, "assets/abc.mp4"))));

    [Fact]
    public void SourceInAssets_ReturnsFileNameAndBytes()
    {
        var r = ThemeVideoResolver.Resolve(Doc(Abc(), Vid("v1", true, "assets/abc.mp4")));
        Assert.NotNull(r);
        Assert.Equal("abc.mp4", r!.Value.Name);
        Assert.DoesNotContain('/', r.Value.Name);
        Assert.True(r.Value.Data.SequenceEqual(Bytes));
    }

    [Fact]
    public void SourceMissingInAssets_NoExternal_ReturnsNull()
    {
        Assert.Null(ThemeVideoResolver.Resolve(Doc(Abc(), Vid("v1", true, "assets/zzz.mp4"))));
        Assert.Null(ThemeVideoResolver.Resolve(Doc(null, Vid("v1", true, "assets/abc.mp4"))));
    }

    [Fact]
    public void ExternalPathTempMp4_ReturnsNameAndBytes()
    {
        var p = TempFile("clip.mp4", Bytes);
        foreach (var src in new string?[] { null, "" })
        {
            var r = ThemeVideoResolver.Resolve(Doc(null, Vid("v1", true, src, p)));
            Assert.NotNull(r);
            Assert.Equal("clip.mp4", r!.Value.Name);
            Assert.True(r.Value.Data.SequenceEqual(Bytes));
        }
    }

    [Fact]
    public void ExternalPathMissingOrNonMp4OrRelativeOrEmpty_ReturnsNull()
    {
        var good = TempFile("ok.mp4", Bytes);
        var txt = TempFile("x.txt", Bytes);
        var empty = TempFile("e.mp4", new byte[0]);
        Assert.Null(ThemeVideoResolver.Resolve(Doc(null, Vid("v1", true, null, good + ".missing.mp4"))));
        Assert.Null(ThemeVideoResolver.Resolve(Doc(null, Vid("v1", true, null, txt))));
        Assert.Null(ThemeVideoResolver.Resolve(Doc(null, Vid("v1", true, null, "rel/clip.mp4"))));
        Assert.Null(ThemeVideoResolver.Resolve(Doc(null, Vid("v1", true, null, empty))));
    }

    [Fact]
    public void TwoVideos_PicksVisible()
    {
        var a = new Dictionary<string, byte[]> { ["assets/h.mp4"] = new byte[] { 9 }, ["assets/abc.mp4"] = Bytes };
        var r = ThemeVideoResolver.Resolve(Doc(a, Vid("h", false, "assets/h.mp4"), Vid("v", true, "assets/abc.mp4")));
        Assert.NotNull(r);
        Assert.Equal("abc.mp4", r!.Value.Name);
    }

    // T997: name only, no disk access (the paths below do not exist).
    [Theory]
    [InlineData("assets/abc.mp4", null, "abc.mp4")]                       // asset source
    [InlineData(null, "Q:/no-such/AMD.MP4", "AMD.MP4")]                   // external path only
    [InlineData("assets/abc.mp4", "Q:/no-such/AMD.mp4", "abc.mp4")]       // both, asset present
    [InlineData("assets/zzz.mp4", "Q:/no-such/AMD.mp4", "AMD.mp4")]       // both, asset missing
    [InlineData("assets/zzz.mp4", null, "zzz.mp4")]                       // source only, asset missing
    [InlineData(null, "Q:/no-such/AMD.avi", null)]                        // non-mp4
    [InlineData(null, null, null)]                                        // none
    public void VideoName_FromAssetThenExternalThenSource(string? source, string? ext, string? expected) =>
        Assert.Equal(expected, ThemeVideoResolver.VideoName(Doc(Abc(), Vid("v1", true, source, ext))));

    [Fact]
    public void VideoName_InvisibleOrNoVideo_ReturnsNull()
    {
        Assert.Null(ThemeVideoResolver.VideoName(Doc(Abc(), Vid("v1", false, "assets/abc.mp4", "Q:/no-such/AMD.mp4"))));
        Assert.Null(ThemeVideoResolver.VideoName(Doc(null)));
    }

    [Fact]
    public void EmptyAssetBytes_ReturnsNull() =>
        Assert.Null(ThemeVideoResolver.Resolve(Doc(Abc(new byte[0]), Vid("v1", true, "assets/abc.mp4"))));

    [Fact]
    public void Resolve_SearchRoots_FindsByCanvasResolution()
    {
        string root = Path.Combine(Path.GetTempPath(), "ot-vid-roots-" + Guid.NewGuid().ToString("N"));
        try
        {
            string res88 = Path.Combine(root, "4801920");
            string res35 = Path.Combine(root, "320960");
            Directory.CreateDirectory(res88);
            Directory.CreateDirectory(res35);
            byte[] bytes88 = new byte[] { 10, 20, 30, 40 };
            byte[] bytes35 = new byte[] { 99, 98 };
            File.WriteAllBytes(Path.Combine(res88, "2.mp4"), bytes88);
            File.WriteAllBytes(Path.Combine(res35, "2.mp4"), bytes35);

            var doc = new OpenThemeDocument
            {
                Canvas = new OpenCanvas { Width = 1920, Height = 480 },
                Elements = new List<OpenElement> { Vid("v1", true, null, @"G:\missing\video\2.mp4") },
            };

            Assert.Null(ThemeVideoResolver.Resolve(doc));
            var found = ThemeVideoResolver.Resolve(doc, new[] { root });
            Assert.NotNull(found);
            Assert.Equal("2.mp4", found!.Value.Name);
            Assert.Equal(bytes88, found.Value.Data);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
