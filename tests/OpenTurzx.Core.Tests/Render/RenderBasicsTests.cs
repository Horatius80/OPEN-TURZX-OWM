// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 8 T20 (z-order), T21 (visibility, alpha), T01-style background fill.
// Documents are built directly as models; images come from a fake solid-colour decoder (20x20).
public class RenderBasicsTests
{
    private sealed class SolidDecoder : IImageDecoder
    {
        private static readonly Dictionary<string, uint> Colours = new(StringComparer.Ordinal)
        {
            ["red.png"] = 0xFFFF0000u,
            ["green.png"] = 0xFF00FF00u,
            ["black.png"] = 0xFF000000u,
        };

        public Bgra32Image Decode(string assetName, byte[] bytes)
        {
            uint colour = Colours[assetName];
            var pixels = new uint[20 * 20];
            Array.Fill(pixels, colour);
            return new Bgra32Image(20, 20, pixels);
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
            Name = "Render",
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

    private static Bgra32Image RenderDoc(OpenThemeDocument doc) =>
        new OpenThemeRenderer(new SolidDecoder()).Render(doc, new NoData(), new DateTime(2026, 11, 13, 12, 0, 0));

    [Fact]
    public void BackgroundFill_CanvasStartsFilledWithOpaqueBackground()
    {
        const uint expected = 0xFF336699u; // "#336699", alpha 255
        Bgra32Image frame = RenderDoc(Doc("#336699"));

        Assert.Equal(64, frame.Width);
        Assert.Equal(64, frame.Height);
        Assert.Equal(64 * 64, frame.Pixels.Length);

        int mismatches = 0;
        for (int y = 0; y < frame.Height; y++)
        {
            for (int x = 0; x < frame.Width; x++)
            {
                if (frame.GetPixel(x, y) != expected)
                {
                    mismatches++;
                }
            }
        }
        Assert.Equal(0, mismatches);
        Assert.Equal(expected, frame.GetPixel(0, 0));
        Assert.Equal(expected, frame.GetPixel(63, 63));
    }

    [Fact]
    public void ZOrder_LaterElementCoversEarlierOne()
    {
        // T20: red 20x20 at (10,10), then green 20x20 at (20,20), background black.
        Bgra32Image frame = RenderDoc(Doc("#000000",
            Img("red", "red.png", 10, 10),
            Img("green", "green.png", 20, 20)));

        Assert.Equal(0xFF00FF00u, frame.GetPixel(25, 25)); // overlap: green on top
        Assert.Equal(0xFFFF0000u, frame.GetPixel(15, 15)); // red only
        Assert.Equal(0xFF00FF00u, frame.GetPixel(35, 35)); // green only
        Assert.Equal(0xFF000000u, frame.GetPixel(5, 5));   // background
    }

    [Fact]
    public void ZOrder_SwappedArrayOrder_RedOnTopInOverlap()
    {
        // T20 swap: array order reversed (green at index 0 = bottom, red at index 1 = top).
        Bgra32Image frame = RenderDoc(Doc("#000000",
            Img("green", "green.png", 20, 20),
            Img("red", "red.png", 10, 10)));

        Assert.Equal(0xFFFF0000u, frame.GetPixel(25, 25)); // overlap: red on top now
        Assert.Equal(0xFFFF0000u, frame.GetPixel(15, 15));
        Assert.Equal(0xFF00FF00u, frame.GetPixel(35, 35));
        Assert.Equal(0xFF000000u, frame.GetPixel(5, 5));
    }

    [Fact]
    public void Visibility_InvisibleElementIsNotDrawn()
    {
        // T21: visible=false leaves the canvas unchanged. Red used (not black) so a draw would be detectable.
        Bgra32Image frame = RenderDoc(Doc("#000000",
            Img("hidden", "red.png", 10, 10, visible: false)));

        Assert.Equal(0xFF000000u, frame.GetPixel(15, 15));
        Assert.Equal(0xFF000000u, frame.GetPixel(25, 25));
        Assert.Equal(0xFF000000u, frame.GetPixel(0, 0));
    }

    [Fact]
    public void Alpha128_BlackOverWhite_YieldsChannelValue127()
    {
        // T21: black at alpha 128 over opaque white -> 127 on every channel (sec 3.3 example).
        Bgra32Image frame = RenderDoc(Doc("#FFFFFF",
            Img("black", "black.png", 10, 10, alpha: 128)));

        Assert.Equal(0xFF7F7F7Fu, frame.GetPixel(15, 15));
        Assert.Equal(0xFFFFFFFFu, frame.GetPixel(0, 0));
    }

    [Fact]
    public void Alpha0_ChangesNothing()
    {
        // T21: element alpha 0 over black background leaves every pixel of the element area unchanged.
        Bgra32Image frame = RenderDoc(Doc("#000000",
            Img("red", "red.png", 10, 10, alpha: 0)));

        Assert.Equal(0xFF000000u, frame.GetPixel(15, 15));
        Assert.Equal(0xFF000000u, frame.GetPixel(29, 29));
    }
}
