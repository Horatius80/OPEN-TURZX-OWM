// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Core.Frames;

// S02 sec 2.2-2.4 pure stages. Pure managed, no transport.
public enum FitMode { Stretch, Letterbox, Cover }

public enum ResampleFilter { Bilinear, Nearest }

public static class PixelConvert
{
    // S02 2.4 BGR24 (WCH): drop A, rows padded to a multiple of 4 bytes.
    public static byte[] ToBgr24(Bgra32Image img)
    {
        int stride = (img.Width * 3 + 3) & ~3;
        var o = new byte[stride * img.Height];
        for (int y = 0; y < img.Height; y++)
        {
            int d = y * stride;
            for (int x = 0; x < img.Width; x++)
            {
                uint p = img.Pixels[y * img.Width + x];
                o[d++] = (byte)p;
                o[d++] = (byte)(p >> 8);
                o[d++] = (byte)(p >> 16);
            }
        }
        return o;
    }

    // S02 2.4 serial compact (S01 2.6): (B&0xFC)|((A>>4)>>2), (G&0xFC)|((A>>4)&3), R.
    public static byte[] ToSerialCompact(Bgra32Image img)
    {
        var o = new byte[img.Pixels.Length * 3];
        int d = 0;
        foreach (uint p in img.Pixels)
        {
            PackCompact(p, o.AsSpan(d, 3));
            d += 3;
        }
        return o;
    }

    // One serial compact pixel: B, G carry the upper alpha bits in their low two bits, then R.
    internal static void PackCompact(uint p, Span<byte> o)
    {
        int a4 = (int)(p >> 28);
        o[0] = (byte)(((byte)p & 0xFC) | (a4 >> 2));
        o[1] = (byte)(((byte)(p >> 8) & 0xFC) | (a4 & 3));
        o[2] = (byte)(p >> 16);
    }

    // S02 2.4 serial raw (S01 2.6): B,G,R,A.
    public static byte[] ToSerialRaw(Bgra32Image img)
    {
        var o = new byte[img.Pixels.Length * 4];
        int d = 0;
        foreach (uint p in img.Pixels)
        {
            o[d++] = (byte)p;
            o[d++] = (byte)(p >> 8);
            o[d++] = (byte)(p >> 16);
            o[d++] = (byte)(p >> 24);
        }
        return o;
    }

    // S02 2.4 RGB565 helper, disabled by default. 2 bytes per pixel, little-endian.
    public static byte[] ToRgb565(Bgra32Image img)
    {
        var o = new byte[img.Pixels.Length * 2];
        int d = 0;
        foreach (uint p in img.Pixels)
        {
            int r = (int)(p >> 16) & 0xFF, g = (int)(p >> 8) & 0xFF, b = (int)p & 0xFF;
            int v = ((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3);
            o[d++] = (byte)v;
            o[d++] = (byte)(v >> 8);
        }
        return o;
    }
}

public static class Orientation
{
    // S02 2.2: mirror first (H then V), then rotate clockwise by 0/90/180/270.
    public static Bgra32Image Apply(Bgra32Image src, int rotation, bool mirrorH = false, bool mirrorV = false)
    {
        if (rotation != 0 && rotation != 90 && rotation != 180 && rotation != 270)
            throw new ArgumentOutOfRangeException(nameof(rotation));
        int w = src.Width, h = src.Height;
        bool swap = rotation == 90 || rotation == 270;
        int dw = swap ? h : w, dh = swap ? w : h;
        var o = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int mx = mirrorH ? w - 1 - x : x;
                int my = mirrorV ? h - 1 - y : y;
                uint p = src.Pixels[y * w + x];
                int tx, ty;
                switch (rotation)
                {
                    case 90: tx = h - 1 - my; ty = mx; break;
                    case 180: tx = w - 1 - mx; ty = h - 1 - my; break;
                    case 270: tx = my; ty = w - 1 - mx; break;
                    default: tx = mx; ty = my; break;
                }
                o[ty * dw + tx] = p;
            }
        return new Bgra32Image(dw, dh, o);
    }
}

public static class Fit
{
    private const uint OpaqueBlack = 0xFF000000u;

    // S02 2.3: target = device native size. Same size -> unchanged input.
    public static Bgra32Image Apply(Bgra32Image src, int targetWidth, int targetHeight, FitMode mode,
        ResampleFilter filter = ResampleFilter.Bilinear, bool opaqueBars = true)
    {
        if (targetWidth <= 0 || targetHeight <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if (src.Width == targetWidth && src.Height == targetHeight) return src;

        if (mode == FitMode.Stretch)
            return Resample(src, 0, 0, src.Width, src.Height, targetWidth, targetHeight, filter);

        if (mode == FitMode.Cover)
        {
            // Centred crop with the target aspect, then scale.
            long cw = src.Width, ch = src.Height;
            if ((long)src.Width * targetHeight > (long)targetWidth * src.Height)
                cw = Math.Max(1, (long)src.Height * targetWidth / targetHeight);
            else
                ch = Math.Max(1, (long)src.Width * targetHeight / targetWidth);
            int cx = (int)((src.Width - cw) / 2), cy = (int)((src.Height - ch) / 2);
            return Resample(src, cx, cy, (int)cw, (int)ch, targetWidth, targetHeight, filter);
        }

        // Letterbox (S02 2.3 arithmetic).
        long lhs = (long)src.Width * targetHeight, rhs = (long)targetWidth * src.Height;
        int dw, dh, ox = 0, oy = 0;
        if (lhs == rhs) { dw = targetWidth; dh = targetHeight; }
        else if (lhs > rhs)
        {
            dw = targetWidth;
            dh = Math.Max(1, (int)((long)dw * src.Height / src.Width));
            oy = (targetHeight - dh) / 2;
        }
        else
        {
            dh = targetHeight;
            dw = Math.Max(1, (int)((long)dh * src.Width / src.Height));
            ox = (targetWidth - dw) / 2;
        }
        var scaled = Resample(src, 0, 0, src.Width, src.Height, dw, dh, filter);
        var o = new uint[targetWidth * targetHeight];
        Array.Fill(o, opaqueBars ? OpaqueBlack : 0x00000000u);
        for (int y = 0; y < dh; y++)
            Array.Copy(scaled.Pixels, y * dw, o, (oy + y) * targetWidth + ox, dw);
        return new Bgra32Image(targetWidth, targetHeight, o);
    }

    private static Bgra32Image Resample(Bgra32Image src, int cx, int cy, int cw, int ch, int dw, int dh,
        ResampleFilter filter)
    {
        var o = new uint[dw * dh];
        for (int y = 0; y < dh; y++)
            for (int x = 0; x < dw; x++)
            {
                if (filter == ResampleFilter.Nearest)
                {
                    int sx = cx + (int)((long)x * cw / dw);
                    int sy = cy + (int)((long)y * ch / dh);
                    o[y * dw + x] = src.Pixels[sy * src.Width + sx];
                    continue;
                }
                double fx = Math.Clamp((x + 0.5) * cw / dw - 0.5, 0, cw - 1);
                double fy = Math.Clamp((y + 0.5) * ch / dh - 0.5, 0, ch - 1);
                int x0 = (int)fx, y0 = (int)fy;
                int x1 = Math.Min(x0 + 1, cw - 1), y1 = Math.Min(y0 + 1, ch - 1);
                double tx = fx - x0, ty = fy - y0;
                uint p00 = src.Pixels[(cy + y0) * src.Width + cx + x0];
                uint p10 = src.Pixels[(cy + y0) * src.Width + cx + x1];
                uint p01 = src.Pixels[(cy + y1) * src.Width + cx + x0];
                uint p11 = src.Pixels[(cy + y1) * src.Width + cx + x1];
                uint r = 0;
                for (int s = 0; s < 32; s += 8)
                {
                    double a = ((p00 >> s) & 0xFF) * (1 - tx) + ((p10 >> s) & 0xFF) * tx;
                    double b = ((p01 >> s) & 0xFF) * (1 - tx) + ((p11 >> s) & 0xFF) * tx;
                    r |= (uint)Math.Clamp((int)Math.Round(a * (1 - ty) + b * ty), 0, 255) << s;
                }
                o[y * dw + x] = r;
            }
        return new Bgra32Image(dw, dh, o);
    }
}

// Seam for the app-layer WIC/JPEG adapter (P5 is tested there, not in Core).
public interface IJpegEncoder
{
    byte[] Encode(Bgra32Image image, int quality);
}

// S02 2.4 JPEG stage: retry at q80 then q60 when over maxBytes, then drop and count an error.
public sealed class JpegStage
{
    private readonly IJpegEncoder _encoder;
    private readonly int _maxBytes;

    public JpegStage(IJpegEncoder encoder, int maxBytes = 950000)
    {
        _encoder = encoder ?? throw new ArgumentNullException(nameof(encoder));
        _maxBytes = maxBytes;
    }

    public int ErrorCount { get; private set; }

    public byte[]? Encode(Bgra32Image image, int quality = 95)
    {
        foreach (int q in new[] { quality, 80, 60 })
        {
            byte[] b = _encoder.Encode(image, q);
            if (b.Length <= _maxBytes) return b;
        }
        ErrorCount++;
        return null;
    }
}
