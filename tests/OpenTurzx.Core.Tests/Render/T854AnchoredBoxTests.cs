// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T854: RenderGeometry.Box places text exactly where OpenThemeRenderer draws it.
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class T854AnchoredBoxTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);

    [Theory]
    [InlineData("left", 0)]
    [InlineData("left", 100)]
    [InlineData("center", 0)]
    [InlineData("center", 100)]
    [InlineData("right", 0)]
    [InlineData("right", 100)]
    public void Box_Anchored_EqualsDrawnLayerRectangle(string align, int width)
    {
        var rasterizer = new AnchoredFake();
        var label = MakeLabel(align, width, "Static");

        var frame = new OpenThemeRenderer(new NoImages(), rasterizer).Render(DocWith(label), new NoData(), Now);
        var box = RenderGeometry.Box(label, new RenderGeometryContext(rasterizer, new NoData(), Now));

        Assert.Equal(InkBounds(frame), box);
    }

    [Theory]
    [InlineData("left", 0)]
    [InlineData("center", 100)]
    [InlineData("right", 0)]
    public void Box_WithoutDrawAnchored_KeepsOldPlacement(string align, int width)
    {
        var label = MakeLabel(align, width, "Static");

        var box = RenderGeometry.Box(label, new RenderGeometryContext(new LegacyOnly(), new NoData(), Now));

        double x = RenderGeometry.TextOriginX(align, label.X, width, 40, label.Font.Size);
        Assert.Equal((x, label.Y - 2.0, 40.0, 20.0), box);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("Static", false)]
    public void Box_NothingDrawn_IsOnePixelAtElement(string text, bool hasRasterizer)
    {
        var label = MakeLabel("center", 100, text);
        var ctx = new RenderGeometryContext(hasRasterizer ? new AnchoredFake() : null, new NoData(), Now);

        Assert.Equal((50.0, 30.0, 1.0, 1.0), RenderGeometry.Box(label, ctx));
    }

    private static (double X, double Y, double W, double H) InkBounds(Bgra32Image frame)
    {
        int left = frame.Width, top = frame.Height, right = -1, bottom = -1;
        for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
            {
                if ((frame.Pixels[y * frame.Width + x] & 0x00FFFFFFu) == 0) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        return (left, top, right - left + 1, bottom - top + 1);
    }

    private static Bgra32Image Layer()
    {
        var pixels = new uint[40 * 20];
        Array.Fill(pixels, 0xFFFFFFFFu);
        return new Bgra32Image(40, 20, pixels) { OriginX = -7, OriginY = -2 };
    }

    private static OpenLabelElement MakeLabel(string align, int width, string text) => new()
    {
        Id = "t",
        X = 50,
        Y = 30,
        Visible = true,
        Rotation = 0,
        Alpha = 255,
        Binding = null,
        Text = text,
        Width = width,
        Font = new OpenFont { Family = "Segoe UI", Size = 18, Bold = false, Color = "#FFFFFF", Align = align },
    };

    private static OpenThemeDocument DocWith(OpenLabelElement label) => new()
    {
        SchemaVersion = "1.0",
        Name = "T854",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 256, Height = 128 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = new OpenElement[] { label },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private sealed class AnchoredFake : ITextRasterizer
    {
        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => Layer();

        public Bgra32Image? DrawAnchored(string text, string family, double sizePx, uint argb, bool bold, string align) => Layer();
    }

    private sealed class LegacyOnly : ITextRasterizer
    {
        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => Layer();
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
