// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// S03 sec 3.4 (font resolution, fontAsset, app default "Segoe UI"), S03 image asset rules, S12 D12 (inbox WIC/WPF). RED.
// Decoder corrupt-input contract: the seam throws InvalidDataException; the theme loader maps it to E-LIMIT (S03 sec 6).
// Collection "Views": the static WpfTextRasterizer.ThreadsCreated counter must not be bumped by parallel classes.
[Collection("Views")]
public class RenderSeamTests
{
    // ---------- helpers ----------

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

    private static uint[] ReadPixels(BitmapSource src)
    {
        BitmapSource conv = src.Format == PixelFormats.Bgra32
            ? src
            : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int stride = conv.PixelWidth * 4;
        var raw = new byte[stride * conv.PixelHeight];
        conv.CopyPixels(raw, stride, 0);
        var px = new uint[conv.PixelWidth * conv.PixelHeight];
        for (int i = 0; i < px.Length; i++)
            px[i] = BitConverter.ToUInt32(raw, i * 4);
        return px;
    }

    private static byte[] EncodeGif(params uint[] framesArgb)
    {
        var enc = new GifBitmapEncoder();
        foreach (uint argb in framesArgb)
        {
            var px = new uint[2 * 2];
            Array.Fill(px, argb);
            var bmp = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, px.SelectMany(BitConverter.GetBytes).ToArray(), 2 * 4);
            bmp.Freeze();
            enc.Frames.Add(BitmapFrame.Create(bmp));
        }
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    // ---------- image decoder (S12 D12 WIC) ----------

    [Fact]
    public void Decoder_PngWithAlpha_DecodesToExactBgra()
    {
        var px = new uint[4 * 3];
        for (int i = 0; i < px.Length; i++)
        {
            uint a = (uint)(i * 21 % 256);
            uint r = (uint)(i * 7 % 256);
            uint g = (uint)(i * 11 % 256);
            uint b = (uint)(i * 13 % 256);
            px[i] = (a << 24) | (r << 16) | (g << 8) | b;
        }
        var src = new Bgra32Image(4, 3, px);
        byte[] png = new WicPngEncoder().Encode(src);

        Bgra32Image got = new WicImageDecoder().Decode("assets/a.png", png);

        Assert.Equal(4, got.Width);
        Assert.Equal(3, got.Height);
        Assert.Equal(src.Pixels, got.Pixels);
    }

    [Fact]
    public void Decoder_Jpeg_DecodesToRightSize()
    {
        byte[] jpg = new WicJpegEncoder().Encode(Gradient(64, 32), 95);

        Bgra32Image got = new WicImageDecoder().Decode("assets/b.jpg", jpg);

        Assert.Equal(64, got.Width);
        Assert.Equal(32, got.Height);
        Assert.Equal(64 * 32, got.Pixels.Length);
    }

    [Fact]
    public void Decoder_CorruptBytes_ThrowsInvalidDataException()
    {
        byte[] garbage = { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 };

        Assert.Throws<InvalidDataException>(() => new WicImageDecoder().Decode("assets/bad.png", garbage));
    }

    [Fact]
    public void Decoder_Gif_FirstFrameDecodes()
    {
        // Two frames: red then blue. Only the first frame may be returned.
        byte[] gif = EncodeGif(0xFFFF0000u, 0xFF0000FFu);

        Bgra32Image got = new WicImageDecoder().Decode("assets/anim.gif", gif);

        Assert.Equal(2, got.Width);
        Assert.Equal(2, got.Height);
        Assert.All(got.Pixels, p => Assert.Equal(0xFFFF0000u, p));
    }

    // ---------- font catalog (S03 sec 3.4) ----------

    [Fact]
    public void FontCatalog_SegoeUi_IsInstalledOnWindows()
    {
        var catalog = new WpfFontCatalog();

        Assert.True(catalog.IsInstalled("Segoe UI"));
    }

    [Fact]
    public void FontCatalog_NoSuchFont_IsNotInstalled()
    {
        var catalog = new WpfFontCatalog();

        Assert.False(catalog.IsInstalled("NoSuchFont_123"));
    }

    [Fact]
    public void FontCatalog_GarbageAsset_ReturnsFalseWithoutThrowing()
    {
        var catalog = new WpfFontCatalog();
        byte[] garbage = { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x11, 0x22, 0x33 };

        bool ok = catalog.TryLoadAsset("assets/bad.ttf", garbage, out string family);

        Assert.False(ok);
        Assert.True(string.IsNullOrEmpty(family), "family must be empty when the asset does not load");
    }

    // ---------- text rasterizer (S03 sec 3.4) ----------

    [Fact]
    public void Rasterizer_HiSegoeUi24_ReturnsOpaqueWhiteGlyphs()
    {
        var r = new WpfTextRasterizer();

        Bgra32Image? img = r.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFFu);

        Assert.NotNull(img);
        Assert.InRange(img!.Height, 18, 40);
        Assert.True(img.Width > 0, "width must be positive");
        var alphas = img.Pixels.Select(p => (p >> 24) & 0xFF).ToArray();
        Assert.Contains(alphas, a => a > 0);
        // Every visibly coloured pixel (alpha >= 0x40) must be white-ish: each channel >= 0xE0.
        foreach (uint p in img.Pixels)
        {
            if (((p >> 24) & 0xFF) < 0x40) continue;
            Assert.True(((p >> 16) & 0xFF) >= 0xE0, $"R low in {p:X8}");
            Assert.True(((p >> 8) & 0xFF) >= 0xE0, $"G low in {p:X8}");
            Assert.True((p & 0xFF) >= 0xE0, $"B low in {p:X8}");
        }
    }

    [Fact]
    public void Rasterizer_EmptyString_ReturnsNull()
    {
        var r = new WpfTextRasterizer();

        Bgra32Image? img = r.Draw("", "Segoe UI", 24, 0xFFFFFFFFu);

        Assert.Null(img);
    }

    [Fact]
    public void Rasterizer_HalfAlphaArgb_RespectsAlpha()
    {
        var r = new WpfTextRasterizer();

        Bgra32Image? img = r.Draw("Hi", "Segoe UI", 24, 0x80FFFFFFu);

        Assert.NotNull(img);
        uint maxAlpha = img!.Pixels.Max(p => (p >> 24) & 0xFF);
        Assert.True(maxAlpha > 0, "text must produce some coverage");
        Assert.True(maxAlpha <= 0x80 + 8, $"max alpha {maxAlpha:X2} exceeds 0x80 + tolerance");
    }

    [Fact]
    public async Task Rasterizer_OffThreadTaskRun_ReturnsImage()
    {
        var r = new WpfTextRasterizer();

        Bgra32Image? img = await Task.Run(() => r.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFFu));

        Assert.NotNull(img);
        Assert.Contains(img!.Pixels, p => ((p >> 24) & 0xFF) > 0);
    }

    // ---------- worker reuse / lifecycle (S03 sec 3.4, S12 D12). RED: one STA worker per rasterizer. ----------

    [Fact]
    public void Rasterizer_FiftySequentialCalls_CreateAtMostOneWorkerAndStayByteIdentical()
    {
        using var r = new WpfTextRasterizer();
        Bgra32Image? first = r.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFFu);
        Assert.NotNull(first);
        int before = WpfTextRasterizer.ThreadsCreated;

        for (int i = 0; i < 50; i++)
        {
            Bgra32Image? img = r.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFFu);
            Assert.NotNull(img);
            Assert.Equal(first!.Width, img!.Width);
            Assert.Equal(first.Height, img.Height);
            Assert.Equal(first.Pixels, img.Pixels);
        }

        int created = WpfTextRasterizer.ThreadsCreated - before;
        Assert.InRange(created, 0, 1);
    }

    [Fact]
    public async Task Rasterizer_EightParallelCallersTenCallsEach_CompleteWithinBoundAndIdentical()
    {
        using var r = new WpfTextRasterizer();
        Bgra32Image? reference = r.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFFu);
        Assert.NotNull(reference);

        var sw = Stopwatch.StartNew();
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            var batch = new Bgra32Image?[10];
            for (int i = 0; i < 10; i++)
                batch[i] = r.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFFu);
            return batch;
        })).ToArray();
        var all = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"80 calls took {sw.Elapsed.TotalSeconds:F1} s");
        int count = 0;
        foreach (var batch in all)
            foreach (Bgra32Image? img in batch)
            {
                Assert.NotNull(img);
                Assert.Equal(reference!.Width, img!.Width);
                Assert.Equal(reference.Height, img.Height);
                Assert.Equal(reference.Pixels, img.Pixels);
                count++;
            }
        Assert.Equal(80, count);
    }

    [Fact]
    public void Rasterizer_AfterDispose_ThrowsObjectDisposedException()
    {
        var r = new WpfTextRasterizer();
        Bgra32Image? img = r.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFFu);
        Assert.NotNull(img);

        r.Dispose();

        Assert.Throws<ObjectDisposedException>(() => r.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFFu));
        Assert.Null(Record.Exception(() => r.Dispose()));
    }
}
