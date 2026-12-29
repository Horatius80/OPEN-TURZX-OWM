// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Editor;

// Element box and rotated bounds (sec 3.3: rotation turns about the box centre). Box comes from the shared
// Core RenderGeometry (S11 P02); pass a context with the text rasterizer for exact text boxes.
public static class ElementGeometry
{
    private static readonly RenderGeometryContext Default = new(null, null, DateTime.MinValue);

    public static (double W, double H) BoxSize(OpenElement e, RenderGeometryContext? ctx = null)
    {
        var b = RenderGeometry.Box(e, ctx ?? Default);
        return (b.W, b.H);
    }

    public static (double X, double Y) Origin(OpenElement e, RenderGeometryContext? ctx = null)
    {
        var b = RenderGeometry.Box(e, ctx ?? Default);
        return (b.X, b.Y);
    }

    // Four corners of the rotated box in logical px.
    public static (double X, double Y)[] Corners(OpenElement e, RenderGeometryContext? ctx = null)
    {
        var (ox, oy, w, h) = RenderGeometry.Box(e, ctx ?? Default);
        double cx = ox + w / 2, cy = oy + h / 2;
        double rad = e.Rotation * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
        var pts = new (double X, double Y)[4];
        double[] dx = { -w / 2, w / 2, w / 2, -w / 2 }, dy = { -h / 2, -h / 2, h / 2, h / 2 };
        for (int i = 0; i < 4; i++)
        {
            pts[i] = (cx + dx[i] * cos - dy[i] * sin, cy + dx[i] * sin + dy[i] * cos);
        }
        return pts;
    }

    // Axis-aligned bounds of the rotated box.
    public static (double Left, double Top, double Right, double Bottom) Bounds(OpenElement e, RenderGeometryContext? ctx = null)
    {
        var c = Corners(e, ctx);
        return (c.Min(p => p.X), c.Min(p => p.Y), c.Max(p => p.X), c.Max(p => p.Y));
    }

    public static bool Contains(OpenElement e, double x, double y, RenderGeometryContext? ctx = null)
    {
        var (ox, oy, w, h) = RenderGeometry.Box(e, ctx ?? Default);
        double cx = ox + w / 2, cy = oy + h / 2;
        double rad = -e.Rotation * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
        double lx = (x - cx) * cos - (y - cy) * sin, ly = (x - cx) * sin + (y - cy) * cos;
        const double eps = 1e-9;
        return Math.Abs(lx) <= w / 2 + eps && Math.Abs(ly) <= h / 2 + eps;
    }
}
