// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.Core.Frames;

// S02 sec 2.2a (canvas -> panel buffer rotation, clockwise), S01 sec A1 (dev2 reply flag), S01 sec A8 (model table).

/// <summary>Output of the 2.2a rule for one frame. OutWidth/OutHeight = panel buffer size; Warning = unknown model.</summary>
public readonly record struct FrameOrientationResult(int TotalRotation, int OutWidth, int OutHeight, bool Warning);

public static class FrameOrientation
{
    public static FrameOrientationResult Resolve(string modelName, int canvasWidth, int canvasHeight, int userRotation, bool dev2Reply)
    {
        DisplayModel? model = DisplayModelTable.ByName(modelName);
        if (model == null) return new FrameOrientationResult(0, canvasWidth, canvasHeight, true);

        int u = ((userRotation % 360) + 360) % 360;
        if (dev2Reply && model.WideGate && (u == 0 || u == 180)) u = 180 - u;

        int bw = model.Width, bh = model.Height;
        int total;
        if (bw == bh || canvasWidth == canvasHeight)
        {
            total = u;
        }
        else
        {
            // CEO ruling: non-square panel clamps u 90 -> 0, 270 -> 180.
            if (u == 90) u = 0; else if (u == 270) u = 180;
            int m = (canvasWidth > canvasHeight) != (bw > bh) ? 90 : 0;
            total = (m + u) % 360;
        }
        return new FrameOrientationResult(total, bw, bh, false);
    }

    public static Bgra32Image Apply(Bgra32Image canvas, string modelName, int userRotation, bool dev2Reply)
    {
        FrameOrientationResult r = Resolve(modelName, canvas.Width, canvas.Height, userRotation, dev2Reply);
        return r.TotalRotation == 0 ? canvas : Rotate(canvas, r.TotalRotation);
    }

    /// <summary>Clockwise rotation of a BGRA buffer by 0/90/180/270. dst must hold w*h pixels.</summary>
    public static void Rotate(ReadOnlySpan<uint> src, Span<uint> dst, int w, int h, int degrees)
    {
        switch (degrees)
        {
            case 0:
                src.Slice(0, w * h).CopyTo(dst);
                break;
            case 90: // (x,y) -> (h-1-y, x), dst width h
                for (int y = 0; y < h; y++)
                {
                    int col = h - 1 - y;
                    ReadOnlySpan<uint> row = src.Slice(y * w, w);
                    for (int x = 0; x < w; x++) dst[(x * h) + col] = row[x];
                }
                break;
            case 180:
                for (int i = 0, n = w * h; i < n; i++) dst[n - 1 - i] = src[i];
                break;
            case 270: // (x,y) -> (y, w-1-x), dst width h
                for (int y = 0; y < h; y++)
                {
                    ReadOnlySpan<uint> row = src.Slice(y * w, w);
                    for (int x = 0; x < w; x++) dst[((w - 1 - x) * h) + y] = row[x];
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(degrees));
        }
    }

    public static Bgra32Image Rotate(Bgra32Image img, int degrees)
    {
        var dst = new uint[img.Width * img.Height];
        Rotate(img.Pixels, dst, img.Width, img.Height, degrees);
        bool swap = degrees == 90 || degrees == 270;
        return new Bgra32Image(swap ? img.Height : img.Width, swap ? img.Width : img.Height, dst);
    }
}
