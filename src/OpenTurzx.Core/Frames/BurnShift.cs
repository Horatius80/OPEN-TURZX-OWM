// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Core.Frames;

// S08 4.3.1 RO8 (burnPrevent = orbit pixel shift, every 3 minutes, 17-step orbit).
public static class BurnShift
{
    public const int StepMinutes = 3;

    private static readonly (int X, int Y)[] OrbitSteps =
    {
        (0, 0), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1),
        (2, 0), (2, 2), (0, 2), (-2, 2), (-2, 0), (-2, -2), (0, -2), (2, -2),
    };

    public static IReadOnlyList<(int X, int Y)> Orbit => OrbitSteps;

    // Cycle length 17: step 17 wraps to the origin (orbit[0]), then it repeats.
    public static (int X, int Y) OffsetAt(int step)
    {
        int m = ((step % 17) + 17) % 17;
        return OrbitSteps[m];
    }

    // dx right, dy down, panel pixels; uncovered edge repeated. dst must hold w*h pixels and not alias src.
    public static void Apply(ReadOnlySpan<uint> src, Span<uint> dst, int w, int h, int dx, int dy)
    {
        if (dx == 0 && dy == 0)
        {
            src.Slice(0, w * h).CopyTo(dst);
            return;
        }
        for (int y = 0; y < h; y++)
        {
            int sy = Math.Clamp(y - dy, 0, h - 1);
            ReadOnlySpan<uint> row = src.Slice(sy * w, w);
            Span<uint> o = dst.Slice(y * w, w);
            for (int x = 0; x < w; x++) o[x] = row[Math.Clamp(x - dx, 0, w - 1)];
        }
    }

    public static Bgra32Image Apply(Bgra32Image img, int dx, int dy)
    {
        var dst = new uint[img.Width * img.Height];
        Apply(img.Pixels, dst, img.Width, img.Height, dx, dy);
        return new Bgra32Image(img.Width, img.Height, dst);
    }
}
