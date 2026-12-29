// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T853: anchored text seam - ITextRasterizer.DrawAnchored + TextLayout.Place + Bgra32Image.OriginX.
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class T853AnchoredTextTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);
    private const uint Ink = 0xFFFFFFFFu;

    private static readonly OpenFont FontLeft = MakeFont("left");
    private static readonly OpenFont FontCenter = MakeFont("center");
    private static readonly OpenFont FontRight = MakeFont("right");

    // ---- OriginX plumbing on Bgra32Image ----

    [Fact]
    public void Bgra32Image_OriginX_DefaultsToZero()
    {
        var img = new Bgra32Image(4, 3, new uint[12]);
        Assert.Equal(0, img.OriginX);
    }

    [Fact]
    public void Bgra32Image_OriginX_IsSettable()
    {
        var img = new Bgra32Image(4, 3, new uint[12]) { OriginX = -7 };
        Assert.Equal(-7, img.OriginX);
    }

    // ---- DrawAnchored default returns null (legacy rasterizers unaffected) ----

    [Fact]
    public void DrawAnchored_DefaultInterfaceImplementation_ReturnsNull()
    {
        ITextRasterizer legacy = new LegacyOnly();
        Assert.Null(legacy.DrawAnchored("t", "Segoe UI", 24, Ink, false, "left"));
    }

    // ---- left/center/right with width 0 and width 100 ----

    [Theory]
    [InlineData("left", 0, 0)]       // left, width 0: anchor = x
    [InlineData("left", 100, -3)]    // left, width 100: anchor = x - pad(18/6=3)
    [InlineData("center", 0, 0)]     // center, width 0: anchor = x
    [InlineData("center", 100, 50)]  // center, width 100: anchor = x + 100/2
    [InlineData("right", 0, 0)]      // right, width 0: anchor = x
    [InlineData("right", 100, 103)]  // right, width 100: anchor = x + 100 + pad(18/6=3)
    public void Place_Anchored_UsesAnchorPlusOriginX(string align, int width, int expectedOffset)
    {
        var font = MakeFont(align);
        var img = new Bgra32Image(4, 3, new uint[12]) { OriginX = 0, OriginY = 0 };
        var ras = new AnchoredFake(img);

        var (layer, x, y) = TextLayout.Place(ras, "hi", font, Ink, 200, 50, width);

        Assert.NotNull(layer);
        Assert.Same(img, layer);
        Assert.Equal(200 + expectedOffset, x);
        Assert.Equal(50, y); // y + OriginY, OriginY = 0
        Assert.Equal(0, ras.DrawCalls); // anchored path only, never legacy Draw
        Assert.Equal(1, ras.AnchoredCalls);
    }

    [Theory]
    [InlineData("left", 0)]
    [InlineData("center", 0)]
    [InlineData("right", 0)]
    public void Place_Anchored_AppliesOriginXAndOriginY(string align, int originY)
    {
        var font = MakeFont(align);
        var img = new Bgra32Image(4, 3, new uint[12]) { OriginX = -9, OriginY = originY - 5 };
        var ras = new AnchoredFake(img);

        var (layer, x, y) = TextLayout.Place(ras, "hi", font, Ink, 10, 20, 0);

        Assert.NotNull(layer);
        Assert.Equal(10 + img.OriginX, x);
        Assert.Equal(20 + img.OriginY, y);
    }

    // ---- fallback: fake without DrawAnchored override renders like before ----

    [Theory]
    [InlineData("left", 0)]
    [InlineData("center", 0)]
    [InlineData("right", 0)]
    [InlineData("left", 100)]
    [InlineData("center", 100)]
    [InlineData("right", 100)]
    public void Place_LegacyRasterizer_UsesOldTextOriginX(string align, int width)
    {
        var font = MakeFont(align);
        var img = new Bgra32Image(8, 3, new uint[24]) { OriginY = 4 };
        var ras = new LegacyOnly { Img = img };

        var (layer, x, y) = TextLayout.Place(ras, "hi", font, Ink, 30, 60, width);

        Assert.Same(img, layer);
        int expected = RenderGeometry.TextOriginX(align, 30, width, img.Width, font.Size);
        Assert.Equal(expected, x);
        Assert.Equal(60 + img.OriginY, y);
        Assert.Equal(1, ras.DrawCalls);
        Assert.Equal(0, ras.AnchoredCalls);
    }

    // ---- null from both draws renders nothing ----

    [Fact]
    public void Place_BothDrawsNull_ReturnsNullLayer()
    {
        var font = MakeFont("left");
        var ras = new NullRasterizer();

        var (layer, x, y) = TextLayout.Place(ras, "hi", font, Ink, 5, 6, 0);

        Assert.Null(layer);
        Assert.Equal(0, x);
        Assert.Equal(0, y);
    }

    // ---- renderer end-to-end: anchored layer lands at anchor + OriginX ----

    [Fact]
    public void Renderer_AnchoredText_PlacesLayerAtAnchorPlusOriginX()
    {
        var font = MakeFont("left");
        var label = Label(font, x: 10, y: 0, width: 0);
        var doc = DocWith(label);
        var ras = new AnchoredFake(new Bgra32Image(2, 1, new uint[] { Ink, Ink }) { OriginX = -3, OriginY = 0 });

        Bgra32Image frame = new OpenThemeRenderer(new NoImages(), ras).Render(doc, new NoData(), Now);

        // Ink column sits at layer left = anchor(10) + OriginX(-3) = 7.
        Assert.Equal(Ink, frame.GetPixel(7, 0));
    }

    [Fact]
    public void Renderer_LegacyText_StillUsesTextOriginX()
    {
        var font = MakeFont("left");
        var label = Label(font, x: 10, y: 0, width: 0);
        var doc = DocWith(label);
        var img = new Bgra32Image(2, 1, new uint[] { Ink, Ink }) { OriginY = 0 };
        var ras = new LegacyOnly { Img = img };

        Bgra32Image frame = new OpenThemeRenderer(new NoImages(), ras).Render(doc, new NoData(), Now);

        int expected = RenderGeometry.TextOriginX("left", 10, 0, img.Width, font.Size);
        Assert.Equal(Ink, frame.GetPixel(expected, 0));
    }

    // ---- helpers ----

    private static OpenFont MakeFont(string align) => new()
    {
        Family = "Segoe UI",
        Fallback = Array.Empty<string>(),
        FontAsset = null,
        Size = 18,
        Bold = false,
        LetterSpacing = 0,
        Align = align,
        Color = "#FFFFFF",
        Gradient = null,
    };

    private static OpenLabelElement Label(OpenFont font, int x, int y, int width) => new()
    {
        Kind = "label",
        Id = "lbl",
        Title = string.Empty,
        X = x,
        Y = y,
        Visible = true,
        Rotation = 0,
        Alpha = 255,
        Binding = null,
        Text = "Static",
        Width = width,
        Font = font,
    };

    private static OpenThemeDocument DocWith(OpenLabelElement label) => new()
    {
        SchemaVersion = "1.0",
        Name = "T853",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 128, Height = 128 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = new OpenElement[] { label },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    // Legacy rasterizer: no DrawAnchored override -> default null -> caller falls back to Draw.
    private sealed class LegacyOnly : ITextRasterizer
    {
        public Bgra32Image? Img { get; init; }
        public int DrawCalls { get; private set; }
        public int AnchoredCalls { get; private set; }

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            DrawCalls++;
            return Img;
        }
    }

    // Anchored rasterizer: DrawAnchored returns a layer; legacy Draw must never be called.
    private sealed class AnchoredFake : ITextRasterizer
    {
        private readonly Bgra32Image _img;
        public AnchoredFake(Bgra32Image img) => _img = img;
        public int DrawCalls { get; private set; }
        public int AnchoredCalls { get; private set; }

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            DrawCalls++;
            return null;
        }

        public Bgra32Image? DrawAnchored(string text, string family, double sizePx, uint argb, bool bold, string align)
        {
            AnchoredCalls++;
            return _img;
        }
    }

    private sealed class NullRasterizer : ITextRasterizer
    {
        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => null;
        public Bgra32Image? DrawAnchored(string text, string family, double sizePx, uint argb, bool bold, string align) => null;
    }

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new InvalidOperationException("no images");
    }

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }
}