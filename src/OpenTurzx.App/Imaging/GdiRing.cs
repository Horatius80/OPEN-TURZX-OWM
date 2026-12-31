// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Drawing.Drawing2D;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Gdi = System.Drawing;

namespace OpenTurzx.App.Imaging;

// T858: ring shapes (track, fill, segments, gradient, round caps, border).
internal static class GdiRing
{
    public static Bgra32Image? Draw(OpenRingElement e, double rate)
    {
        int diameter = e.Diameter;
        if (diameter <= 0 || e.Thickness <= 0) return null;

        int width = e.Thickness % 2 == 0 ? e.Thickness + 1 : e.Thickness;
        double total = e.Sweep <= 0 ? 360 : Math.Min(e.Sweep, 360);
        int start = (int)e.StartAngle - 90; // GDI+ angle: 0 = right, clockwise
        int fill = (int)(total * rate + 1e-9);
        double fillStart = e.Reverse ? start + total - fill : start;
        var rect = new Gdi.Rectangle(0, 0, diameter, diameter);
        double radius = diameter / 2.0;

        Gdi.Color trackColour = Colour(e.TrackColor, e.TrackAlpha);
        Gdi.Color fillColour = Colour(e.FillColor, e.FillAlpha);
        Gdi.Color? toColour = e.Gradient is { } gradient ? Colour(gradient.To, e.FillAlpha) : null;

        Gdi.PointF At(double distance, double angle) => new(
            (float)(radius + distance * Math.Cos(angle * Math.PI / 180)),
            (float)(radius + distance * Math.Sin(angle * Math.PI / 180)));

        // Filled circle of the pen size; the centre is truncated to int in canvas coordinates.
        void Cap(Gdi.Graphics g, Gdi.Color colour, double angle)
        {
            int cx = (int)(e.X + radius + radius * Math.Cos(angle * Math.PI / 180)) - e.X;
            int cy = (int)(e.Y + radius + radius * Math.Sin(angle * Math.PI / 180)) - e.Y;
            using var brush = new Gdi.SolidBrush(colour);
            g.FillEllipse(brush, cx - width / 2, cy - width / 2, width, width);
        }

        void Arc(Gdi.Graphics g, Gdi.Color colour, double from, double sweep)
        {
            using var pen = new Gdi.Pen(colour, width);
            g.DrawArc(pen, rect, (float)from, (float)sweep);
        }

        // Legacy 0/0 falls back to 15 deg / 4 deg; custom Arc > 0 or Gap > 0 respects exact values (including Gap == 0).
        double block = 0, gap = 0;
        if (e.Segments is { } seg)
        {
            bool legacyDefault = seg.Arc <= 0 && seg.Gap <= 0;
            block = seg.Arc > 0 ? seg.Arc : 15;
            gap = legacyDefault ? 4 : Math.Max(0, seg.Gap);
        }
        double step = block + gap;

        int pad = width + 2;
        return GdiShapeLayer.Draw(-pad, -pad, diameter + 2 * pad, diameter + 2 * pad, g =>
        {
            if (e.TrackVisible)
            {
                if (e.Segments is null)
                {
                    Arc(g, trackColour, start, total);
                    if (e.RoundCaps)
                    {
                        Cap(g, trackColour, start);
                        Cap(g, trackColour, start + total);
                    }
                }
                else if (gap <= 0)
                {
                    Arc(g, trackColour, start, total);
                }
                else
                {
                    for (double offset = 0; offset < total; offset += step)
                    {
                        double segSweep = Math.Min(block, total - offset);
                        double segStart = e.Reverse ? start + total - offset - segSweep : start + offset;
                        Arc(g, trackColour, segStart, segSweep);
                    }
                }
            }

            if (e.Segments is not null)
            {
                if (gap <= 0 && toColour is null)
                {
                    if (fill > 0) Arc(g, fillColour, fillStart, fill);
                }
                else
                {
                    for (double offset = 0; offset < fill; offset += step)
                    {
                        Gdi.Color colour = toColour is { } to ? Lerp(fillColour, to, offset / fill) : fillColour;
                        double segSweep = Math.Min(block, fill - offset);
                        double segStart = e.Reverse ? start + total - offset - segSweep : start + offset;
                        Arc(g, colour, segStart, segSweep);
                    }
                }
            }
            else if (fill > 0)
            {
                Gdi.PointF first = At(2 * radius, fillStart), second = At(2 * radius, fillStart + fill);
                if (toColour is { } to && first.X != second.X && first.Y != second.Y)
                {
                    using var brush = new LinearGradientBrush(first, second, fillColour, to);
                    using var pen = new Gdi.Pen(brush, width);
                    g.DrawArc(pen, rect, (float)fillStart, fill);
                }
                else
                {
                    Arc(g, fillColour, fillStart, fill);
                }
            }

            if (e.RoundCaps && e.Segments is null)
            {
                Cap(g, fillColour, fillStart);
                Cap(g, toColour ?? fillColour, fillStart + fill);
            }

            if (e.Border)
            {
                using var pen = new Gdi.Pen(fillColour, 1);
                int half = width / 2;
                g.DrawEllipse(pen, -half, -half, diameter + width, diameter + width);
                if (diameter > width) g.DrawEllipse(pen, half, half, diameter - width, diameter - width);
            }
        });
    }

    private static Gdi.Color Colour(string colour, int alpha) =>
        Gdi.Color.FromArgb(unchecked((int)ShapeColour.Of(colour, alpha)));

    private static Gdi.Color Lerp(Gdi.Color from, Gdi.Color to, double t)
    {
        int Channel(int x, int y) => (int)Math.Round(x + (y - x) * t);
        return Gdi.Color.FromArgb(from.A, Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }
}
