// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Render;

// S03 sec 3.6 bar geometry. Draws into a canvas-sized layer (track may extend beyond the box by borderWidth).
internal static class BarRenderer
{
    public static double Rate(OpenBinding b, double? value)
    {
        if (value is null) return 0;
        double span = b.Max - b.Min;
        double r = span == 0 ? 0 : (value.Value - b.Min) / span;
        r = Math.Clamp(r, 0, 1);
        return b.Invert ? 1 - r : r;
    }

    public static Bgra32Image Draw(OpenBarElement e, double rate, int canvasW, int canvasH)
    {
        Bgra32Image layer = Raster.NewLayer(canvasW, canvasH);
        int L = e.Length, T = e.Thickness;
        bool horiz = e.Direction is "ltr" or "rtl";
        bool reverse = e.Direction is "rtl" or "btt";
        int boxW = horiz ? L : T, boxH = horiz ? T : L;
        int bw = Math.Max(0, e.BorderWidth);

        int F = (int)Math.Floor(L * rate + 1e-9);
        if (e.CornerRadius > 0 && rate > 0 && rate < 0.08) F = (int)Math.Floor(L * 0.08 + 1e-9);
        F = Math.Clamp(F, 0, L);

        uint trackC = WithAlpha(Raster.ParseColour(e.TrackColor), e.TrackAlpha);
        uint fillC = WithAlpha(Raster.ParseColour(e.FillColor), e.FillAlpha);
        uint gradTo = e.Gradient is null ? fillC : WithAlpha(Raster.ParseColour(e.Gradient.To), e.FillAlpha);
        bool legacyDefault = e.Segments is { Length: <= 0, Gap: <= 0 };
        int segLen = e.Segments is null ? 0 : (e.Segments.Length > 0 ? e.Segments.Length : 10);
        int segGap = e.Segments is null ? 0 : (legacyDefault ? 2 : Math.Max(0, e.Segments.Gap));

        // Axis coordinate a (0..L-1) measured from the fill start end.
        bool InBlock(int a) => segLen <= 0 || (a >= 0 && a < L && a % (segLen + segGap) < segLen);

        for (int py = e.Y - bw; py < e.Y + boxH + bw; py++)
        {
            if (py < 0 || py >= canvasH) continue;
            for (int px = e.X - bw; px < e.X + boxW + bw; px++)
            {
                if (px < 0 || px >= canvasW) continue;
                int lx = px - e.X, ly = py - e.Y; // box-local, may be -bw..
                int along = horiz ? lx : ly;
                int across = horiz ? ly : lx;
                int a = reverse ? L - 1 - along : along;
                if (segLen > 0 && !InBlock(a)) continue;

                if (e.TrackVisible && InRound(lx + bw, ly + bw, boxW + 2 * bw, boxH + 2 * bw, e.CornerRadius, e.TrackFilled, 1))
                {
                    layer.Pixels[py * canvasW + px] = trackC;
                }

                if (F > 0 && a >= 0 && a < F && across >= 0 && across < T)
                {
                    int fx = horiz ? a : across, fy = horiz ? across : a; // fill-local, grows from a=0
                    int fw = horiz ? F : T, fh = horiz ? T : F;
                    int fr = Math.Min(e.CornerRadius, Math.Min(F / 2, T / 2));
                    // Fill-local rounding is symmetric, so orientation by (fx, fy) is exact.
                    if (InRound(fx, fy, fw, fh, fr, true, 0))
                    {
                        layer.Pixels[py * canvasW + px] = e.Gradient is null ? fillC : Lerp(fillC, gradTo, F > 1 ? a / (double)(F - 1) : 0);
                    }
                }
            }
        }
        if (e.KnobSize > 0) DrawKnob(layer, e, F, canvasW, canvasH, fillC, trackC, horiz, reverse, boxW, boxH);
        return layer;
    }

    // S03 sec 3.6 knob: dot of diameter KnobSize centred on the fill head across the bar, filled with the fill colour, 1 px outline in the track colour.
    private static void DrawKnob(Bgra32Image layer, OpenBarElement e, int F, int canvasW, int canvasH, uint fillC, uint trackC, bool horiz, bool reverse, int boxW, int boxH)
    {
        int d = e.KnobSize;
        int head = reverse ? (horiz ? e.X + e.Length - F : e.Y + e.Length - F) : (horiz ? e.X + F : e.Y + F);
        double cx = horiz ? head : e.X + boxW / 2.0, cy = horiz ? e.Y + boxH / 2.0 : head;
        double r = d / 2.0;
        for (int py = (int)Math.Floor(cy - r); py < (int)Math.Ceiling(cy + r); py++)
        {
            if (py < 0 || py >= canvasH) continue;
            for (int px = (int)Math.Floor(cx - r); px < (int)Math.Ceiling(cx + r); px++)
            {
                if (px < 0 || px >= canvasW) continue;
                double dx = px + 0.5 - cx, dy = py + 0.5 - cy, q = dx * dx + dy * dy;
                if (q > r * r) continue;
                double ri = r - 1;
                layer.Pixels[py * canvasW + px] = ri > 0 && q <= ri * ri ? fillC : trackC;
            }
        }
    }

    // Inside rounded rect (0,0,w,h) radius r; unfilled => only a 1 px outline ring.
    private static bool InRound(int x, int y, int w, int h, int r, bool filled, int unused)
    {
        if (x < 0 || y < 0 || x >= w || y >= h) return false;
        if (!Inside(x, y, w, h, r)) return false;
        if (filled) return true;
        return x == 0 || y == 0 || x == w - 1 || y == h - 1
            || !Inside(x - 1, y, w, h, r) || !Inside(x + 1, y, w, h, r)
            || !Inside(x, y - 1, w, h, r) || !Inside(x, y + 1, w, h, r);
    }

    private static bool Inside(int x, int y, int w, int h, int r)
    {
        if (x < 0 || y < 0 || x >= w || y >= h) return false;
        r = Math.Min(r, Math.Min(w, h) / 2);
        if (r <= 0) return true;
        double cx = x + 0.5, cy = y + 0.5;
        double dx = cx < r ? r - cx : (cx > w - r ? cx - (w - r) : 0);
        double dy = cy < r ? r - cy : (cy > h - r ? cy - (h - r) : 0);
        return dx * dx + dy * dy <= (double)r * r;
    }

    private static uint WithAlpha(uint argb, int alpha) => ((uint)Math.Clamp(alpha, 0, 255) << 24) | (argb & 0x00FFFFFFu);

    private static uint Lerp(uint a, uint b, double t)
    {
        uint Ch(int s) => (uint)Math.Round(((a >> s) & 0xFF) * (1 - t) + ((b >> s) & 0xFF) * t);
        return (Ch(24) << 24) | (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
    }
}
