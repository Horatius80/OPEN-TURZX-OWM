// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using OpenTurzx.Core.Render;
using Gdi = System.Drawing;

namespace OpenTurzx.App.Imaging;

// Weather icon rasterizer supporting 6 distinct styles (day & night with moon):
// - monoOutline:  clean monochrome outline (4x supersampled)
// - monoFilled:   clean monochrome filled silhouette (4x supersampled)
// - colorOutline: crisp geometric color outline (alias: "modern")
// - colorFilled:  crisp geometric flat color filled
// - classicColor: soft 3D shaded icons (glowing sun, gradient clouds, shaded moon, glossy drops)
// - realistic:    bundled realistic weather PNGs (day + night with moon, Lanczos/Bicubic scaled)
internal static class GdiWeatherIcon
{
    private const float StrokeW = 3.5f;

    private static readonly Gdi.Color SunGold = Gdi.Color.FromArgb(255, 245, 197, 66);
    private static readonly Gdi.Color CloudWhite = Gdi.Color.FromArgb(255, 255, 255, 255);
    private static readonly Gdi.Color CloudBackBlue = Gdi.Color.FromArgb(255, 148, 184, 226);
    private static readonly Gdi.Color RainBlue = Gdi.Color.FromArgb(255, 77, 166, 255);
    private static readonly Gdi.Color SnowBlue = Gdi.Color.FromArgb(255, 147, 197, 253);
    private static readonly Gdi.Color MistBlue = Gdi.Color.FromArgb(255, 96, 165, 250);

    private static readonly ConcurrentDictionary<string, byte[]?> RealisticCache = new(StringComparer.Ordinal);

    public static Bgra32Image? Draw(string iconCode, int size, string iconSet, uint monoArgb)
    {
        if (size <= 0 || string.IsNullOrWhiteSpace(iconCode)) return null;
        int pxSize = Math.Clamp(size, 8, 512);
        string normCode = iconCode.Trim().ToLowerInvariant();
        string normStyle = (iconSet ?? "").Trim().ToLowerInvariant();

        if (normCode.StartsWith("moon:", StringComparison.Ordinal))
            return DrawMoonPhase(normCode.Substring(5), pxSize, normStyle, monoArgb);

        if (normStyle == "realistic" && DrawRealistic(normCode, pxSize) is { } realImg)
            return realImg;

        // 4x supersampling eliminates pixelation and jagged curves at small/medium sizes (16-64px).
        int ss = Math.Clamp(pxSize * 4, 128, 512);

        using var hi = new Gdi.Bitmap(ss, ss, PixelFormat.Format32bppArgb);
        hi.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(hi))
        {
            g.Clear(Gdi.Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.ScaleTransform(ss / 64f, ss / 64f);
            PaintIcon(g, normCode, normStyle, monoArgb);
        }

        using var bitmap = new Gdi.Bitmap(pxSize, pxSize, PixelFormat.Format32bppArgb);
        bitmap.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(bitmap))
        {
            g.Clear(Gdi.Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(hi, new Gdi.Rectangle(0, 0, pxSize, pxSize), 0, 0, ss, ss, Gdi.GraphicsUnit.Pixel, attrs);
        }

        return ToBgra(bitmap);
    }


    private static readonly ConcurrentDictionary<int, byte[]?> MoonRealisticCache = new();

    private static Bgra32Image? DrawMoonPhase(string indexStr, int pxSize, string normStyle, uint monoArgb)
    {
        int spriteIdx = int.TryParse(indexStr, out int parsed) ? Math.Clamp(parsed, 0, 30) : 15;
        if (normStyle == "realistic")
        {
            byte[]? png = MoonRealisticCache.GetOrAdd(spriteIdx, static idx =>
            {
                var asm = typeof(GdiWeatherIcon).Assembly;
                string resName = $"OpenTurzx.App.Assets.Moon.{idx}.png";
                using var stream = asm.GetManifestResourceStream(resName)
                    ?? asm.GetManifestResourceStream($"OpenTurzx.App.Assets.Moon._{idx}.png");
                if (stream is null) return null;
                using var ms2 = new System.IO.MemoryStream();
                stream.CopyTo(ms2);
                return ms2.ToArray();
            });
            if (png is not null)
            {
                using var ms = new System.IO.MemoryStream(png);
                using var src = new Gdi.Bitmap(ms);
                using var dst = new Gdi.Bitmap(pxSize, pxSize, PixelFormat.Format32bppArgb);
                dst.SetResolution(96, 96);
                using (var g = Gdi.Graphics.FromImage(dst))
                {
                    g.Clear(Gdi.Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    using var attrs = new ImageAttributes();
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(src, new Gdi.Rectangle(0, 0, pxSize, pxSize), 0, 0, src.Width, src.Height, Gdi.GraphicsUnit.Pixel, attrs);
                }
                return ToBgra(dst);
            }
        }

        int ss = Math.Clamp(pxSize * 4, 128, 512);
        double phaseFrac = spriteIdx / 30.0;
        if (phaseFrac >= 1.0) phaseFrac = 0.0;
        double cosP = Math.Cos(2.0 * Math.PI * phaseFrac);
        bool waxing = phaseFrac < 0.5;

        Gdi.Color monoCol = Gdi.Color.FromArgb(255,
            (int)((monoArgb >> 16) & 0xFF),
            (int)((monoArgb >> 8) & 0xFF),
            (int)(monoArgb & 0xFF));

        bool isOutline = normStyle is "monooutline" or "coloroutline" or "modern";
        bool isMono = normStyle is "monooutline" or "monofilled";
        bool isClassic = normStyle == "classiccolor";

        Gdi.Color litCol = isMono ? monoCol : (isClassic ? Gdi.Color.FromArgb(255, 255, 232, 152) : Gdi.Color.FromArgb(255, 252, 218, 108));
        Gdi.Color darkCol = isMono
            ? (isOutline ? Gdi.Color.Transparent : Gdi.Color.FromArgb(55, monoCol.R, monoCol.G, monoCol.B))
            : (isOutline ? Gdi.Color.FromArgb(120, 25, 34, 52) : Gdi.Color.FromArgb(255, 42, 52, 76));
        Gdi.Color ringCol = isMono ? monoCol : (isClassic ? Gdi.Color.FromArgb(200, 255, 240, 180) : Gdi.Color.FromArgb(240, 250, 212, 92));

        using var hi = new Gdi.Bitmap(ss, ss, PixelFormat.Format32bppArgb);
        hi.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(hi))
        {
            g.Clear(Gdi.Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            float cx = ss / 2f, cy = ss / 2f, r = ss * 0.42f;
            if (darkCol.A > 0)
            {
                using var db = new Gdi.SolidBrush(darkCol);
                g.FillEllipse(db, cx - r, cy - r, r * 2f, r * 2f);
            }

            Gdi.Color fillCol = isOutline ? Gdi.Color.FromArgb(isMono ? 60 : 75, litCol.R, litCol.G, litCol.B) : litCol;
            using (var penScan = new Gdi.Pen(fillCol, 1.5f))
            {
                int y0 = (int)Math.Ceiling(cy - r);
                int y1 = (int)Math.Floor(cy + r);
                for (int yi = y0; yi <= y1; yi++)
                {
                    double dy = (yi - cy) / r;
                    if (Math.Abs(dy) > 1.0) continue;
                    float dx = (float)(Math.Sqrt(Math.Max(0.0, 1.0 - dy * dy)) * r);
                    float xLeft = cx - dx;
                    float xRight = cx + dx;
                    float tx = cx + (float)(dx * (waxing ? cosP : -cosP));
                    if (waxing)
                    {
                        if (tx < xRight - 0.5f) g.DrawLine(penScan, tx, yi, xRight, yi);
                    }
                    else
                    {
                        if (xLeft < tx - 0.5f) g.DrawLine(penScan, xLeft, yi, tx, yi);
                    }
                }
            }

            if (isClassic)
            {
                using var crBrush = new Gdi.SolidBrush(Gdi.Color.FromArgb(115, 224, 198, 120));
                (double ox, double oy, double cr)[] craters = { (-0.18, -0.22, 0.12), (0.22, 0.10, 0.15), (0.05, -0.35, 0.08), (-0.12, 0.28, 0.10) };
                foreach (var (ox, oy, cr) in craters)
                {
                    double dx = Math.Sqrt(Math.Max(0.0, 1.0 - oy * oy));
                    double tx = waxing ? dx * cosP : -dx * cosP;
                    bool inLit = waxing ? ox >= tx : ox <= tx;
                    if (inLit)
                        g.FillEllipse(crBrush, (float)(cx + (ox - cr) * r), (float)(cy + (oy - cr) * r), (float)(cr * 2 * r), (float)(cr * 2 * r));
                }
            }

            if (isOutline && phaseFrac > 0.03 && phaseFrac < 0.97 && Math.Abs(phaseFrac - 0.5) > 0.03)
            {
                var pts = new System.Collections.Generic.List<Gdi.PointF>();
                int steps = 48;
                for (int i = 0; i <= steps; i++)
                {
                    double dy = -1.0 + 2.0 * i / steps;
                    double dx = Math.Sqrt(Math.Max(0.0, 1.0 - dy * dy));
                    float tx = cx + (float)(dx * r * (waxing ? cosP : -cosP));
                    float ty = cy + (float)(dy * r);
                    pts.Add(new Gdi.PointF(tx, ty));
                }
                using var termPen = new Gdi.Pen(litCol, Math.Max(2f, ss * 0.042f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLines(termPen, pts.ToArray());
            }

            float ringW = isOutline ? Math.Max(2f, ss * 0.055f) : Math.Max(1.5f, ss * 0.032f);
            using var ringPen = new Gdi.Pen(ringCol, ringW);
            g.DrawEllipse(ringPen, cx - r, cy - r, r * 2f, r * 2f);
        }

        using var bitmap = new Gdi.Bitmap(pxSize, pxSize, PixelFormat.Format32bppArgb);
        bitmap.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(bitmap))
        {
            g.Clear(Gdi.Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(hi, new Gdi.Rectangle(0, 0, pxSize, pxSize), 0, 0, ss, ss, Gdi.GraphicsUnit.Pixel, attrs);
        }
        return ToBgra(bitmap);
    }

    private static Bgra32Image ToBgra(Gdi.Bitmap bitmap)
    {
        int w = bitmap.Width, h = bitmap.Height;
        var raw = new int[w * h];
        var data = bitmap.LockBits(new Gdi.Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(data.Scan0, raw, 0, raw.Length); }
        finally { bitmap.UnlockBits(data); }
        var pixels = new uint[raw.Length];
        Buffer.BlockCopy(raw, 0, pixels, 0, raw.Length * 4);
        return new Bgra32Image(w, h, pixels);
    }

    private static Bgra32Image? DrawRealistic(string code, int pxSize)
    {
        var (kind, night) = Normalize(code);
        string num = (kind, night) switch
        {
            ("clear", false) => "01",
            ("clear", true) => "33",
            ("partly", false) => "03",
            ("partly", true) => "35",
            ("cloudy", false) => "07",
            ("cloudy", true) => "38",
            ("overcast", _) => "08",
            ("rain-light", false) => "13",
            ("rain-light", true) => "39",
            ("rain", false) => "12",
            ("rain", true) => "39",
            ("rain-sun", false) => "13",
            ("rain-sun", true) => "39",
            ("rain-heavy", false) => "18",
            ("rain-heavy", true) => "40",
            ("sleet", false) => "29",
            ("sleet", true) => "43",
            ("thunder", false) => "15",
            ("thunder", true) => "41",
            ("snow", false) => "22",
            ("snow", true) => "44",
            ("mist", false) => "11",
            ("mist", true) => "37",
            ("wind", _) => "32",
            _ => "07",
        };
        byte[]? png = RealisticCache.GetOrAdd(num, static n =>
        {
            var asm = typeof(GdiWeatherIcon).Assembly;
            string resName = $"OpenTurzx.App.Assets.WeatherRealistic.{n}.png";
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream is null) return null;
            using var ms = new System.IO.MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        });
        if (png is null) return null;
        using var msIn = new System.IO.MemoryStream(png);
        using var src = new Gdi.Bitmap(msIn);
        using var dst = new Gdi.Bitmap(pxSize, pxSize, PixelFormat.Format32bppArgb);
        dst.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(dst))
        {
            g.Clear(Gdi.Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(src, new Gdi.Rectangle(0, 0, pxSize, pxSize), 0, 0, src.Width, src.Height, Gdi.GraphicsUnit.Pixel, attrs);
        }
        return ToBgra(dst);
    }

    private static Gdi.Color FromArgb(uint argb) => Gdi.Color.FromArgb(
        (int)((argb >> 24) & 0xFF),
        (int)((argb >> 16) & 0xFF),
        (int)((argb >> 8) & 0xFF),
        (int)(argb & 0xFF));

    // Normalises OpenTURZX WeatherMapping ids ("wx-cloudy", "wx-rain-night", ...) and OWM codes ("01d".."50n").
    internal static (string Kind, bool Night) Normalize(string code)
    {
        bool endsNight = code.EndsWith("n", StringComparison.Ordinal) && code.Length == 3 && char.IsDigit(code[0])
            || code.EndsWith("-night", StringComparison.Ordinal);
        return code switch
        {
            "wx-clear" or "01d" => ("clear", false),
            "wx-clear-night" or "01n" => ("clear", true),
            "wx-partly" or "02d" => ("partly", false),
            "wx-partly-night" or "02n" => ("partly", true),
            "wx-cloudy" or "03d" or "wx-unknown" => ("cloudy", false),
            "wx-cloudy-night" or "03n" => ("cloudy", true),
            "wx-overcast" or "04d" => ("overcast", false),
            "wx-overcast-night" or "04n" => ("overcast", true),
            "wx-drizzle" or "wx-rain-light" => ("rain-light", false),
            "wx-drizzle-night" or "wx-rain-light-night" => ("rain-light", true),
            "wx-rain" or "wx-shower" or "09d" => ("rain", false),
            "wx-rain-night" or "wx-shower-night" or "09n" => ("rain", true),
            "10d" => ("rain-sun", false),
            "10n" => ("rain-sun", true),
            "wx-rain-heavy" => ("rain-heavy", false),
            "wx-rain-heavy-night" => ("rain-heavy", true),
            "wx-freezing-rain" or "wx-sleet" => ("sleet", false),
            "wx-freezing-rain-night" or "wx-sleet-night" => ("sleet", true),
            "wx-thunder" or "11d" => ("thunder", false),
            "wx-thunder-night" or "11n" => ("thunder", true),
            "wx-snow-light" or "wx-snow" or "wx-snow-heavy" or "13d" => ("snow", false),
            "wx-snow-light-night" or "wx-snow-night" or "wx-snow-heavy-night" or "13n" => ("snow", true),
            "wx-mist" or "wx-haze" or "wx-dust" or "wx-fog" or "50d" => ("mist", false),
            "wx-mist-night" or "wx-haze-night" or "wx-fog-night" or "50n" => ("mist", true),
            "wx-wind" or "wx-tornado" => ("wind", false),
            _ when code.StartsWith("01", StringComparison.Ordinal) => ("clear", endsNight),
            _ when code.StartsWith("02", StringComparison.Ordinal) => ("partly", endsNight),
            _ when code.StartsWith("03", StringComparison.Ordinal) => ("cloudy", endsNight),
            _ when code.StartsWith("04", StringComparison.Ordinal) => ("overcast", endsNight),
            _ when code.StartsWith("09", StringComparison.Ordinal) => ("rain", endsNight),
            _ when code.StartsWith("10", StringComparison.Ordinal) => ("rain-sun", endsNight),
            _ when code.StartsWith("11", StringComparison.Ordinal) => ("thunder", endsNight),
            _ when code.StartsWith("13", StringComparison.Ordinal) => ("snow", endsNight),
            _ when code.StartsWith("50", StringComparison.Ordinal) => ("mist", endsNight),
            _ => ("cloudy", endsNight),
        };
    }

    private enum StyleMode { MonoOutline, MonoFilled, ColorOutline, ColorFilled, ClassicColor }

    private static bool IsOutline(StyleMode m) => m is StyleMode.MonoOutline or StyleMode.ColorOutline;
    private static bool IsMono(StyleMode m) => m is StyleMode.MonoOutline or StyleMode.MonoFilled;

    private static void PaintIcon(Gdi.Graphics g, string code, string styleName, uint monoArgb)
    {
        var (kind, night) = Normalize(code);
        var mode = styleName switch
        {
            "monooutline" => StyleMode.MonoOutline,
            "monofilled" => StyleMode.MonoFilled,
            "colorfilled" => StyleMode.ColorFilled,
            "classiccolor" => StyleMode.ClassicColor,
            "coloroutline" or "modern" => StyleMode.ColorOutline,
            _ => StyleMode.ColorOutline,
        };
        var mono = FromArgb(monoArgb == 0 ? 0xFFFFFFFFu : monoArgb);

        switch (kind)
        {
            case "clear":
                if (night) DrawMoon(g, 32f, 32f, 17f, mode, mono);
                else DrawSun(g, 32f, 32f, 11f, 16.5f, 22f, mode, mono);
                break;
            case "partly":
                if (night) DrawMoon(g, 43f, 21f, 11.5f, mode, mono);
                else DrawSun(g, 42f, 21f, 8.2f, 12.2f, 16.2f, mode, mono);
                DrawCloud(g, 7f, 23f, 43f, 26f, mode, mono, dark: false, knockout: true);
                break;
            case "cloudy":
                if (night)
                {
                    DrawMoon(g, 44f, 19f, 10.5f, mode, mono);
                    DrawCloud(g, 7f, 22f, 45f, 27f, mode, mono, dark: false, knockout: true);
                }
                else
                {
                    DrawCloud(g, 7f, 18f, 50f, 30f, mode, mono, dark: false, knockout: false);
                }
                break;
            case "overcast":
                DrawCloud(g, 19f, 12f, 38f, 23f, mode, mono, dark: true, knockout: false);
                DrawCloud(g, 6f, 24f, 44f, 27f, mode, mono, dark: false, knockout: true);
                break;
            case "rain-light":
                if (night) DrawMoon(g, 44f, 16f, 9.5f, mode, mono);
                DrawCloud(g, 9f, night ? 15f : 10f, 44f, 26f, mode, mono, dark: false, knockout: night);
                DrawRain(g, 27.5f, night ? 45f : 42f, 2, 12.5f, mode, mono);
                break;
            case "rain":
                if (night) DrawMoon(g, 44f, 16f, 9.5f, mode, mono);
                DrawCloud(g, 9f, night ? 15f : 10f, 44f, 26f, mode, mono, dark: false, knockout: night);
                DrawRain(g, 23f, night ? 45f : 42f, 3, 11f, mode, mono);
                break;
            case "rain-sun":
                if (night) DrawMoon(g, 44f, 17f, 10f, mode, mono);
                else DrawSun(g, 43f, 17f, 7.2f, 10.8f, 14.2f, mode, mono);
                DrawCloud(g, 7f, 16f, 42f, 25f, mode, mono, dark: false, knockout: true);
                DrawRain(g, 20.5f, 46f, 3, 10.5f, mode, mono);
                break;
            case "rain-heavy":
                if (night) DrawMoon(g, 44f, 15f, 9f, mode, mono);
                DrawCloud(g, 9f, night ? 14f : 9f, 44f, 25f, mode, mono, dark: true, knockout: night);
                DrawRain(g, 19.5f, night ? 43f : 40f, 4, 9.5f, mode, mono);
                break;
            case "sleet":
                if (night) DrawMoon(g, 44f, 15f, 9f, mode, mono);
                DrawCloud(g, 9f, night ? 14f : 10f, 44f, 25f, mode, mono, dark: false, knockout: night);
                DrawRain(g, 22.5f, night ? 44f : 42f, 2, 22f, mode, mono);
                DrawSnow(g, 32f, night ? 49f : 47f, 1, 0f, mode, mono);
                break;
            case "thunder":
                if (night) DrawMoon(g, 44f, 15f, 9f, mode, mono);
                DrawCloud(g, 9f, night ? 14f : 9f, 44f, 26f, mode, mono, dark: false, knockout: night);
                DrawRain(g, 20f, night ? 45f : 43f, 1, 0f, mode, mono);
                DrawRain(g, 47.5f, night ? 45f : 43f, 1, 0f, mode, mono);
                DrawBolt(g, 27f, night ? 34f : 31f, mode, mono);
                break;
            case "snow":
                if (night) DrawMoon(g, 44f, 15f, 9.5f, mode, mono);
                DrawCloud(g, 9f, night ? 15f : 10f, 44f, 26f, mode, mono, dark: false, knockout: night);
                DrawSnow(g, 19f, night ? 48f : 46f, 3, 13f, mode, mono);
                break;
            case "mist":
                if (night) DrawMoon(g, 44f, 15f, 9.5f, mode, mono);
                DrawCloud(g, 9f, night ? 15f : 10f, 44f, 25f, mode, mono, dark: false, knockout: night);
                DrawMist(g, 14f, night ? 45f : 42f, 36f, mode, mono);
                break;
            case "wind":
                DrawWind(g, 8f, 17f, 48f, mode, mono);
                break;
            default:
                DrawCloud(g, 7f, 18f, 50f, 30f, mode, mono, dark: false, knockout: false);
                break;
        }
    }

    private static Gdi.Pen MakePen(Gdi.Color c, float w = StrokeW) =>
        new(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

    private static void DrawSun(Gdi.Graphics g, float cx, float cy, float r, float rayIn, float rayOut, StyleMode mode, Gdi.Color mono)
    {
        if (mode == StyleMode.ClassicColor)
        {
            // Glowing golden-orange sun with soft radial halo (reference shaded style).
            float glowR = r * 1.65f;
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - glowR, cy - glowR, glowR * 2f, glowR * 2f);
                using var pgb = new PathGradientBrush(gp)
                {
                    CenterColor = Gdi.Color.FromArgb(140, 255, 196, 36),
                    SurroundColors = new[] { Gdi.Color.FromArgb(0, 255, 167, 38) },
                };
                g.FillPath(pgb, gp);
            }
            float sunR = r * 1.18f;
            using var body = new LinearGradientBrush(
                new Gdi.PointF(cx, cy - sunR), new Gdi.PointF(cx, cy + sunR),
                Gdi.Color.FromArgb(255, 255, 232, 84), Gdi.Color.FromArgb(255, 255, 152, 24));
            g.FillEllipse(body, cx - sunR, cy - sunR, sunR * 2f, sunR * 2f);
            return;
        }

        var color = IsMono(mode) ? mono : SunGold;
        using (var pen = MakePen(color, StrokeW * 0.92f))
        {
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4.0;
                g.DrawLine(pen,
                    cx + (float)Math.Cos(a) * rayIn, cy + (float)Math.Sin(a) * rayIn,
                    cx + (float)Math.Cos(a) * rayOut, cy + (float)Math.Sin(a) * rayOut);
            }
            if (IsOutline(mode))
            {
                g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
                return;
            }
        }
        using var b = new Gdi.SolidBrush(color);
        g.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
    }

    private static GraphicsPath CrescentPath(float cx, float cy, float r)
    {
        var p = new GraphicsPath();
        float dx = r * 0.56f;
        float dy = -r * 0.34f;
        float d = MathF.Sqrt(dx * dx + dy * dy);
        float r2 = r * 0.86f;
        float a = (r * r - r2 * r2 + d * d) / (2f * d);
        float h = MathF.Sqrt(MathF.Max(0.01f, r * r - a * a));
        float ux = dx / d, uy = dy / d;
        float mx = cx + a * ux, my = cy + a * uy;
        float x1 = mx - h * uy, y1 = my + h * ux;
        float x2 = mx + h * uy, y2 = my - h * ux;

        float angOut1 = MathF.Atan2(y1 - cy, x1 - cx) * 180f / MathF.PI;
        float angOut2 = MathF.Atan2(y2 - cy, x2 - cx) * 180f / MathF.PI;
        float sweepOut = angOut2 - angOut1;
        if (sweepOut < 0) sweepOut += 360f;
        if (sweepOut < 180f) sweepOut = 360f - sweepOut;

        float icx = cx + dx, icy = cy + dy;
        float angIn2 = MathF.Atan2(y2 - icy, x2 - icx) * 180f / MathF.PI;
        float angIn1 = MathF.Atan2(y1 - icy, x1 - icx) * 180f / MathF.PI;
        float sweepIn = angIn1 - angIn2;
        while (sweepIn > 0) sweepIn -= 360f;
        if (sweepIn < -180f) sweepIn += 360f;

        p.AddArc(cx - r, cy - r, r * 2f, r * 2f, angOut1, sweepOut);
        p.AddArc(icx - r2, icy - r2, r2 * 2f, r2 * 2f, angIn2, sweepIn);
        p.CloseFigure();
        return p;
    }

    private static void DrawMoon(Gdi.Graphics g, float cx, float cy, float r, StyleMode mode, Gdi.Color mono)
    {
        if (mode == StyleMode.ClassicColor)
        {
            // Shaded silvery-gray moon with subtle craters and soft rim glow (reference shaded style).
            float mr = r * 0.98f;
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - mr * 1.28f, cy - mr * 1.28f, mr * 2.56f, mr * 2.56f);
                using var halo = new PathGradientBrush(gp)
                {
                    CenterColor = Gdi.Color.FromArgb(90, 203, 213, 225),
                    SurroundColors = new[] { Gdi.Color.FromArgb(0, 148, 163, 184) },
                };
                g.FillPath(halo, gp);
            }
            using (var body = new LinearGradientBrush(
                new Gdi.PointF(cx - mr, cy - mr), new Gdi.PointF(cx + mr, cy + mr),
                Gdi.Color.FromArgb(255, 226, 232, 240), Gdi.Color.FromArgb(255, 100, 116, 139)))
            {
                g.FillEllipse(body, cx - mr, cy - mr, mr * 2f, mr * 2f);
            }
            using (var crater = new Gdi.SolidBrush(Gdi.Color.FromArgb(70, 71, 85, 105)))
            {
                g.FillEllipse(crater, cx - mr * 0.45f, cy - mr * 0.35f, mr * 0.46f, mr * 0.42f);
                g.FillEllipse(crater, cx + mr * 0.10f, cy + mr * 0.12f, mr * 0.36f, mr * 0.32f);
                g.FillEllipse(crater, cx - mr * 0.15f, cy + mr * 0.36f, mr * 0.24f, mr * 0.22f);
            }
            using var rim = MakePen(Gdi.Color.FromArgb(140, 241, 245, 249), 1.4f);
            g.DrawEllipse(rim, cx - mr, cy - mr, mr * 2f, mr * 2f);
            return;
        }

        var color = IsMono(mode) ? mono : SunGold;
        using var path = CrescentPath(cx, cy, r);
        if (IsOutline(mode))
        {
            using var pen = MakePen(color, StrokeW * 0.94f);
            g.DrawPath(pen, path);
            return;
        }
        using var b = new Gdi.SolidBrush(color);
        g.FillPath(b, path);
    }

    private static GraphicsPath CloudPath(float x, float y, float w, float h)
    {
        var p = new GraphicsPath();
        float rL = h * 0.34f;
        float rR = h * 0.30f;
        float bottom = y + h;
        float lx = x + rL, ly = bottom - rL;
        float rx = x + w - rR, ry = bottom - rR;

        p.AddArc(x, bottom - 2f * rL, 2f * rL, 2f * rL, 90f, 145f);

        float leftJoinX = lx + rL * MathF.Cos(235f * MathF.PI / 180f);
        float leftJoinY = ly + rL * MathF.Sin(235f * MathF.PI / 180f);
        float peakX = x + w * 0.45f;
        float peakY = y;
        float rightJoinX = rx + rR * MathF.Cos(288f * MathF.PI / 180f);
        float rightJoinY = ry + rR * MathF.Sin(288f * MathF.PI / 180f);

        p.AddBezier(
            leftJoinX, leftJoinY,
            x + w * 0.14f, y + h * 0.04f,
            peakX - w * 0.16f, peakY,
            peakX, peakY);
        p.AddBezier(
            peakX, peakY,
            peakX + w * 0.19f, peakY,
            x + w * 0.72f, y + h * 0.14f,
            rightJoinX, rightJoinY);

        p.AddArc(x + w - 2f * rR, bottom - 2f * rR, 2f * rR, 2f * rR, -70f, 160f);
        p.CloseFigure();
        return p;
    }

    private static void DrawCloud(Gdi.Graphics g, float x, float y, float w, float h, StyleMode mode, Gdi.Color mono, bool dark, bool knockout)
    {
        using var path = CloudPath(x, y, w, h);

        if (mode == StyleMode.ClassicColor)
        {
            // Soft drop shadow + top-to-bottom 3D white/silver gradient (reference shaded style).
            if (knockout)
            {
                using var shadowPath = CloudPath(x - 1.2f, y + 1.8f, w + 1.5f, h + 1.2f);
                using var sb = new Gdi.SolidBrush(Gdi.Color.FromArgb(75, 15, 23, 42));
                g.FillPath(sb, shadowPath);
            }
            var top = dark ? Gdi.Color.FromArgb(255, 226, 232, 240) : Gdi.Color.FromArgb(255, 255, 255, 255);
            var bot = dark ? Gdi.Color.FromArgb(255, 156, 168, 184) : Gdi.Color.FromArgb(255, 198, 208, 222);
            using var grad = new LinearGradientBrush(new Gdi.PointF(x, y), new Gdi.PointF(x, y + h), top, bot);
            g.FillPath(grad, path);
            return;
        }

        if (knockout)
        {
            var prevMode = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            using (var clearBrush = new Gdi.SolidBrush(Gdi.Color.Transparent))
                g.FillPath(clearBrush, path);
            using (var clearPen = MakePen(Gdi.Color.Transparent, IsOutline(mode) ? StrokeW * 1.45f : StrokeW * 1.15f))
                g.DrawPath(clearPen, path);
            g.CompositingMode = prevMode;
        }

        if (IsOutline(mode))
        {
            var c = mode == StyleMode.MonoOutline
                ? mono
                : (dark ? CloudBackBlue : CloudWhite);
            using var pen = MakePen(c);
            g.DrawPath(pen, path);
            return;
        }

        var fill = mode == StyleMode.MonoFilled
            ? mono
            : (dark ? CloudBackBlue : CloudWhite);
        using var b = new Gdi.SolidBrush(fill);
        g.FillPath(b, path);
    }

    private static void DrawRain(Gdi.Graphics g, float startX, float y, int count, float stepX, StyleMode mode, Gdi.Color mono)
    {
        if (mode == StyleMode.ClassicColor)
        {
            // Glossy shaded sky-blue teardrops (reference shaded style).
            for (int i = 0; i < count; i++)
            {
                float dx = startX + i * stepX - 1.5f;
                float dy = y + (i % 2) * 3.0f;
                using var drop = new GraphicsPath();
                drop.AddBezier(dx, dy, dx + 4.0f, dy + 5.0f, dx + 4.0f, dy + 10.5f, dx, dy + 10.5f);
                drop.AddBezier(dx, dy + 10.5f, dx - 4.0f, dy + 10.5f, dx - 4.0f, dy + 5.0f, dx, dy);
                drop.CloseFigure();
                using var grad = new LinearGradientBrush(
                    new Gdi.PointF(dx, dy), new Gdi.PointF(dx, dy + 11f),
                    Gdi.Color.FromArgb(255, 103, 212, 255), Gdi.Color.FromArgb(255, 2, 136, 209));
                g.FillPath(grad, drop);
            }
            return;
        }

        var c = IsMono(mode) ? mono : RainBlue;
        using var pen = MakePen(c, StrokeW * 0.90f);
        for (int i = 0; i < count; i++)
        {
            float dx = startX + i * stepX;
            float dy = y + (i % 2) * 3.0f;
            g.DrawLine(pen, dx, dy, dx - 3.8f, dy + 9.5f);
        }
    }

    private static void DrawBolt(Gdi.Graphics g, float x, float y, StyleMode mode, Gdi.Color mono)
    {
        var pts = new[]
        {
            new Gdi.PointF(x + 4.5f, y),
            new Gdi.PointF(x - 2.5f, y + 11.5f),
            new Gdi.PointF(x + 3.2f, y + 11.5f),
            new Gdi.PointF(x - 1.5f, y + 23f),
            new Gdi.PointF(x + 10.5f, y + 9.5f),
            new Gdi.PointF(x + 4.8f, y + 9.5f),
        };

        if (mode == StyleMode.ClassicColor)
        {
            using var grad = new LinearGradientBrush(
                new Gdi.PointF(x, y), new Gdi.PointF(x, y + 23f),
                Gdi.Color.FromArgb(255, 255, 238, 88), Gdi.Color.FromArgb(255, 255, 160, 0));
            g.FillPolygon(grad, pts);
            return;
        }

        var c = IsMono(mode) ? mono : SunGold;
        var prevMode = g.CompositingMode;
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var clearBrush = new Gdi.SolidBrush(Gdi.Color.Transparent))
            g.FillPolygon(clearBrush, pts);
        using (var clearPen = MakePen(Gdi.Color.Transparent, StrokeW * 1.9f))
            g.DrawPolygon(clearPen, pts);
        g.CompositingMode = prevMode;

        if (IsOutline(mode))
        {
            using var pen = MakePen(c, StrokeW * 0.85f);
            g.DrawPolygon(pen, pts);
            return;
        }
        using var b = new Gdi.SolidBrush(c);
        g.FillPolygon(b, pts);
    }

    private static void DrawSnow(Gdi.Graphics g, float startX, float y, int count, float stepX, StyleMode mode, Gdi.Color mono)
    {
        if (mode == StyleMode.ClassicColor)
        {
            // Crisp snowy 6-point asterisks (reference shaded style).
            using var pen = MakePen(Gdi.Color.FromArgb(255, 224, 242, 254), 2.2f);
            for (int i = 0; i < count; i++)
            {
                float cx = startX + i * stepX;
                float cy = y + (i % 2) * 4.5f;
                float r = 4.2f;
                for (int k = 0; k < 3; k++)
                {
                    double a = k * Math.PI / 3.0;
                    g.DrawLine(pen, cx - (float)Math.Cos(a) * r, cy - (float)Math.Sin(a) * r,
                        cx + (float)Math.Cos(a) * r, cy + (float)Math.Sin(a) * r);
                }
            }
            return;
        }

        var c = IsMono(mode) ? mono : SnowBlue;
        using var pen2 = MakePen(c, StrokeW * 0.72f);
        for (int i = 0; i < count; i++)
        {
            float cx = startX + i * stepX;
            float cy = y + (i % 2) * 5.0f;
            float r = 3.0f;
            if (!IsOutline(mode))
            {
                using var b = new Gdi.SolidBrush(c);
                g.FillEllipse(b, cx - r, cy - r, r * 2f, r * 2f);
            }
            else
            {
                g.DrawEllipse(pen2, cx - r, cy - r, r * 2f, r * 2f);
            }
        }
    }

    private static void DrawMist(Gdi.Graphics g, float x, float y, float w, StyleMode mode, Gdi.Color mono)
    {
        var c = mode == StyleMode.ClassicColor
            ? Gdi.Color.FromArgb(220, 148, 163, 184)
            : (IsMono(mode) ? mono : MistBlue);
        using var pen = MakePen(c, StrokeW * 0.85f);
        g.DrawLine(pen, x, y, x + w, y);
        g.DrawLine(pen, x + 5f, y + 6.5f, x + w - 5f, y + 6.5f);
        g.DrawLine(pen, x + 10f, y + 13f, x + w - 10f, y + 13f);
    }

    private static void DrawWind(Gdi.Graphics g, float x, float y, float w, StyleMode mode, Gdi.Color mono)
    {
        var c = mode == StyleMode.ClassicColor
            ? Gdi.Color.FromArgb(255, 56, 189, 248)
            : (IsMono(mode) ? mono : MistBlue);
        using var pen = MakePen(c, StrokeW * 0.90f);
        g.DrawLine(pen, x, y + 8f, x + w * 0.68f, y + 8f);
        g.DrawArc(pen, x + w * 0.60f, y - 2f, 10f, 10f, -90f, 180f);
        g.DrawLine(pen, x + 4f, y + 18f, x + w * 0.84f, y + 18f);
        g.DrawLine(pen, x + 8f, y + 28f, x + w * 0.62f, y + 28f);
        g.DrawArc(pen, x + w * 0.54f, y + 28f, 9f, 9f, -90f, 180f);
    }
}
