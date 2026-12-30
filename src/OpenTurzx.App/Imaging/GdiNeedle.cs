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

// v0.1.3 anti-aliased GDI+ renderer for OpenNeedleElement (12 vector styles + custom PNG + subordinate dial).
internal static class GdiNeedle
{
    public static Bgra32Image? Draw(OpenNeedleElement e, double rate, Bgra32Image? customImage = null)
    {
        int diameter = Math.Max(24, e.Diameter);
        float radius = diameter / 2f;
        int pad = Math.Max(16, (int)Math.Ceiling(e.DialBorderWidth + e.Width * 0.6f + 10));

        return GdiShapeLayer.Draw(-pad, -pad, diameter + 2 * pad, diameter + 2 * pad, g =>
        {
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float cx = radius, cy = radius;

            // 1. Optional subordinate dial (background + border + 10%/5% tick scale)
            if (e.DialVisible)
            {
                DrawDial(g, e, cx, cy, radius);
            }

            // 2. Needle pointer (rotated around center; 0 deg = 12 o'clock, clockwise)
            float angleDeg = (float)NeedleRenderer.AngleFor(e, rate);
            Gdi.Color needleCol = Colour(NeedleRenderer.EffectiveNeedleColor(e, rate), 255);
            Gdi.Color accentCol = Colour(e.AccentColor, 255);
            float len = radius * Math.Clamp(e.LengthPct, 20, 100) / 100f;
            float w = Math.Clamp(e.Width, 2, 120);

            if (e.NeedleStyle == "custom" && customImage is { Width: > 0, Height: > 0 })
            {
                DrawCustomNeedle(g, customImage, cx, cy, radius, len, angleDeg, e.Shadow);
                return;
            }

            // Subtle drop shadow under needle
            if (e.Shadow)
            {
                var stShadow = g.Save();
                g.TranslateTransform(cx + 2.0f, cy + 2.5f);
                g.RotateTransform(angleDeg);
                DrawVectorNeedle(g, e, len, w, Gdi.Color.FromArgb(95, 0, 0, 0), Gdi.Color.FromArgb(70, 0, 0, 0), isShadow: true);
                g.Restore(stShadow);
            }

            var state = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(angleDeg);
            DrawVectorNeedle(g, e, len, w, needleCol, accentCol, isShadow: false);
            g.Restore(state);

            // Center hub cap for non-floating styles
            if (!NeedleRenderer.IsFloatingStyle(e.NeedleStyle) && e.HubSize > 0)
            {
                DrawHub(g, cx, cy, e.HubSize, needleCol, accentCol, e.NeedleStyle);
            }
        });
    }

    private static void DrawDial(Gdi.Graphics g, OpenNeedleElement e, float cx, float cy, float radius)
    {
        float bw = Math.Clamp(e.DialBorderWidth, 0, 24);
        float faceR = Math.Max(4f, radius - bw / 2f);
        var rect = new Gdi.RectangleF(cx - faceR, cy - faceR, faceR * 2f, faceR * 2f);
        Gdi.Color baseCol = Colour(e.DialColor, e.DialAlpha);

        if (e.DialAlpha > 0)
        {
            switch (e.DialBgStyle)
            {
                case "radial":
                {
                    using var path = new GraphicsPath();
                    path.AddEllipse(rect);
                    using var pgb = new PathGradientBrush(path)
                    {
                        CenterPoint = new Gdi.PointF(cx, cy - faceR * 0.12f),
                        CenterColor = Lighten(baseCol, 0.22f),
                        SurroundColors = new[] { Darken(baseCol, 0.28f) },
                    };
                    g.FillEllipse(pgb, rect);
                    break;
                }
                case "neumorphic":
                {
                    // Soft bottom-right drop shadow + upper-left highlight
                    using (var shBrush = new Gdi.SolidBrush(Gdi.Color.FromArgb(Math.Min(110, e.DialAlpha), 0, 0, 0)))
                        g.FillEllipse(shBrush, rect.X + 4, rect.Y + 5, rect.Width, rect.Height);
                    using (var hlBrush = new Gdi.SolidBrush(Gdi.Color.FromArgb(Math.Min(45, e.DialAlpha), 255, 255, 255)))
                        g.FillEllipse(hlBrush, rect.X - 2.5f, rect.Y - 2.5f, rect.Width, rect.Height);
                    using var lgb = new LinearGradientBrush(
                        new Gdi.PointF(rect.Left, rect.Top),
                        new Gdi.PointF(rect.Right, rect.Bottom),
                        Lighten(baseCol, 0.10f),
                        Darken(baseCol, 0.14f));
                    g.FillEllipse(lgb, rect);
                    break;
                }
                case "rings":
                {
                    using (var fill = new Gdi.SolidBrush(baseCol))
                        g.FillEllipse(fill, rect);
                    Gdi.Color ringCol = Gdi.Color.FromArgb(Math.Min(75, Math.Max(30, e.DialAlpha / 3)), Lighten(baseCol, 0.45f));
                    using var pen = new Gdi.Pen(ringCol, 1f);
                    float r1 = faceR * 0.68f, r2 = faceR * 0.42f;
                    g.DrawEllipse(pen, cx - r1, cy - r1, r1 * 2f, r1 * 2f);
                    g.DrawEllipse(pen, cx - r2, cy - r2, r2 * 2f, r2 * 2f);
                    break;
                }
                default: // "flat"
                {
                    using var fill = new Gdi.SolidBrush(baseCol);
                    g.FillEllipse(fill, rect);
                    break;
                }
            }
        }

        if (bw > 0)
        {
            using var pen = new Gdi.Pen(Colour(e.DialBorderColor, 255), bw);
            g.DrawEllipse(pen, rect);
        }

        // Fixed 10% major (11 ticks) + 5% minor (10 ticks at exact 50% size of major)
        if (e.DialTickStyle != "none")
        {
            DrawTicks(g, e, cx, cy, radius - bw);
        }
    }

    private static void DrawTicks(Gdi.Graphics g, OpenNeedleElement e, float cx, float cy, float innerRadius)
    {
        double sweep = Math.Clamp(e.Sweep <= 0 ? 270.0 : e.Sweep, 10.0, 360.0);
        float outer = Math.Max(8f, innerRadius - Math.Max(4f, innerRadius * 0.06f));
        float majorSize = Math.Clamp(e.DialTickSize, 3, Math.Max(4, (int)(innerRadius * 0.42f)));

        for (int i = 0; i <= 20; i++)
        {
            if (sweep >= 359.9 && i == 20) continue; // avoid duplicating 0/360 tick
            double frac = i / 20.0;
            bool major = (i % 2) == 0;
            float sz = major ? majorSize : majorSize * 0.5f;
            float deg = (float)(e.Reverse ? e.StartAngle + sweep * (1.0 - frac) : e.StartAngle + sweep * frac);
            Gdi.Color col = Colour(NeedleRenderer.TickColorFor(e, frac), major ? 245 : 180);

            var st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(deg);
            // Local coordinates: 12 o'clock is -Y, outer rim is y = -outer
            switch (e.DialTickStyle)
            {
                case "dots":
                {
                    float d = Math.Max(2f, sz * 0.62f);
                    float yMid = -(outer - majorSize * 0.35f);
                    using var b = new Gdi.SolidBrush(col);
                    g.FillEllipse(b, -d / 2f, yMid - d / 2f, d, d);
                    break;
                }
                case "wedges":
                {
                    float halfW = Math.Max(1.2f, sz * 0.30f);
                    var pts = new[]
                    {
                        new Gdi.PointF(-halfW, -outer),
                        new Gdi.PointF(halfW, -outer),
                        new Gdi.PointF(0f, -(outer - sz)),
                    };
                    using var b = new Gdi.SolidBrush(col);
                    g.FillPolygon(b, pts);
                    break;
                }
                case "blocks":
                {
                    float bw = Math.Max(2f, major ? majorSize * 0.38f : majorSize * 0.19f);
                    using var b = new Gdi.SolidBrush(col);
                    g.FillRectangle(b, -bw / 2f, -outer, bw, sz);
                    break;
                }
                default: // "lines"
                {
                    float pw = Math.Max(1.2f, major ? Math.Clamp(majorSize * 0.22f, 1.8f, 4.2f) : Math.Clamp(majorSize * 0.11f, 1.0f, 2.2f));
                    using var p = new Gdi.Pen(col, pw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawLine(p, 0f, -outer, 0f, -(outer - sz));
                    break;
                }
            }
            g.Restore(st);
        }
    }

    private static void DrawVectorNeedle(Gdi.Graphics g, OpenNeedleElement e, float len, float w, Gdi.Color col, Gdi.Color accent, bool isShadow)
    {
        // Local coords: pivot at (0,0), needle points UP (-Y) to (0, -len)
        float hw = w * 0.5f;
        switch (e.NeedleStyle)
        {
            case "sportNeedle":
            {
                float tail = len * 0.26f;
                var pts = new[]
                {
                    new Gdi.PointF(0, -len),
                    new Gdi.PointF(hw * 0.72f, tail),
                    new Gdi.PointF(-hw * 0.72f, tail),
                };
                using var b = new Gdi.SolidBrush(col);
                g.FillPolygon(b, pts);
                if (!isShadow)
                {
                    using var p = new Gdi.Pen(Gdi.Color.FromArgb(160, accent), Math.Max(1f, w * 0.12f));
                    g.DrawLine(p, 0, -len * 0.85f, 0, tail * 0.7f);
                }
                break;
            }
            case "modernSlim":
            {
                float lw = Math.Max(2f, w * 0.34f);
                using var p = new Gdi.Pen(col, lw) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(p, 0, len * 0.12f, 0, -len);
                if (!isShadow)
                {
                    float tipR = lw * 0.75f;
                    using var b = new Gdi.SolidBrush(accent);
                    g.FillEllipse(b, -tipR, -len - tipR * 0.3f, tipR * 2f, tipR * 2f);
                }
                break;
            }
            case "technicalInstrument":
            {
                float tail = len * 0.28f;
                float shaft = Math.Max(1.6f, w * 0.20f);
                using var b = new Gdi.SolidBrush(col);
                g.FillRectangle(b, -shaft / 2f, -len * 0.82f, shaft, len * 0.82f + tail);
                // Pointer head
                var head = new[]
                {
                    new Gdi.PointF(0, -len),
                    new Gdi.PointF(hw * 0.65f, -len * 0.74f),
                    new Gdi.PointF(-hw * 0.65f, -len * 0.74f),
                };
                g.FillPolygon(b, head);
                // Counterweight ring at tail
                float cw = Math.Max(3f, hw * 0.85f);
                using var p = new Gdi.Pen(isShadow ? col : accent, Math.Max(1.5f, shaft * 0.8f));
                g.DrawEllipse(p, -cw / 2f, tail - cw * 0.3f, cw, cw);
                break;
            }
            case "cyberBlade":
            {
                float tail = len * 0.20f;
                var blade = new[]
                {
                    new Gdi.PointF(0, -len),
                    new Gdi.PointF(hw * 0.85f, -len * 0.28f),
                    new Gdi.PointF(hw * 0.45f, tail),
                    new Gdi.PointF(0, tail * 0.65f),
                    new Gdi.PointF(-hw * 0.45f, tail),
                    new Gdi.PointF(-hw * 0.85f, -len * 0.28f),
                };
                using var b = new Gdi.SolidBrush(col);
                g.FillPolygon(b, blade);
                if (!isShadow)
                {
                    using var core = new Gdi.Pen(accent, Math.Max(1.2f, w * 0.14f));
                    g.DrawLine(core, 0, -len * 0.88f, 0, -len * 0.15f);
                }
                break;
            }
            case "fantasyAstrolabe":
            {
                float tail = len * 0.28f;
                using var p = new Gdi.Pen(col, Math.Max(1.6f, w * 0.18f));
                g.DrawLine(p, 0, tail, 0, -len);
                // Ornate diamond + inner ring
                float dY = -len * 0.56f;
                float dW = hw * 0.95f, dH = len * 0.18f;
                var diamond = new[]
                {
                    new Gdi.PointF(0, dY - dH),
                    new Gdi.PointF(dW, dY),
                    new Gdi.PointF(0, dY + dH),
                    new Gdi.PointF(-dW, dY),
                };
                using var b = new Gdi.SolidBrush(col);
                g.FillPolygon(b, diamond);
                if (!isShadow)
                {
                    float ir = dW * 0.45f;
                    using var ab = new Gdi.SolidBrush(accent);
                    g.FillEllipse(ab, -ir, dY - ir, ir * 2f, ir * 2f);
                }
                // Tail crescent
                float tr = Math.Max(3f, hw * 0.7f);
                g.DrawEllipse(p, -tr, tail - tr, tr * 2f, tr * 2f);
                break;
            }
            case "fantasySword":
            {
                float tail = len * 0.26f;
                // Blade
                var blade = new[]
                {
                    new Gdi.PointF(0, -len),
                    new Gdi.PointF(hw * 0.46f, -len * 0.82f),
                    new Gdi.PointF(hw * 0.36f, -len * 0.08f),
                    new Gdi.PointF(-hw * 0.36f, -len * 0.08f),
                    new Gdi.PointF(-hw * 0.46f, -len * 0.82f),
                };
                using var b = new Gdi.SolidBrush(col);
                g.FillPolygon(b, blade);
                // Crossguard
                float cg = hw * 1.45f;
                float cgY = -len * 0.08f;
                using var ab = new Gdi.SolidBrush(isShadow ? col : accent);
                g.FillRectangle(ab, -cg, cgY, cg * 2f, Math.Max(2.5f, w * 0.26f));
                // Grip + pommel
                g.FillRectangle(ab, -hw * 0.22f, cgY, hw * 0.44f, tail + len * 0.08f);
                float pr = Math.Max(2.5f, hw * 0.48f);
                g.FillEllipse(ab, -pr, tail - pr * 0.5f, pr * 2f, pr * 2f);
                break;
            }
            case "fantasyCrescent":
            {
                float tail = len * 0.22f;
                using var b = new Gdi.SolidBrush(col);
                // Slender spire
                var spire = new[]
                {
                    new Gdi.PointF(0, -len),
                    new Gdi.PointF(hw * 0.42f, -len * 0.16f),
                    new Gdi.PointF(0, tail),
                    new Gdi.PointF(-hw * 0.42f, -len * 0.16f),
                };
                g.FillPolygon(b, spire);
                // Crescent moon near tip
                float cr = Math.Max(4f, hw * 0.95f);
                float cyPos = -len * 0.66f;
                using var pen = new Gdi.Pen(isShadow ? col : accent, Math.Max(2f, w * 0.20f));
                g.DrawArc(pen, -cr, cyPos - cr, cr * 2f, cr * 2f, 200f, 140f);
                break;
            }
            case "floatingChevron":
            {
                float y = -len;
                float s = Math.Max(5f, w);
                var pts = new[]
                {
                    new Gdi.PointF(0, y - s * 0.55f),
                    new Gdi.PointF(s * 0.62f, y + s * 0.45f),
                    new Gdi.PointF(0, y + s * 0.10f),
                    new Gdi.PointF(-s * 0.62f, y + s * 0.45f),
                };
                using var b = new Gdi.SolidBrush(col);
                g.FillPolygon(b, pts);
                if (!isShadow)
                {
                    using var p = new Gdi.Pen(accent, 1.1f);
                    g.DrawPolygon(p, pts);
                }
                break;
            }
            case "floatingDot":
            {
                float y = -len;
                float r = Math.Max(3f, w * 0.5f);
                using var b = new Gdi.SolidBrush(col);
                g.FillEllipse(b, -r, y - r, r * 2f, r * 2f);
                if (!isShadow)
                {
                    using var p = new Gdi.Pen(accent, Math.Max(1.2f, r * 0.25f));
                    g.DrawEllipse(p, -r, y - r, r * 2f, r * 2f);
                }
                break;
            }
            case "floatingTriangle":
            {
                float y = -len;
                float s = Math.Max(5f, w);
                var pts = new[]
                {
                    new Gdi.PointF(0, y - s * 0.58f),
                    new Gdi.PointF(s * 0.55f, y + s * 0.45f),
                    new Gdi.PointF(-s * 0.55f, y + s * 0.45f),
                };
                using var b = new Gdi.SolidBrush(col);
                g.FillPolygon(b, pts);
                if (!isShadow)
                {
                    using var p = new Gdi.Pen(accent, 1.1f);
                    g.DrawPolygon(p, pts);
                }
                break;
            }
            case "floatingRect":
            {
                float y = -len;
                float baseSz = Math.Max(4f, w);
                float aspect = (float)Math.Clamp(e.RectAspect, 0.2, 5.0);
                // aspect = tangentialWidth / radialHeight (1.0 = square, <1 = radial tick, >1 = tangential slider)
                float rw = baseSz * (float)Math.Sqrt(aspect);
                float rh = baseSz / (float)Math.Sqrt(aspect);
                using var b = new Gdi.SolidBrush(col);
                g.FillRectangle(b, -rw / 2f, y - rh / 2f, rw, rh);
                if (!isShadow)
                {
                    using var p = new Gdi.Pen(accent, 1.1f);
                    g.DrawRectangle(p, -rw / 2f, y - rh / 2f, rw, rh);
                }
                break;
            }
            default: // "classicAuto"
            {
                float tail = len * 0.22f;
                var pts = new[]
                {
                    new Gdi.PointF(0, -len),
                    new Gdi.PointF(hw * 0.52f, -len * 0.12f),
                    new Gdi.PointF(hw * 0.78f, tail),
                    new Gdi.PointF(-hw * 0.78f, tail),
                    new Gdi.PointF(-hw * 0.52f, -len * 0.12f),
                };
                using var b = new Gdi.SolidBrush(col);
                g.FillPolygon(b, pts);
                break;
            }
        }
    }

    private static void DrawHub(Gdi.Graphics g, float cx, float cy, int hubSize, Gdi.Color needleCol, Gdi.Color accentCol, string style)
    {
        float hr = hubSize / 2f;
        using var outer = new Gdi.SolidBrush(accentCol);
        g.FillEllipse(outer, cx - hr, cy - hr, hr * 2f, hr * 2f);
        float innerR = hr * 0.52f;
        using var inner = new Gdi.SolidBrush(style is "classicAuto" or "sportNeedle" ? Gdi.Color.FromArgb(255, 28, 33, 42) : needleCol);
        g.FillEllipse(inner, cx - innerR, cy - innerR, innerR * 2f, innerR * 2f);
    }

    private static void DrawCustomNeedle(Gdi.Graphics g, Bgra32Image img, float cx, float cy, float radius, float len, float angleDeg, bool shadow)
    {
        using var bmp = new Gdi.Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
        var bd = bmp.LockBits(new Gdi.Rectangle(0, 0, img.Width, img.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var buf = new int[img.Pixels.Length];
            for (int i = 0; i < buf.Length; i++) buf[i] = unchecked((int)img.Pixels[i]);
            Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
        }
        finally { bmp.UnlockBits(bd); }

        float scale = Math.Min((len * 2f) / Math.Max(1, img.Height), (radius * 2f) / Math.Max(1, img.Width));
        float dw = img.Width * scale, dh = img.Height * scale;
        var st = g.Save();
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angleDeg);
        g.DrawImage(bmp, -dw / 2f, -dh / 2f, dw, dh);
        g.Restore(st);
    }

    private static Gdi.Color Colour(string colour, int alpha) =>
        Gdi.Color.FromArgb(unchecked((int)ShapeColour.Of(colour, alpha)));

    private static Gdi.Color Lighten(Gdi.Color c, float amount) =>
        Gdi.Color.FromArgb(c.A,
            Math.Min(255, (int)(c.R + (255 - c.R) * amount)),
            Math.Min(255, (int)(c.G + (255 - c.G) * amount)),
            Math.Min(255, (int)(c.B + (255 - c.B) * amount)));

    private static Gdi.Color Darken(Gdi.Color c, float amount) =>
        Gdi.Color.FromArgb(c.A,
            Math.Max(0, (int)(c.R * (1f - amount))),
            Math.Max(0, (int)(c.G * (1f - amount))),
            Math.Max(0, (int)(c.B * (1f - amount))));
}
