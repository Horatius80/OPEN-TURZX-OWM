// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T098 S1: OpenThemeRenderer.RenderOverlay = transparent background (no bg fill), no video draw,
// all other elements composited exactly as Render does.
public class OpenThemeRendererOverlayTests
{
    private const uint RedOpaque = 0xFFFF0000u;
    private const uint GreenOpaque = 0xFF00FF00u;
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);

    private sealed class SolidDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes)
        {
            var pixels = new uint[20 * 20];
            Array.Fill(pixels, RedOpaque);
            return new Bgra32Image(20, 20, pixels);
        }
    }

    // Solid 8x8 block standing in for rasterised label text.
    private sealed class BlockRasterizer : ITextRasterizer
    {
        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            var pixels = new uint[8 * 8];
            Array.Fill(pixels, GreenOpaque);
            return new Bgra32Image(8, 8, pixels);
        }
    }

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private static OpenImageElement Img(string id, string source, int x, int y, int alpha = 255, bool visible = true) => new()
    {
        Kind = "image",
        Id = id,
        Title = string.Empty,
        Source = source,
        X = x,
        Y = y,
        Width = 20,
        Height = 20,
        Visible = visible,
        Alpha = alpha,
        Rotation = 0,
        Binding = null,
    };

    private static OpenVideoElement Video(string id, bool visible = true) => new()
    {
        Kind = "video",
        Id = id,
        Title = string.Empty,
        Source = "clip.mp4",
        Still = null,
        ExternalPath = null,
        Fit = "contain",
        X = 0,
        Y = 0,
        Visible = visible,
        Alpha = 255,
        Rotation = 0,
        Binding = null,
    };

    private static OpenLabelElement Label(string id, int x, int y, bool visible = true) => new()
    {
        Kind = "label",
        Id = id,
        Title = string.Empty,
        Text = "42",
        Font = new OpenFont
        {
            Family = "Segoe UI",
            Fallback = Array.Empty<string>(),
            FontAsset = null,
            Size = 8,
            Bold = false,
            LetterSpacing = 0,
            Align = "left",
            Color = "#FFFFFF",
        },
        Width = 8,
        X = x,
        Y = y,
        Visible = visible,
        Alpha = 255,
        Rotation = 0,
        Binding = null,
    };

    private static OpenThemeDocument Doc(string background, params OpenElement[] elements)
    {
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (OpenElement e in elements)
        {
            if (e is OpenImageElement img)
            {
                assets[img.Source] = Encoding.ASCII.GetBytes(img.Source);
            }
        }

        return new OpenThemeDocument
        {
            SchemaVersion = "1.0",
            Name = "Overlay",
            Author = "Tester",
            Canvas = new OpenCanvas { Width = 64, Height = 64 },
            Background = background,
            RefreshMs = 1000,
            VideoFrameRate = 0,
            Preview = null,
            Elements = elements,
            Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
            Assets = assets,
        };
    }

    private static OpenThemeRenderer Renderer() => new(new SolidDecoder(), new BlockRasterizer());

    private static Bgra32Image Render(OpenThemeDocument doc, IRenderData? data = null) =>
        Renderer().Render(doc, data ?? new NoData(), Now);

    private static Bgra32Image Overlay(OpenThemeDocument doc, IRenderData? data = null) =>
        Renderer().RenderOverlay(doc, data ?? new NoData(), Now);

    private static int CountNonZero(Bgra32Image img) => img.Pixels.Count(p => p != 0u);

    [Fact]
    public void Overlay_BackgroundPixelsStayFullyTransparent_WhereRenderFills()
    {
        OpenThemeDocument doc = Doc("#336699", Label("l1", 40, 40));

        Bgra32Image render = Render(doc);
        Bgra32Image overlay = Overlay(doc);

        Assert.Equal(0xFF336699u, render.GetPixel(0, 0));
        Assert.Equal(0x00000000u, overlay.GetPixel(0, 0));
        Assert.Equal(0x00000000u, overlay.GetPixel(63, 63));
    }

    [Fact]
    public void Overlay_TextPixel_MatchesRenderPixel()
    {
        OpenThemeDocument doc = Doc("#336699", Label("l1", 40, 40));

        uint expected = Render(doc).GetPixel(41, 41);
        uint actual = Overlay(doc).GetPixel(41, 41);

        Assert.Equal(GreenOpaque, expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Overlay_BackgroundImageLayer_IsKept()
    {
        OpenThemeDocument doc = Doc("#336699", Img("i1", "bg.png", 0, 0));

        Bgra32Image overlay = Overlay(doc);

        Assert.Equal(RedOpaque, overlay.GetPixel(5, 5));
        Assert.Equal(400, overlay.Pixels.Count(p => p == RedOpaque));
        Assert.Equal(Render(doc).GetPixel(5, 5), overlay.GetPixel(5, 5));
    }

    [Fact]
    public void Overlay_VideoElement_ContributesNothing()
    {
        OpenThemeDocument videoOnly = Doc("#336699", Video("v1"));
        OpenThemeDocument videoAndImage = Doc("#336699", Video("v1"), Img("i1", "bg.png", 0, 0));
        OpenThemeDocument imageOnly = Doc("#336699", Img("i1", "bg.png", 0, 0));

        Assert.Equal(0, CountNonZero(Overlay(videoOnly)));
        Assert.Equal(Overlay(imageOnly).Pixels, Overlay(videoAndImage).Pixels);
    }

    [Fact]
    public void Overlay_NoVideoElement_StillHasTransparentBackground()
    {
        Bgra32Image overlay = Overlay(Doc("#336699", Label("l1", 40, 40)));

        Assert.Equal(0x00000000u, overlay.GetPixel(0, 0));
        Assert.True(CountNonZero(overlay) > 0, "label should still be drawn");
    }

    [Fact]
    public void Overlay_SemiAlphaElement_KeepsItsAlpha()
    {
        OpenThemeDocument doc = Doc("#336699", Img("i1", "bg.png", 0, 0, alpha: 128));

        uint pixel = Overlay(doc).GetPixel(5, 5);
        uint alpha = pixel >> 24;

        Assert.NotEqual(0xFFu, alpha);
        Assert.NotEqual(0u, alpha);
    }

    [Fact]
    public void Overlay_NullDocument_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => Renderer().RenderOverlay(null!, new NoData(), Now));
    }

    [Fact]
    public void Overlay_HideData_FirstVideo_YieldsAllZeroFrame()
    {
        OpenThemeDocument doc = Doc("#336699", Video("v1"), Label("l1", 40, 40));
        IRenderData data = new OptionsRenderData(new NoData(), new FrameRenderOptions(HideData: true));

        Bgra32Image overlay = Overlay(doc, data);

        Assert.Equal(64 * 64, overlay.Pixels.Length);
        Assert.Equal(0, CountNonZero(overlay));
    }

    [Fact]
    public void Overlay_HiddenVideo_IsIgnored()
    {
        Bgra32Image withHidden = Overlay(Doc("#336699", Video("v1", visible: false), Label("l1", 40, 40)));
        Bgra32Image labelOnly = Overlay(Doc("#336699", Label("l1", 40, 40)));

        Assert.Equal(labelOnly.Pixels, withHidden.Pixels);
    }

    [Fact]
    public void Overlay_HiddenLabel_ProducesTransparentFrame()
    {
        Bgra32Image overlay = Overlay(Doc("#336699", Label("l1", 40, 40, visible: false)));

        Assert.Equal(0, CountNonZero(overlay));
    }
}
