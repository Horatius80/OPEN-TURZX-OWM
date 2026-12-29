// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S08 4.3.1 RO8 (burnPrevent orbit shift): pure shift function and the 17-step orbit.
// RED: BurnShift is a compile-only stub (identity shift, origin offset for every step).
public class BurnShiftTests
{
    private static Bgra32Image Img(int w, int h, int[] values)
    {
        var px = new uint[w * h];
        for (int i = 0; i < px.Length; i++) px[i] = 0xFF000000u | (uint)values[i];
        return new Bgra32Image(w, h, px);
    }

    // 5x4 source, pixel value = y*10 + x (readable in failure output).
    private static Bgra32Image Source5x4() => Img(5, 4, new[]
    {
         0,  1,  2,  3,  4,
        10, 11, 12, 13, 14,
        20, 21, 22, 23, 24,
        30, 31, 32, 33, 34,
    });

    // (1,0): content moves one pixel right, left column repeats the nearest edge pixel.
    [Fact]
    public void Shift_1_0_moves_content_right_and_repeats_left_column()
    {
        Bgra32Image shifted = BurnShift.Apply(Source5x4(), 1, 0);

        Bgra32Image expected = Img(5, 4, new[]
        {
             0,  0,  1,  2,  3,
            10, 10, 11, 12, 13,
            20, 20, 21, 22, 23,
            30, 30, 31, 32, 33,
        });
        Assert.Equal(5, shifted.Width);
        Assert.Equal(4, shifted.Height);
        Assert.Equal(expected.Pixels, shifted.Pixels);
    }

    // (-2,2): content moves two pixels left and two down; right columns and top rows repeat edge pixels.
    [Fact]
    public void Shift_minus2_2_moves_content_left_and_down_with_edge_repeat()
    {
        Bgra32Image shifted = BurnShift.Apply(Source5x4(), -2, 2);

        Bgra32Image expected = Img(5, 4, new[]
        {
            2, 3, 4, 4, 4,
            2, 3, 4, 4, 4,
            2, 3, 4, 4, 4,
           12, 13, 14, 14, 14,
        });
        Assert.Equal(5, shifted.Width);
        Assert.Equal(4, shifted.Height);
        Assert.Equal(expected.Pixels, shifted.Pixels);
    }

    // RO8 orbit: steps 0..16 are the listed offsets, step 17 is back to (0,0), the cycle then repeats.
    [Fact]
    public void Orbit_offsets_for_steps_0_to_17_match_spec_and_wrap_to_origin()
    {
        (int X, int Y)[] spec =
        {
            (0, 0), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1),
            (2, 0), (2, 2), (0, 2), (-2, 2), (-2, 0), (-2, -2), (0, -2), (2, -2),
            (0, 0),
        };
        Assert.Equal(18, spec.Length);
        for (int step = 0; step <= 17; step++)
            Assert.Equal(spec[step], BurnShift.OffsetAt(step));
        Assert.Equal(spec[1], BurnShift.OffsetAt(18));
    }
}
