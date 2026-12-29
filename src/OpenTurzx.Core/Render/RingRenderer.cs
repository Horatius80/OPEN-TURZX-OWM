// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Render;

// S03 sec 3.5 ring geometry. Draws into a canvas-sized layer (stroke may extend beyond the box).
internal static class RingRenderer
{
    public static Bgra32Image Draw(OpenRingElement e, double rate, int canvasW, int canvasH)
    {
        Bgra32Image layer = Raster.NewLayer(canvasW, canvasH);
        double sweep = e.Sweep <= 0 ? 360 : Math.Min(e.Sweep, 360);
        double fillSweep = Math.Truncate(sweep * rate);
        int thick = e.Thickness % 2 == 0 ? e.Thickness + 1 : e.Thickness;
        double radius = e.Diameter / 2.0;
        double rIn = radius - thick / 2.0, rOut = radius + thick / 2.0;
        double cx = e.X + radius, cy = e.Y + radius;

        double arc = 0, period = 0;
        if (e.Segments is not null)
        {
            arc = e.Segments.Arc > 0 ? e.Segments.Arc : 15;
            double gap = e.Segments.Arc > 0 || e.Segments.Gap > 0 ? e.Segments.Gap : 4;
            period = arc + gap;
        }

        uint trackC = WithAlpha(Raster.ParseColour(e.TrackColor), e.TrackAlpha);
        uint fillC = WithAlpha(Raster.ParseColour(e.FillColor), e.FillAlpha);
        uint gradTo = e.Gradient is null ? fillC : WithAlpha(Raster.ParseColour(e.Gradient.To), e.FillAlpha);

        int x0 = Math.Max(0, (int)Math.Floor(cx - rOut)), x1 = Math.Min(canvasW - 1, (int)Math.Ceiling(cx + rOut));
        int y0 = Math.Max(0, (int)Math.Floor(cy - rOut)), y1 = Math.Min(canvasH - 1, (int)Math.Ceiling(cy + rOut));
        for (int py = y0; py <= y1; py++)
        {
            for (int px = x0; px <= x1; px++)
            {
                double dx = px + 0.5 - cx, dy = py + 0.5 - cy;
                double r = Math.Sqrt(dx * dx + dy * dy);
                if (r < rIn || r > rOut) continue;
                double a = Math.Atan2(dx, -dy) * 180.0 / Math.PI;
                double rel = (((a - e.StartAngle) % 360.0) + 360.0) % 360.0;
                if (rel >= sweep) continue;
                if (period > 0 && rel % period >= arc) continue;

                bool inFill = fillSweep > 0 && (e.Reverse ? rel >= sweep - fillSweep : rel < fillSweep);
                if (inFill)
                {
                    double t = e.Reverse ? (rel - (sweep - fillSweep)) / fillSweep : rel / fillSweep;
                    layer.Pixels[py * canvasW + px] = e.Gradient is null ? fillC : Lerp(fillC, gradTo, t);
                }
                else if (e.TrackVisible)
                {
                    layer.Pixels[py * canvasW + px] = trackC;
                }
            }
        }
        return layer;
    }

    private static uint WithAlpha(uint argb, int alpha) => ((uint)Math.Clamp(alpha, 0, 255) << 24) | (argb & 0x00FFFFFFu);

    private static uint Lerp(uint a, uint b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        uint Ch(int s) => (uint)Math.Round(((a >> s) & 0xFF) * (1 - t) + ((b >> s) & 0xFF) * t);
        return (Ch(24) << 24) | (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
    }
}
