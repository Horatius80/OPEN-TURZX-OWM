// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;

namespace OpenTurzx.Core.Render;

// Pure managed raster helpers. Layers are Bgra32Image (ARGB uint, non-premultiplied).
internal static class Raster
{
    public static uint ParseColour(string s)
    {
        string h = s.StartsWith('#') ? s[1..] : s;
        uint v = uint.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return h.Length <= 6 ? 0xFF000000u | v : v;
    }

    public static Bgra32Image NewLayer(int w, int h) => new(w, h, new uint[w * h]);

    public static void Fill(Bgra32Image img, uint argb) => Array.Fill(img.Pixels, argb);

    // Composite src onto dst at (ox, oy), source-over, extra opacity 0..255 multiplied into alpha.
    public static void Composite(Bgra32Image dst, Bgra32Image src, int ox, int oy, int opacity)
    {
        for (int sy = 0; sy < src.Height; sy++)
        {
            int dy = sy + oy;
            if (dy < 0 || dy >= dst.Height) continue;
            for (int sx = 0; sx < src.Width; sx++)
            {
                int dx = sx + ox;
                if (dx < 0 || dx >= dst.Width) continue;
                uint s = src.Pixels[sy * src.Width + sx];
                int sa = Mul255((int)(s >> 24), opacity);
                if (sa == 0) continue;
                uint d = dst.Pixels[dy * dst.Width + dx];
                int da = (int)(d >> 24);
                // out alpha = sa + da*(1-sa)
                int oa = sa + Mul255(da, 255 - sa);
                if (oa == 0) { dst.Pixels[dy * dst.Width + dx] = 0; continue; }
                uint r = Ch(s, d, 16, sa, da, oa);
                uint g = Ch(s, d, 8, sa, da, oa);
                uint b = Ch(s, d, 0, sa, da, oa);
                dst.Pixels[dy * dst.Width + dx] = ((uint)oa << 24) | (r << 16) | (g << 8) | b;
            }
        }
    }

    private static uint Ch(uint s, uint d, int shift, int sa, int da, int oa)
    {
        int sc = (int)((s >> shift) & 0xFF);
        int dc = (int)((d >> shift) & 0xFF);
        int dw = Mul255(da, 255 - sa);
        int v = (sc * sa + dc * dw + oa / 2) / oa;
        return (uint)Math.Min(255, v);
    }

    private static int Mul255(int a, int b)
    {
        int t = a * b + 128;
        return (t + (t >> 8)) >> 8;
    }

    // Clockwise rotation (y down) of src, whose top-left sits at (ox, oy) on the canvas, about the continuous
    // canvas point (cx, cy). Nearest-neighbour inverse mapping at destination pixel centres.
    // Result is a canvas-sized layer (w x h) with offset 0.
    public static Bgra32Image Rotate(Bgra32Image src, int ox, int oy, double cx, double cy, double degrees, int w, int h)
    {
        var dst = NewLayer(w, h);
        double rad = degrees * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                double sx = cx + dx * cos + dy * sin - ox;
                double sy = cy - dx * sin + dy * cos - oy;
                int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                if (ix < 0 || iy < 0 || ix >= src.Width || iy >= src.Height) continue;
                dst.Pixels[y * w + x] = src.Pixels[iy * src.Width + ix];
            }
        }
        return dst;
    }
}
