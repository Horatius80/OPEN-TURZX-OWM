// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T1323 (R5-A3): a cached static layer is bound to asset content and canvas size.
public class OpenThemeRendererCacheKeyTests
{
    // Every pixel is opaque with the first asset byte in the blue channel.
    private sealed class ByteColourDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes)
        {
            var pixels = new uint[20 * 20];
            Array.Fill(pixels, 0xFF000000u | bytes[0]);
            return new Bgra32Image(20, 20, pixels);
        }
    }

    private sealed class BlockRasterizer : ITextRasterizer
    {
        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            var pixels = new uint[text.Length * 6 * 10];
            Array.Fill(pixels, argb);
            return new Bgra32Image(text.Length * 6, 10, pixels);
        }
    }

    private sealed class NoData : IRenderData
    {
        public IWeatherRenderData? Weather => null;
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private static readonly DateTime Now = new(2027, 1, 1, 12, 0, 0);

    private static OpenThemeDocument Doc(int canvas, OpenElement element, byte firstByte = 0) => new()
    {
        SchemaVersion = "1.0",
        Name = "cache",
        Author = "test",
        Canvas = new OpenCanvas { Width = canvas, Height = canvas },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 24,
        Elements = new[] { element },
        Assets = new Dictionary<string, byte[]> { ["a.png"] = new byte[] { firstByte, 1, 2, 3 } },
    };

    private static OpenImageElement Image(int x, int y, int rotation) => new()
    {
        Source = "a.png", Width = 20, Height = 20, X = x, Y = y, Rotation = rotation, Alpha = 255, Visible = true,
    };

    private static uint PixelAt(Bgra32Image image, int x, int y) => image.Pixels[y * image.Width + x];

    [Fact]
    public void Image_SameNameAndLength_DifferentContent_DrawsTheNewContent()
    {
        var renderer = new OpenThemeRenderer(new ByteColourDecoder());
        var first = renderer.Render(Doc(64, Image(0, 0, 0), 10), new NoData(), Now);
        var second = renderer.Render(Doc(64, Image(0, 0, 0), 200), new NoData(), Now);

        Assert.Equal(0xFF00000Au, PixelAt(first, 5, 5));
        Assert.Equal(0xFF0000C8u, PixelAt(second, 5, 5));
    }

    [Fact]
    public void RotatedImage_LargerCanvasAfterSmaller_IsNotClippedToTheSmallerOne()
    {
        var renderer = new OpenThemeRenderer(new ByteColourDecoder());
        renderer.Render(Doc(64, Image(60, 60, 90), 200), new NoData(), Now);
        var large = renderer.Render(Doc(128, Image(60, 60, 90), 200), new NoData(), Now);

        Assert.Equal(0xFF0000C8u, PixelAt(large, 70, 70));
    }

    [Fact]
    public void RotatedLabel_LargerCanvasAfterSmaller_IsNotClippedToTheSmallerOne()
    {
        var label = new OpenLabelElement
        {
            Text = "AAAA",
            Font = new OpenFont { Family = "Test", Size = 10, Color = "#FFFFFF", Align = "start" },
            X = 50, Y = 50, Rotation = 180, Alpha = 255, Visible = true,
        };
        var renderer = new OpenThemeRenderer(new ByteColourDecoder(), new BlockRasterizer());
        var fresh = new OpenThemeRenderer(new ByteColourDecoder(), new BlockRasterizer()).Render(Doc(128, label), new NoData(), Now);
        renderer.Render(Doc(64, label), new NoData(), Now);
        var reused = renderer.Render(Doc(128, label), new NoData(), Now);

        Assert.Contains(fresh.Pixels, p => p != 0xFF000000u);
        Assert.Equal(fresh.Pixels, reused.Pixels);
    }
}
