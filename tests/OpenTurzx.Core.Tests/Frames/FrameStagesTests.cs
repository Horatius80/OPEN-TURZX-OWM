// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S02 sec 5 pure stages: P1-P4, P6 (pixel), R1-R6 (orientation), F1-F5 (fit). P5 and R7 deferred.
public class FrameStagesTests
{
    private const uint Black = 0xFF000000u;
    private const uint White = 0xFFFFFFFFu;

    private static uint Argb(byte a, byte r, byte g, byte b) =>
        ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    private static Bgra32Image Img(int w, int h, params uint[] px) => new(w, h, px);

    private static Bgra32Image Solid(int w, int h, uint argb) =>
        new(w, h, Enumerable.Repeat(argb, w * h).ToArray());

    // Pixel i (1-based) = 0xFF000000 | i, so 3x2 gives a..f in row-major order.
    private static Bgra32Image Letters(int w, int h) =>
        new(w, h, Enumerable.Range(1, w * h).Select(i => 0xFF000000u | (uint)i).ToArray());

    private static string Describe(Bgra32Image img)
    {
        var rows = new List<string>();
        for (int y = 0; y < img.Height; y++)
        {
            var cells = new List<string>();
            for (int x = 0; x < img.Width; x++)
                cells.Add(((char)('a' - 1 + (int)(img.GetPixel(x, y) & 0xFF))).ToString());
            rows.Add(string.Join(" ", cells));
        }
        return string.Join(" / ", rows);
    }

    private static void AssertRect(Bgra32Image img, int x0, int y0, int x1, int y1, uint expected)
    {
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
                Assert.Equal(expected, img.GetPixel(x, y));
    }

    private sealed class FakeEncoder : IJpegEncoder
    {
        public List<int> Qualities { get; } = new();
        public int Size { get; init; }

        public byte[] Encode(Bgra32Image image, int quality)
        {
            Qualities.Add(quality);
            return new byte[Size];
        }
    }

    // ---- Pixel conversion (S02 5 P1-P4, P6) ----

    [Fact]
    public void P1_Bgra_to_Bgr24_pads_each_row_to_four_bytes()
    {
        var img = Img(2, 1, Argb(255, 3, 2, 1), Argb(255, 30, 20, 10));
        byte[] got = PixelConvert.ToBgr24(img);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0x0A, 0x14, 0x1E, 0x00, 0x00 }, got);
    }

    [Fact]
    public void P2_Serial_compact_alpha_0xF0_gives_FF_FF_10()
    {
        var img = Img(1, 1, Argb(0xF0, 0x10, 0xFF, 0xFF));
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0x10 }, PixelConvert.ToSerialCompact(img));
    }

    [Fact]
    public void P2_Serial_compact_alpha_0x00_gives_FC_FC_10()
    {
        var img = Img(1, 1, Argb(0x00, 0x10, 0xFF, 0xFF));
        Assert.Equal(new byte[] { 0xFC, 0xFC, 0x10 }, PixelConvert.ToSerialCompact(img));
    }

    [Fact]
    public void P3_Serial_raw_appends_alpha_byte()
    {
        var img = Img(1, 1, Argb(0xF0, 0x10, 0xFF, 0xFF));
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0x10, 0xF0 }, PixelConvert.ToSerialRaw(img));
    }

    [Fact]
    public void P4_Rgb565_red_full_gives_00_F8()
    {
        Assert.Equal(new byte[] { 0x00, 0xF8 }, PixelConvert.ToRgb565(Img(1, 1, Argb(0xFF, 0xFF, 0x00, 0x00))));
    }

    [Fact]
    public void P4_Rgb565_green_full_gives_E0_07()
    {
        Assert.Equal(new byte[] { 0xE0, 0x07 }, PixelConvert.ToRgb565(Img(1, 1, Argb(0xFF, 0x00, 0xFF, 0x00))));
    }

    [Fact]
    public void P4_Rgb565_blue_full_gives_1F_00()
    {
        Assert.Equal(new byte[] { 0x1F, 0x00 }, PixelConvert.ToRgb565(Img(1, 1, Argb(0xFF, 0x00, 0x00, 0xFF))));
    }

    [Fact]
    public void P6_Oversize_jpeg_retries_q80_then_q60_then_drops_and_counts_error()
    {
        var enc = new FakeEncoder { Size = 950001 };
        var stage = new JpegStage(enc, 950000);

        byte[]? result = stage.Encode(Solid(16, 16, White), 95);

        Assert.Null(result);
        Assert.Equal(new List<int> { 95, 80, 60 }, enc.Qualities);
        Assert.Equal(1, stage.ErrorCount);
    }

    // T969 (VND3 row 21): JpegStage default limit is the original 950000, boundary inclusive.
    [Fact]
    public void P6_JpegStage_default_limit_is_950000_boundary_inclusive()
    {
        var encAt = new FakeEncoder { Size = 950000 };
        var stageAt = new JpegStage(encAt);
        byte[]? at = stageAt.Encode(Solid(16, 16, White), 95);
        Assert.NotNull(at);
        Assert.Equal(950000, at!.Length);
        Assert.Equal(new List<int> { 95 }, encAt.Qualities);

        var encOver = new FakeEncoder { Size = 950001 };
        var stageOver = new JpegStage(encOver);
        byte[]? over = stageOver.Encode(Solid(16, 16, White), 95);
        Assert.Null(over);
        Assert.Equal(1, stageOver.ErrorCount);
    }

    // ---- Orientation (S02 5 R1-R6) ----
    // Canvas 3x2: row 1 = a b c, row 2 = d e f.

    [Fact]
    public void R1_Rotation_0_is_identity()
    {
        Assert.Equal("a b c / d e f", Describe(Orientation.Apply(Letters(3, 2), 0)));
    }

    [Fact]
    public void R2_Rotation_90_gives_2x3()
    {
        Assert.Equal("d a / e b / f c", Describe(Orientation.Apply(Letters(3, 2), 90)));
    }

    [Fact]
    public void R3_Rotation_180()
    {
        Assert.Equal("f e d / c b a", Describe(Orientation.Apply(Letters(3, 2), 180)));
    }

    [Fact]
    public void R4_Rotation_270_gives_2x3()
    {
        Assert.Equal("c f / b e / a d", Describe(Orientation.Apply(Letters(3, 2), 270)));
    }

    [Fact]
    public void R5_MirrorH_flips_columns()
    {
        Assert.Equal("c b a / f e d", Describe(Orientation.Apply(Letters(3, 2), 0, mirrorH: true)));
    }

    [Fact]
    public void R5_MirrorV_flips_rows()
    {
        Assert.Equal("d e f / a b c", Describe(Orientation.Apply(Letters(3, 2), 0, mirrorV: true)));
    }

    [Fact]
    public void R5_MirrorH_then_rotate_90_mirrors_first()
    {
        Assert.Equal("f c / e b / d a", Describe(Orientation.Apply(Letters(3, 2), 90, mirrorH: true)));
    }

    [Fact]
    public void R6_Four_rotations_of_90_are_identity()
    {
        var img = Letters(3, 2);
        for (int i = 0; i < 4; i++)
            img = Orientation.Apply(img, 90);
        Assert.Equal("a b c / d e f", Describe(img));
    }

    [Fact]
    public void R6_Rotation_90_then_270_is_identity()
    {
        var img = Orientation.Apply(Orientation.Apply(Letters(3, 2), 90), 270);
        Assert.Equal("a b c / d e f", Describe(img));
    }

    // ---- Fit (S02 5 F1-F5) ----

    [Fact]
    public void F1_Same_size_is_byte_identical()
    {
        var src = Letters(3, 2);
        var result = Fit.Apply(src, 3, 2, FitMode.Letterbox, ResampleFilter.Nearest);
        Assert.Equal(3, result.Width);
        Assert.Equal(2, result.Height);
        Assert.Equal(src.Pixels, result.Pixels);
    }

    [Fact]
    public void F2_Letterbox_960x320_into_480x480_places_content_at_y160_with_black_bars()
    {
        var result = Fit.Apply(Solid(960, 320, White), 480, 480, FitMode.Letterbox, ResampleFilter.Nearest);
        Assert.Equal(480, result.Width);
        Assert.Equal(480, result.Height);
        AssertRect(result, 0, 0, 480, 160, Black);
        AssertRect(result, 0, 160, 480, 320, White);
        AssertRect(result, 0, 320, 480, 480, Black);
    }

    [Fact]
    public void F3_Letterbox_320x960_into_480x480_places_content_at_x160_with_black_bars()
    {
        var result = Fit.Apply(Solid(320, 960, White), 480, 480, FitMode.Letterbox, ResampleFilter.Nearest);
        Assert.Equal(480, result.Width);
        Assert.Equal(480, result.Height);
        AssertRect(result, 0, 0, 160, 480, Black);
        AssertRect(result, 160, 0, 320, 480, White);
        AssertRect(result, 320, 0, 480, 480, Black);
    }

    [Fact]
    public void F6_Letterbox_transparent_bars_when_opaqueBars_false()
    {
        var result = Fit.Apply(Solid(960, 320, White), 480, 480, FitMode.Letterbox, ResampleFilter.Nearest, opaqueBars: false);
        AssertRect(result, 0, 0, 480, 160, 0x00000000u);
        AssertRect(result, 0, 160, 480, 320, White);
        AssertRect(result, 0, 320, 480, 480, 0x00000000u);
    }

    [Fact]
    public void F4_Cover_960x320_into_480x480_is_centred_crop_of_source_columns_320_to_639()
    {
        // Column index encoded in the colour: pixel = 0xFF000000 | x.
        var px = new uint[960 * 320];
        for (int y = 0; y < 320; y++)
            for (int x = 0; x < 960; x++)
                px[y * 960 + x] = 0xFF000000u | (uint)x;
        var src = new Bgra32Image(960, 320, px);

        var result = Fit.Apply(src, 480, 480, FitMode.Cover, ResampleFilter.Nearest);

        Assert.Equal(480, result.Width);
        Assert.Equal(480, result.Height);
        AssertRect(result, 0, 0, 1, 480, 0xFF000000u | 320u);
        AssertRect(result, 479, 0, 480, 480, 0xFF000000u | 639u);
        for (int y = 0; y < 480; y++)
            for (int x = 0; x < 480; x++)
            {
                uint col = result.GetPixel(x, y) & 0x00FFFFFFu;
                Assert.InRange(col, 320u, 639u);
            }
    }

    [Fact]
    public void F5_Equal_aspect_has_no_bars()
    {
        var result = Fit.Apply(Solid(960, 320, White), 1920, 640, FitMode.Letterbox, ResampleFilter.Nearest);
        Assert.Equal(1920, result.Width);
        Assert.Equal(640, result.Height);
        Assert.Equal(0, result.Pixels.Count(p => p == Black));
        Assert.Equal(1920 * 640, result.Pixels.Count(p => p == White));
    }
}
