// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Render;

// Pure-managed fallback renderer and shared geometry math for OpenNeedleElement (v0.1.3).
// Angle convention matches OpenRingElement: 0 deg = 12 o'clock (top), increasing clockwise.
public static class NeedleRenderer
{
    public static double AngleFor(OpenNeedleElement e, double rate)
    {
        double r = Math.Clamp(rate, 0.0, 1.0);
        double sweep = Math.Clamp(e.Sweep <= 0 ? 270.0 : e.Sweep, 10.0, 360.0);
        return e.Reverse
            ? e.StartAngle + sweep * (1.0 - r)
            : e.StartAngle + sweep * r;
    }

    public static bool IsFloatingStyle(string? style) => style is
        "floatingChevron" or "floatingDot" or "floatingTriangle" or "floatingRect";

    public static string EffectiveNeedleColor(OpenNeedleElement e, double rate) =>
        e.Thresholds?.ResolveColor(Math.Clamp(rate, 0.0, 1.0)) ?? e.NeedleColor;

    public static string TickColorFor(OpenNeedleElement e, double tickRate)
    {
        if (e.DialUseThresholds && e.Thresholds is { } th)
        {
            if (th.ResolveColor(tickRate) is { } tc) return tc;
        }
        return e.DialTickColor;
    }

    public static Bgra32Image Draw(OpenNeedleElement e, double rate, int canvasW, int canvasH, Bgra32Image? customImage = null)
    {
        Bgra32Image layer = Raster.NewLayer(canvasW, canvasH);
        int diameter = Math.Max(4, e.Diameter);
        double radius = diameter / 2.0;
        double cx = e.X + radius;
        double cy = e.Y + radius;

        // 1. Optional subordinate dial background + border + 10%/5% ticks
        if (e.DialVisible)
        {
            uint dialCol = WithAlpha(Raster.ParseColour(e.DialColor), e.DialAlpha);
            uint borderCol = WithAlpha(Raster.ParseColour(e.DialBorderColor), 255);
            double bw = Math.Clamp(e.DialBorderWidth, 0, 24);
            double rInner = Math.Max(0, radius - bw);

            int x0 = Math.Max(0, (int)Math.Floor(cx - radius));
            int x1 = Math.Min(canvasW - 1, (int)Math.Ceiling(cx + radius));
            int y0 = Math.Max(0, (int)Math.Floor(cy - radius));
            int y1 = Math.Min(canvasH - 1, (int)Math.Ceiling(cy + radius));
            for (int py = y0; py <= y1; py++)
            {
                for (int px = x0; px <= x1; px++)
                {
                    double dx = px + 0.5 - cx, dy = py + 0.5 - cy;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d > radius) continue;
                    if (bw > 0 && d >= rInner)
                        BlendPixel(layer, px, py, borderCol);
                    else if (e.DialAlpha > 0)
                        BlendPixel(layer, px, py, dialCol);
                }
            }

            if (e.DialTickStyle != "none")
            {
                double sweep = Math.Clamp(e.Sweep <= 0 ? 270.0 : e.Sweep, 10.0, 360.0);
                double tickOuter = radius - bw - Math.Max(3, radius * 0.06);
                double majorLen = Math.Clamp(e.DialTickSize, 3, Math.Max(3, (int)(radius * 0.45)));
                for (int i = 0; i <= 20; i++)
                {
                    double frac = i / 20.0;
                    if (sweep >= 359.9 && i == 20) continue; // avoid overlap at 0/360
                    bool major = (i % 2) == 0;
                    double len = major ? majorLen : majorLen * 0.5;
                    double deg = e.Reverse ? e.StartAngle + sweep * (1.0 - frac) : e.StartAngle + sweep * frac;
                    double rad = (deg - 90.0) * Math.PI / 180.0;
                    double ux = Math.Cos(rad), uy = Math.Sin(rad);
                    uint tc = WithAlpha(Raster.ParseColour(TickColorFor(e, frac)), major ? 255 : 190);
                    double r0 = Math.Max(0, tickOuter - len);
                    DrawLine(layer, cx + ux * r0, cy + uy * r0, cx + ux * tickOuter, cy + uy * tickOuter, major ? 2.0 : 1.2, tc);
                }
            }
        }

        // 2. Needle pointer
        double angleDeg = AngleFor(e, rate);
        double angleRad = (angleDeg - 90.0) * Math.PI / 180.0;
        double dxDir = Math.Cos(angleRad), dyDir = Math.Sin(angleRad);
        double lenR = radius * Math.Clamp(e.LengthPct, 20, 100) / 100.0;
        uint needleCol = WithAlpha(Raster.ParseColour(EffectiveNeedleColor(e, rate)), 255);
        uint accentCol = WithAlpha(Raster.ParseColour(e.AccentColor), 255);

        if (IsFloatingStyle(e.NeedleStyle))
        {
            double mx = cx + dxDir * lenR;
            double my = cy + dyDir * lenR;
            double half = Math.Max(2.0, e.Width * 0.5);
            DrawDisk(layer, mx, my, half, needleCol);
        }
        else
        {
            double tail = radius * 0.16;
            DrawLine(layer, cx - dxDir * tail, cy - dyDir * tail, cx + dxDir * lenR, cy + dyDir * lenR, Math.Max(2.0, e.Width * 0.35), needleCol);
            if (e.HubSize > 0)
            {
                double hr = e.HubSize / 2.0;
                DrawDisk(layer, cx, cy, hr, accentCol);
                DrawDisk(layer, cx, cy, Math.Max(1.0, hr * 0.45), needleCol);
            }
        }

        return layer;
    }

    private static uint WithAlpha(uint argb, int alpha) => ((uint)Math.Clamp(alpha, 0, 255) << 24) | (argb & 0x00FFFFFFu);

    private static void DrawLine(Bgra32Image layer, double x0, double y0, double x1, double y1, double thickness, uint col)
    {
        double half = Math.Max(0.75, thickness / 2.0);
        int minX = Math.Max(0, (int)Math.Floor(Math.Min(x0, x1) - half - 1));
        int maxX = Math.Min(layer.Width - 1, (int)Math.Ceiling(Math.Max(x0, x1) + half + 1));
        int minY = Math.Max(0, (int)Math.Floor(Math.Min(y0, y1) - half - 1));
        int maxY = Math.Min(layer.Height - 1, (int)Math.Ceiling(Math.Max(y0, y1) + half + 1));
        double vx = x1 - x0, vy = y1 - y0;
        double len2 = vx * vx + vy * vy;
        if (len2 < 1e-6) return;
        for (int py = minY; py <= maxY; py++)
        {
            for (int px = minX; px <= maxX; px++)
            {
                double t = Math.Clamp(((px + 0.5 - x0) * vx + (py + 0.5 - y0) * vy) / len2, 0.0, 1.0);
                double nx = x0 + t * vx - (px + 0.5);
                double ny = y0 + t * vy - (py + 0.5);
                if (nx * nx + ny * ny <= half * half)
                    BlendPixel(layer, px, py, col);
            }
        }
    }

    private static void DrawDisk(Bgra32Image layer, double cx, double cy, double r, uint col)
    {
        int x0 = Math.Max(0, (int)Math.Floor(cx - r));
        int x1 = Math.Min(layer.Width - 1, (int)Math.Ceiling(cx + r));
        int y0 = Math.Max(0, (int)Math.Floor(cy - r));
        int y1 = Math.Min(layer.Height - 1, (int)Math.Ceiling(cy + r));
        double r2 = r * r;
        for (int py = y0; py <= y1; py++)
            for (int px = x0; px <= x1; px++)
            {
                double dx = px + 0.5 - cx, dy = py + 0.5 - cy;
                if (dx * dx + dy * dy <= r2) BlendPixel(layer, px, py, col);
            }
    }

    private static void BlendPixel(Bgra32Image layer, int x, int y, uint src)
    {
        if ((uint)x >= (uint)layer.Width || (uint)y >= (uint)layer.Height) return;
        uint sa = (src >> 24) & 0xFFu;
        if (sa == 0) return;
        int idx = y * layer.Width + x;
        if (sa == 255) { layer.Pixels[idx] = src; return; }
        uint dst = layer.Pixels[idx];
        uint da = (dst >> 24) & 0xFFu;
        if (da == 0) { layer.Pixels[idx] = src; return; }
        uint inv = 255u - sa;
        uint r = (((src >> 16) & 0xFFu) * sa + ((dst >> 16) & 0xFFu) * inv) / 255u;
        uint g = (((src >> 8) & 0xFFu) * sa + ((dst >> 8) & 0xFFu) * inv) / 255u;
        uint b = ((src & 0xFFu) * sa + (dst & 0xFFu) * inv) / 255u;
        uint a = Math.Min(255u, sa + (da * inv) / 255u);
        layer.Pixels[idx] = (a << 24) | (r << 16) | (g << 8) | b;
    }
}
