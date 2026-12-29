// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

public sealed class ClockHandAssetTests
{
    private const int Size = 400;
    private const int Stride = Size * 4;

    [Theory]
    [InlineData("hour", 242, 244, 247, 190, 88, 209, 223)]
    [InlineData("minute", 23, 29, 35, 193, 32, 206, 225)]
    [InlineData("second", 255, 106, 69, 187, 24, 212, 252)]
    public void Hand_resource_is_transparent_400px_png_with_pivot_at_centre(
        string part, byte r, byte g, byte b, int minX, int minY, int maxX, int maxY)
    {
        using Stream? stream = typeof(AppBootstrap).Assembly.GetManifestResourceStream("OpenTurzx.App.ClockHands." + part + ".png");
        Assert.NotNull(stream);
        BitmapFrame frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(Size, frame.PixelWidth);
        Assert.Equal(Size, frame.PixelHeight);
        Assert.Equal(PixelFormats.Bgra32, frame.Format);

        var pixels = new byte[Stride * Size];
        frame.CopyPixels(pixels, Stride, 0);
        byte Alpha(int x, int y) => pixels[(y * Stride) + (x * 4) + 3];

        Assert.Equal(0, Alpha(0, 0));
        Assert.Equal(0, Alpha(Size - 1, 0));
        Assert.Equal(0, Alpha(0, Size - 1));
        Assert.Equal(0, Alpha(Size - 1, Size - 1));

        const int probe = (100 * Stride) + (200 * 4);
        Assert.Equal(new byte[] { b, g, r, 255 }, pixels[probe..(probe + 4)]);

        int left = Size, top = Size, right = -1, bottom = -1;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                if (Alpha(x, y) > 127)
                {
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        Assert.InRange(left, minX - 1, minX + 1);
        Assert.InRange(top, minY - 1, minY + 1);
        Assert.InRange(right, maxX - 1, maxX + 1);
        Assert.InRange(bottom, maxY - 1, maxY + 1);
    }
}
