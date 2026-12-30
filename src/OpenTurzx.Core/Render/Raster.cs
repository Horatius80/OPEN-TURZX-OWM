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

    // Premultiplied-alpha box/area resampler for crisp downscaling of logos/icons onto any panel resolution.
    public static Bgra32Image ResizeArea(Bgra32Image src, int dstW, int dstH)
    {
        dstW = Math.Max(1, dstW);
        dstH = Math.Max(1, dstH);
        if (src.Width == dstW && src.Height == dstH) return src;
        var dst = NewLayer(dstW, dstH);
        double scaleX = (double)src.Width / dstW;
        double scaleY = (double)src.Height / dstH;
        for (int dy = 0; dy < dstH; dy++)
        {
            double sy0 = dy * scaleY;
            double sy1 = Math.Max(sy0 + 1e-6, (dy + 1) * scaleY);
            int y0 = Math.Clamp((int)Math.Floor(sy0), 0, src.Height - 1);
            int y1 = Math.Clamp((int)Math.Ceiling(sy1) - 1, y0, src.Height - 1);
            for (int dx = 0; dx < dstW; dx++)
            {
                double sx0 = dx * scaleX;
                double sx1 = Math.Max(sx0 + 1e-6, (dx + 1) * scaleX);
                int x0 = Math.Clamp((int)Math.Floor(sx0), 0, src.Width - 1);
                int x1 = Math.Clamp((int)Math.Ceiling(sx1) - 1, x0, src.Width - 1);
                double wSum = 0, aSum = 0, rSum = 0, gSum = 0, bSum = 0;
                for (int sy = y0; sy <= y1; sy++)
                {
                    double wy = Math.Min(sy + 1.0, sy1) - Math.Max(sy, sy0);
                    if (wy <= 0) wy = 1.0;
                    int row = sy * src.Width;
                    for (int sx = x0; sx <= x1; sx++)
                    {
                        double wx = Math.Min(sx + 1.0, sx1) - Math.Max(sx, sx0);
                        if (wx <= 0) wx = 1.0;
                        double weight = wx * wy;
                        uint p = src.Pixels[row + sx];
                        double a = ((p >> 24) & 0xFF) / 255.0;
                        wSum += weight;
                        aSum += weight * a;
                        rSum += weight * ((p >> 16) & 0xFF) * a;
                        gSum += weight * ((p >> 8) & 0xFF) * a;
                        bSum += weight * (p & 0xFF) * a;
                    }
                }
                if (wSum <= 0 || aSum <= 1e-6) continue;
                int oa = Math.Clamp((int)Math.Round((aSum / wSum) * 255.0), 0, 255);
                if (oa == 0) continue;
                int or = Math.Clamp((int)Math.Round(rSum / aSum), 0, 255);
                int og = Math.Clamp((int)Math.Round(gSum / aSum), 0, 255);
                int ob = Math.Clamp((int)Math.Round(bSum / aSum), 0, 255);
                dst.Pixels[dy * dstW + dx] = ((uint)oa << 24) | ((uint)or << 16) | ((uint)og << 8) | (uint)ob;
            }
        }
        return dst;
    }
}
