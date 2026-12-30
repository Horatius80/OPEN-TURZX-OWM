// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("OpenTurzx.Core.Tests")]

namespace OpenTurzx.Core.Render;

// S03 sec 3.7 chart geometry. Pure function, no drawing.
// box = (x, y, width, height) in canvas pixels. Output: polyline vertices, oldest sample first.
internal static class ChartGeometry
{
    public static (int X, int Y)[] Vertices(
        (int X, int Y, int Width, int Height) box,
        int columnWidth,
        double scale,
        IReadOnlyList<double> samples,
        string newestSide)
    {
        int n = samples.Count;
        var v = new (int X, int Y)[n];
        bool right = newestSide == "right";
        for (int j = 0; j < n; j++)
        {
            int dx = columnWidth * (n - 1 - j);
            int x = right ? box.X + box.Width - dx : box.X + dx;
            double y = box.Y + box.Height - samples[j] * scale;
            v[j] = (x, (int)Math.Round(Math.Clamp(y, box.Y, box.Y + box.Height), MidpointRounding.AwayFromZero));
        }
        return v;
    }
}

// S03 sec 3.7 chart drawing into a canvas-sized layer, clipped to the box.
internal static class ChartRenderer
{
    public static Bgra32Image Draw(OpenChartElement e, IReadOnlyList<double> history, int canvasW, int canvasH)
    {
        Bgra32Image layer = Raster.NewLayer(canvasW, canvasH);
        var box = (X: e.X, Y: e.Y, Width: e.Width, Height: e.Height);
        int x0 = Math.Max(0, box.X), y0 = Math.Max(0, box.Y);
        int x1 = Math.Min(canvasW, box.X + box.Width), y1 = Math.Min(canvasH, box.Y + box.Height);

        (List<double> samples, double scale) = Series(e, history);

        if (samples.Count >= 2)
        {
            (int X, int Y)[] v = ChartGeometry.Vertices(box, e.ColumnWidth, scale, samples, e.NewestSide);
            uint fillC = Raster.ParseColour(e.FillColor);
            if ((fillC >> 24) != 0) Fill(layer, v, fillC, box.Y + box.Height, x0, y0, x1, y1);
            uint lineC = Raster.ParseColour(e.LineColor);
            if (e.LineWidth > 0 && (lineC >> 24) != 0) Line(layer, v, lineC, e.LineWidth, x0, y0, x1, y1);
        }

        int bw = Math.Min(Math.Max(0, e.BorderWidth), Math.Min(box.Width, box.Height));
        uint borderC = Raster.ParseColour(e.BorderColor);
        if (bw > 0 && (borderC >> 24) != 0)
        {
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    if (x - box.X < bw || box.X + box.Width - 1 - x < bw || y - box.Y < bw || box.Y + box.Height - 1 - y < bw)
                    {
                        Over(layer, x, y, borderC, 1.0);
                    }
                }
            }
        }
        return layer;
    }

    // Drawn samples (oldest first) and pixels per value unit; shared with the IShapeRasterizer path.
    internal static (List<double> Samples, double Scale) Series(OpenChartElement e, IReadOnlyList<double> history)
    {
        // Always span at least the full chart Width (ceil(Width / ColumnWidth) steps) when History > 0, capped at 512.
        int minSteps = e.Width > 0 && e.ColumnWidth > 0
            ? Math.Min(512, (int)Math.Ceiling((double)e.Width / e.ColumnWidth))
            : 0;
        int steps = e.Binding is null ? history.Count : (e.Binding.History > 0 ? Math.Max(e.Binding.History, minSteps) : 0);
        int count = e.Binding is null ? history.Count : steps + 1;
        var samples = new List<double>();
        for (int i = Math.Max(0, history.Count - count); i < history.Count; i++) samples.Add(history[i]);
        double scale = e.Scale ?? (e.Binding is { Max: > 0 } b ? e.Height / b.Max : 1.0);
        return (samples, scale);
    }

    // Polygon between the polyline and the baseline; per-column vertical coverage.
    private static void Fill(Bgra32Image img, (int X, int Y)[] v, uint c, int baseline, int x0, int y0, int x1, int y1)
    {
        for (int x = x0; x < x1; x++)
        {
            double cx = x + 0.5;
            double? ly = LineY(v, cx);
            if (ly is null) continue;
            for (int y = y0; y < y1; y++)
            {
                double cov = Math.Clamp(Math.Min(y + 1, baseline) - Math.Max(y, ly.Value), 0, 1);
                if (cov > 0) Over(img, x, y, c, cov);
            }
        }
    }

    private static double? LineY((int X, int Y)[] v, double cx)
    {
        for (int i = 0; i + 1 < v.Length; i++)
        {
            double ax = v[i].X, bx = v[i + 1].X;
            double lo = Math.Min(ax, bx), hi = Math.Max(ax, bx);
            if (cx < lo || cx > hi || lo == hi) continue;
            return v[i].Y + (v[i + 1].Y - v[i].Y) * ((cx - ax) / (bx - ax));
        }
        return null;
    }

    // Antialiased polyline: coverage from distance to the nearest segment (max over segments).
    private static void Line(Bgra32Image img, (int X, int Y)[] v, uint c, int lw, int x0, int y0, int x1, int y1)
    {
        double hw = lw / 2.0;
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0) return;
        var cov = new double[w * h];
        int pad = (int)Math.Ceiling(hw) + 1;
        for (int i = 0; i + 1 < v.Length; i++)
        {
            (int ax, int ay) = v[i];
            (int bx, int by) = v[i + 1];
            int sx0 = Math.Max(x0, Math.Min(ax, bx) - pad), sx1 = Math.Min(x1, Math.Max(ax, bx) + pad + 1);
            int sy0 = Math.Max(y0, Math.Min(ay, by) - pad), sy1 = Math.Min(y1, Math.Max(ay, by) + pad + 1);
            for (int y = sy0; y < sy1; y++)
            {
                for (int x = sx0; x < sx1; x++)
                {
                    double d = SegDist(x + 0.5, y + 0.5, ax, ay, bx, by);
                    double k = Math.Clamp(hw + 0.5 - d, 0, 1);
                    int idx = (y - y0) * w + (x - x0);
                    if (k > cov[idx]) cov[idx] = k;
                }
            }
        }
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                double k = cov[(y - y0) * w + (x - x0)];
                if (k > 0) Over(img, x, y, c, k);
            }
    }

    private static double SegDist(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        double len2 = dx * dx + dy * dy;
        double t = len2 == 0 ? 0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len2, 0, 1);
        double qx = ax + t * dx - px, qy = ay + t * dy - py;
        return Math.Sqrt(qx * qx + qy * qy);
    }

    // Source-over of colour c (alpha scaled by cov) onto a non-premultiplied layer pixel.
    private static void Over(Bgra32Image img, int x, int y, uint c, double cov)
    {
        double sa = (c >> 24) / 255.0 * cov;
        uint d = img.Pixels[y * img.Width + x];
        double da = (d >> 24) / 255.0;
        double oa = sa + da * (1 - sa);
        if (oa <= 0) return;
        uint Ch(int s)
        {
            double sc = (c >> s) & 0xFF, dc = (d >> s) & 0xFF;
            return (uint)Math.Min(255, Math.Round((sc * sa + dc * da * (1 - sa)) / oa));
        }
        uint a = (uint)Math.Round(oa * 255);
        img.Pixels[y * img.Width + x] = (a << 24) | (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
    }
}
