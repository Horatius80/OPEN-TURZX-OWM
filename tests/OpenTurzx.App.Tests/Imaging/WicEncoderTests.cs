// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// S02 JPEG/PNG stages (S02 JPEG quality semantics, S01 4.5 207 PNG/JPEG frames, S12 D12 WIC encoders). RED.
public class WicEncoderTests
{
    private static Bgra32Image Gradient(int w, int h)
    {
        var px = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                uint r = (uint)(x * 255 / (w - 1));
                uint g = (uint)(y * 255 / (h - 1));
                uint b = (uint)((x + y) * 255 / (w + h - 2));
                px[y * w + x] = 0xFF000000u | (r << 16) | (g << 8) | b;
            }
        return new Bgra32Image(w, h, px);
    }

    private static Bgra32Image Noise(int w, int h, int seed)
    {
        var rnd = new Random(seed);
        var px = new uint[w * h];
        for (int i = 0; i < px.Length; i++)
            px[i] = 0xFF000000u | (uint)rnd.Next(0, 1 << 24);
        return new Bgra32Image(w, h, px);
    }

    private static BitmapSource DecodeJpeg(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        var dec = new JpegBitmapDecoder(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
    }

    private static uint[] ReadPixels(BitmapSource src)
    {
        int stride = src.PixelWidth * 4;
        var raw = new byte[stride * src.PixelHeight];
        src.CopyPixels(raw, stride, 0);
        var px = new uint[src.PixelWidth * src.PixelHeight];
        for (int i = 0; i < px.Length; i++)
            px[i] = BitConverter.ToUInt32(raw, i * 4);
        return px;
    }

    private static void AssertSoiEoi(byte[] b)
    {
        Assert.True(b.Length >= 4, "JPEG output too short");
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, b.Take(2).ToArray());
        Assert.Equal(new byte[] { 0xFF, 0xD9 }, b.Skip(b.Length - 2).ToArray());
    }

    [Fact]
    public void Jpeg_StartsWithSoi_AndEndsWithEoi()
    {
        byte[] bytes = new WicJpegEncoder().Encode(Gradient(64, 32), 95);
        AssertSoiEoi(bytes);
    }

    [Fact]
    public void Jpeg_DecodesToSourceDimensions()
    {
        byte[] bytes = new WicJpegEncoder().Encode(Gradient(64, 32), 95);
        BitmapSource decoded = DecodeJpeg(bytes);
        Assert.Equal(64, decoded.PixelWidth);
        Assert.Equal(32, decoded.PixelHeight);
    }

    [Fact]
    public void Jpeg_Quality95_IsLargerThanQuality20_ForNoisyImage()
    {
        var enc = new WicJpegEncoder();
        Bgra32Image noisy = Noise(128, 96, 7);
        int q95 = enc.Encode(noisy, 95).Length;
        int q20 = enc.Encode(noisy, 20).Length;
        Assert.True(q95 > q20, $"expected q95 ({q95}) > q20 ({q20})");
    }

    [Fact]
    public void Jpeg_Quality95_MeanAbsoluteError_BelowEightPerChannel()
    {
        Bgra32Image src = Gradient(64, 32);
        byte[] bytes = new WicJpegEncoder().Encode(src, 95);
        uint[] got = ReadPixels(DecodeJpeg(bytes));
        Assert.Equal(src.Pixels.Length, got.Length);

        double[] sum = new double[3];
        for (int i = 0; i < got.Length; i++)
        {
            sum[0] += Math.Abs((int)(src.Pixels[i] & 0xFF) - (int)(got[i] & 0xFF));
            sum[1] += Math.Abs((int)((src.Pixels[i] >> 8) & 0xFF) - (int)((got[i] >> 8) & 0xFF));
            sum[2] += Math.Abs((int)((src.Pixels[i] >> 16) & 0xFF) - (int)((got[i] >> 16) & 0xFF));
        }
        for (int c = 0; c < 3; c++)
        {
            double mae = sum[c] / got.Length;
            Assert.True(mae < 8.0, $"channel {c} MAE {mae:F2} >= 8");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-5)]
    public void Jpeg_OutOfRangeQuality_IsClamped_NoThrow(int quality)
    {
        byte[] bytes = new WicJpegEncoder().Encode(Gradient(64, 32), quality);
        AssertSoiEoi(bytes);
    }

    [Fact]
    public void Png_StartsWithPngSignature()
    {
        byte[] bytes = new WicPngEncoder().Encode(Gradient(17, 9));
        byte[] expected = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        Assert.True(bytes.Length >= expected.Length, "PNG output too short");
        Assert.Equal(expected, bytes.Take(expected.Length).ToArray());
    }

    [Fact]
    public void Png_RoundTrip_IsLossless_IncludingAlpha()
    {
        var px = new uint[17 * 9];
        for (int i = 0; i < px.Length; i++)
        {
            uint a = (uint)(i * 3 % 256);
            uint r = (uint)(i * 7 % 256);
            uint g = (uint)(i * 11 % 256);
            uint b = (uint)(i * 13 % 256);
            px[i] = (a << 24) | (r << 16) | (g << 8) | b;
        }
        var src = new Bgra32Image(17, 9, px);

        byte[] bytes = new WicPngEncoder().Encode(src);
        using var ms = new MemoryStream(bytes);
        var dec = new PngBitmapDecoder(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        BitmapSource conv = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);

        Assert.Equal(17, conv.PixelWidth);
        Assert.Equal(9, conv.PixelHeight);
        uint[] got = ReadPixels(conv);
        Assert.Equal(src.Pixels, got);
    }

    [Fact]
    public async Task Jpeg_FourParallelEncodes_OnNonUiThreads_Succeed()
    {
        var tasks = Enumerable.Range(0, 4)
            .Select(i => Task.Run(() => new WicJpegEncoder().Encode(Noise(64, 32, 100 + i), 90)))
            .ToArray();
        byte[][] results = await Task.WhenAll(tasks);
        Assert.Equal(4, results.Length);
        foreach (byte[] r in results)
            AssertSoiEoi(r);
    }
}
