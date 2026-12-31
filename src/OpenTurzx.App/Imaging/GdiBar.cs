// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Gdi = System.Drawing;

namespace OpenTurzx.App.Imaging;

// T857: anti-aliased GDI+ drawing of a shape into a cropped layer; coordinates are relative to the element (X, Y).
internal static class GdiShapeLayer
{
    // The bitmap covers [left, left+width) x [top, top+height); OriginX/OriginY = crop position in element coordinates.
    public static Bgra32Image Draw(int left, int top, int width, int height, Action<Gdi.Graphics> paint)
    {
        using var bitmap = new Gdi.Bitmap(width, height, PixelFormat.Format32bppArgb);
        bitmap.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(bitmap))
        {
            // PixelOffsetMode stays default: it gives the half-pixel edges.
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.CompositingQuality = CompositingQuality.AssumeLinear;
            g.TranslateTransform(-left, -top);
            paint(g);
        }

        var px = new int[width * height];
        var data = bitmap.LockBits(new Gdi.Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(data.Scan0, px, 0, px.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if ((uint)px[y * width + x] >> 24 == 0) continue;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        if (maxX < 0) return new Bgra32Image(1, 1, new uint[1]);

        int w = maxX - minX + 1, h = maxY - minY + 1;
        var cropped = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                uint p = unchecked((uint)px[(minY + y) * width + minX + x]);
                cropped[y * w + x] = p >> 24 == 0 ? 0 : p;
            }
        return new Bgra32Image(w, h, cropped) { OriginX = left + minX, OriginY = top + minY };
    }
}

// T857: bar shapes (track, fill, segments, gradient, outline, knob).
internal static class GdiBar
{
    public static Bgra32Image? Draw(OpenBarElement e, double rate)
    {
        int length = e.Length, thickness = e.Thickness;
        if (length <= 0 || thickness <= 0) return null;

        bool horizontal = e.Direction is "ltr" or "rtl";
        bool reverse = e.Direction is "rtl" or "btt";
        var box = new Gdi.Rectangle(0, 0, horizontal ? length : thickness, horizontal ? thickness : length);
        int border = Math.Max(0, e.BorderWidth);
        int radius = e.CornerRadius;

        int fill = (int)Math.Truncate(length * rate + 1e-9);
        if (radius > 0 && rate > 0 && rate < 0.08) fill = (int)Math.Truncate(length * 0.08 + 1e-9);
        fill = Math.Clamp(fill, 0, length);

        Gdi.Color trackColour = Colour(e.TrackColor, e.TrackAlpha);
        Gdi.Color fillColour = Colour(e.FillColor, e.FillAlpha);

        // Rectangle of the given size along the bar, "start" px from the fill start end of "area".
        Gdi.Rectangle Along(Gdi.Rectangle area, int start, int size) => horizontal
            ? new Gdi.Rectangle(reverse ? area.Right - start - size : area.Left + start, area.Top, size, area.Height)
            : new Gdi.Rectangle(area.Left, reverse ? area.Bottom - start - size : area.Top + start, area.Width, size);

        bool hasSegments = e.Segments is not null;
        int segLen = 0, segGap = 0;
        if (e.Segments is { } seg)
        {
            bool legacyDefault = seg.Length <= 0 && seg.Gap <= 0;
            segLen = seg.Length > 0 ? seg.Length : 10;
            segGap = legacyDefault ? 2 : Math.Max(0, seg.Gap);
        }
        int segStep = segLen + segGap;

        int pad = Math.Max(border, e.KnobSize) + 2;
        return GdiShapeLayer.Draw(-pad, -pad, box.Width + 2 * pad, box.Height + 2 * pad, g =>
        {
            var inflated = Gdi.Rectangle.Inflate(box, border, border);
            if (e.TrackVisible && e.TrackFilled)
            {
                using var brush = new Gdi.SolidBrush(trackColour);
                if (!hasSegments)
                {
                    Fill(g, brush, inflated, radius);
                }
                else
                {
                    FillSegments(g, brush, box, length, segLen, segStep, radius, Along);
                }
            }

            if (fill > 0)
            {
                Gdi.Rectangle filled = Along(box, 0, fill);
                if (e.Gradient is { } gradient)
                {
                    using var brush = new LinearGradientBrush(filled, Gdi.Color.FromArgb(255, fillColour),
                        Gdi.Color.FromArgb(255, Colour(gradient.To, 255)),
                        horizontal ? LinearGradientMode.Vertical : LinearGradientMode.Horizontal);
                    if (hasSegments)
                        FillSegments(g, brush, box, fill, segLen, segStep, radius, Along);
                    else
                        Fill(g, brush, filled, radius);
                }
                else
                {
                    using var brush = new Gdi.SolidBrush(fillColour);
                    if (hasSegments)
                        FillSegments(g, brush, box, fill, segLen, segStep, radius, Along);
                    else
                        Fill(g, brush, filled, radius);
                }
            }

            if (e.TrackVisible && !e.TrackFilled && border > 0)
            {
                using var pen = new Gdi.Pen(Gdi.Color.FromArgb(255, trackColour), border * 2);
                if (radius > 0)
                {
                    using GraphicsPath path = Rounded(box, radius);
                    g.DrawPath(pen, path);
                }
                else
                {
                    g.DrawRectangle(pen, box);
                }
            }

            if (e.KnobSize > 0)
            {
                int size = e.KnobSize;
                float head = reverse ? length - fill : fill;
                float cx = horizontal ? head : box.Width / 2f;
                float cy = horizontal ? box.Height / 2f : head;
                using var outline = new Gdi.SolidBrush(trackColour);
                using var dot = new Gdi.SolidBrush(fillColour);
                g.FillEllipse(outline, cx - size / 2f, cy - size / 2f, size, size);
                if (size > 2) g.FillEllipse(dot, cx - size / 2f + 1, cy - size / 2f + 1, size - 2, size - 2);
            }
        });
    }

    // A stored alpha of 0 counts as opaque.
    private static Gdi.Color Colour(string colour, int alpha) =>
        Gdi.Color.FromArgb(unchecked((int)ShapeColour.Of(colour, alpha == 0 ? 255 : alpha)));

    private static void FillSegments(Gdi.Graphics g, Gdi.Brush brush, Gdi.Rectangle box, int span, int segLen, int segStep, int radius,
        Func<Gdi.Rectangle, int, int, Gdi.Rectangle> along)
    {
        if (span <= 0 || segLen <= 0) return;
        // Gap == 0 means touching segments: draw one continuous fill to avoid half-pixel AA seams.
        if (segStep <= segLen)
        {
            Gdi.Rectangle full = along(box, 0, span);
            if (radius > 0)
            {
                var state = g.Save();
                using GraphicsPath clip = Rounded(box, radius);
                g.SetClip(clip, CombineMode.Intersect);
                g.FillRectangle(brush, full);
                g.Restore(state);
            }
            else
            {
                g.FillRectangle(brush, full);
            }
            return;
        }

        if (radius > 0)
        {
            var state = g.Save();
            using GraphicsPath clip = Rounded(box, radius);
            g.SetClip(clip, CombineMode.Intersect);
            for (int a = 0; a < span; a += segStep)
                g.FillRectangle(brush, along(box, a, Math.Min(segLen, span - a)));
            g.Restore(state);
        }
        else
        {
            for (int a = 0; a < span; a += segStep)
                g.FillRectangle(brush, along(box, a, Math.Min(segLen, span - a)));
        }
    }

    private static void Fill(Gdi.Graphics g, Gdi.Brush brush, Gdi.Rectangle rect, int radius)
    {
        if (radius <= 0)
        {
            g.FillRectangle(brush, rect);
            return;
        }
        using GraphicsPath path = Rounded(rect, radius);
        g.FillPath(brush, path);
    }

    // The arc size is limited to the rect side, GDI+ rejects larger arcs.
    private static GraphicsPath Rounded(Gdi.Rectangle rect, int radius)
    {
        int width = Math.Min(2 * radius, rect.Width), height = Math.Min(2 * radius, rect.Height);
        var path = new GraphicsPath();
        path.AddArc(rect.Left, rect.Top, width, height, 180, 90);
        path.AddArc(rect.Right - width, rect.Top, width, height, 270, 90);
        path.AddArc(rect.Right - width, rect.Bottom - height, width, height, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - height, width, height, 90, 90);
        path.CloseFigure();
        return path;
    }
}
