// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Drawing.Drawing2D;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Gdi = System.Drawing;

namespace OpenTurzx.App.Imaging;

// T859: chart shapes (line, fill over the line, border); not clipped to the element box.
internal static class GdiChart
{
    public static Bgra32Image? Draw(OpenChartElement e, IReadOnlyList<double> samples, double scale)
    {
        int width = e.Width, height = e.Height;
        if (width <= 0 || height <= 0) return null;

        int n = samples.Count;
        bool right = e.NewestSide == "right";
        var points = new Gdi.PointF[n];
        for (int i = 0; i < n; i++)
        {
            int dx = e.ColumnWidth * (n - 1 - i);
            float x = right ? width - dx : dx;
            float y = Math.Max(0, height - (float)(samples[i] * scale)); // limited at the top only
            points[i] = new Gdi.PointF(x, y);
        }

        // Clip line + fill cleanly to the chart box [0..width, 0..height]; border draws centered on the edge.
        int pad = Math.Max(0, e.BorderWidth) + 2;
        int left = -pad, top = -pad;
        int right1 = width + pad, bottom = height + pad;

        return GdiShapeLayer.Draw(left, top, right1 - left, bottom - top, g =>
        {
            if (n >= 2)
            {
                var state = g.Save();
                g.SetClip(new Gdi.Rectangle(0, 0, width + 1, height + 1));
                if (e.LineWidth > 0)
                {
                    using var pen = new Gdi.Pen(Colour(e.LineColor), e.LineWidth);
                    g.DrawLines(pen, points);
                }

                Gdi.Color fill = Colour(e.FillColor);
                if (fill.A != 0)
                {
                    using var path = new GraphicsPath();
                    path.AddLine(new Gdi.PointF(points[0].X, height), points[0]);
                    path.AddLines(points);
                    path.AddLine(points[n - 1], new Gdi.PointF(points[n - 1].X, height));
                    path.CloseFigure();
                    using var brush = new Gdi.SolidBrush(fill);
                    g.FillPath(brush, path);
                }
                g.Restore(state);
            }

            if (e.BorderWidth > 0)
            {
                using var pen = new Gdi.Pen(Colour(e.BorderColor), e.BorderWidth);
                g.DrawRectangle(pen, 0, 0, width, height);
            }
        });
    }

    private static Gdi.Color Colour(string colour) => Gdi.Color.FromArgb(unchecked((int)ShapeColour.Of(colour)));
}
