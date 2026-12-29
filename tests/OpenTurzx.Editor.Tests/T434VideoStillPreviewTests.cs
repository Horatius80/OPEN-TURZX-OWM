// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T434: editor preview draws the theme video still as the bottom layer (no scaling, at X/Y).
public sealed class T434VideoStillPreviewTests
{
    private const uint Block = 0xFF80C0FFu;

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

    private static string VideoEl(int x, int y, bool visible, int alpha, string stillOrSource) =>
        "{\"kind\":\"video\",\"id\":\"v1\",\"title\":\"t\",\"x\":" + x + ",\"y\":" + y + ",\"visible\":" + (visible ? "true" : "false")
        + ",\"alpha\":" + alpha + ",\"rotation\":0," + stillOrSource + ",\"fit\":\"cover\",\"cropX\":0,\"cropY\":0,\"turn\":0,\"portraitMode\":false}";

    private const string Still = "\"still\":\"assets/still.png\"";
    private const string ImageEl = "{\"kind\":\"image\",\"id\":\"i1\",\"title\":\"t\",\"x\":40,\"y\":2,\"visible\":true,\"alpha\":255,\"source\":\"assets/img.png\",\"width\":8,\"height\":8}";

    private static OpenThemeDocument Doc(params string[] elements) =>
        PreviewTestKit.Load("{\"schemaVersion\":\"1.0\",\"name\":\"t\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":["
            + string.Join(",", elements) + "]}", ("assets/still.png", Png1x1), ("assets/img.png", Png1x1));

    private static Bgra32Image Preview(OpenThemeDocument d) =>
        new PreviewRenderer(new PreviewImageDecoder()).Render(d, new NoData(), PreviewTestKit.Now);

    private static Bgra32Image Plain(OpenThemeDocument d) =>
        new OpenThemeRenderer(new PreviewImageDecoder()).Render(d, new NoData(), PreviewTestKit.Now);

    [Fact]
    public void T434_PreviewRenderer_VideoStill_DrawnUnderImage()
    {
        Bgra32Image r = Preview(Doc(VideoEl(0, 0, true, 255, Still), ImageEl));
        Assert.Equal(Block, r.GetPixel(0, 0));
        Assert.Equal(Block, r.GetPixel(3, 3));
        Assert.NotEqual(Block, r.GetPixel(10, 10));
        Assert.Equal(Block, r.GetPixel(41, 3));
    }

    [Fact]
    public void T434_PreviewRenderer_NoVideo_PixelsUnchanged()
    {
        OpenThemeDocument d = Doc(ImageEl);
        Assert.Equal(Plain(d).Pixels, Preview(d).Pixels);
    }

    [Fact]
    public void T434_PreviewRenderer_VideoWithoutStill_DrawsNothing()
    {
        OpenThemeDocument d = Doc(VideoEl(0, 0, true, 255, "\"source\":\"assets/still.png\""));
        Assert.Equal(Plain(d).Pixels, Preview(d).Pixels);
    }

    [Fact]
    public void T434_PreviewRenderer_HiddenVideo_DrawsNothing()
    {
        OpenThemeDocument d = Doc(VideoEl(0, 0, false, 255, Still));
        Assert.Equal(Plain(d).Pixels, Preview(d).Pixels);
    }

    [Fact]
    public void T434_PlainCoreRenderer_VideoStill_NotDrawn()
    {
        Assert.NotEqual(Block, Plain(Doc(VideoEl(0, 0, true, 255, Still))).GetPixel(0, 0));
    }

    [Fact]
    public void T434_Overlay_VideoStill_StillContributesNothing()
    {
        var r = new OpenThemeRenderer(new PreviewImageDecoder()) { DrawVideoStill = true };
        Bgra32Image o = r.RenderOverlay(Doc(VideoEl(0, 0, true, 255, Still)), new NoData(), PreviewTestKit.Now);
        Assert.All(o.Pixels, p => Assert.Equal(0u, p));
    }

    [Fact]
    public void T434_PreviewRenderer_VideoStill_HonoursOffset()
    {
        Bgra32Image r = Preview(Doc(VideoEl(20, 30, true, 255, Still)));
        Assert.Equal(Block, r.GetPixel(20, 30));
        Assert.NotEqual(Block, r.GetPixel(19, 30));
    }
}
