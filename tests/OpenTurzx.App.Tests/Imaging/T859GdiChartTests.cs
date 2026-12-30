// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;
using Gdi = System.Drawing;

namespace OpenTurzx.App.Tests.Imaging;

// T859: DrawChart of WpfTextRasterizer matches the original GDI+ chart shapes.
[Collection("Views")]
public class T859GdiChartTests
{
    private const int Canvas = 120, At = 10;
    private static readonly Gdi.Color LineC = Gdi.Color.FromArgb(255, 0x00, 0xFF, 0xFF);
    private static readonly Gdi.Color FillC = Gdi.Color.FromArgb(0x7F, 0x00, 0xD2, 0xD2);
    private static readonly Gdi.Color BorderC = Gdi.Color.FromArgb(0xC0, 0xFF, 0x40, 0x20);

    private static OpenChartElement Chart() => new()
    {
        Kind = "chart", Id = "c", Title = "c", X = At, Y = At, Visible = true, Alpha = 255,
        Width = 40, Height = 20, ColumnWidth = 20, NewestSide = "right",
        LineColor = "#FF00FFFF", FillColor = "#7F00D2D2", BorderColor = "#C0FF4020",
        LineWidth = 1, BorderWidth = 0,
    };

    private static Bgra32Image? Draw(OpenChartElement e, double[] samples, double scale)
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer text = r;
        return Assert.IsAssignableFrom<IShapeRasterizer>(text).DrawChart(e, samples, scale);
    }

    private static uint[] Placed(OpenChartElement e, double[] samples, double scale)
    {
        Bgra32Image? layer = Draw(e, samples, scale);
        Assert.NotNull(layer);
        var canvas = new uint[Canvas * Canvas];
        for (int y = 0; y < layer!.Height; y++)
            for (int x = 0; x < layer.Width; x++)
            {
                uint p = layer.GetPixel(x, y);
                if (p >> 24 != 0) canvas[(At + layer.OriginY + y) * Canvas + At + layer.OriginX + x] = p;
            }
        return canvas;
    }

    // paint gets element coordinates.
    private static uint[] Reference(Action<Gdi.Graphics> paint)
    {
        using var bitmap = new Gdi.Bitmap(Canvas, Canvas, PixelFormat.Format32bppArgb);
        bitmap.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.CompositingQuality = CompositingQuality.AssumeLinear;
            g.TranslateTransform(At, At);
            paint(g);
        }
        var px = new uint[Canvas * Canvas];
        for (int y = 0; y < Canvas; y++)
            for (int x = 0; x < Canvas; x++)
                px[y * Canvas + x] = unchecked((uint)bitmap.GetPixel(x, y).ToArgb());
        return px;
    }

    private static void AssertSame(uint[] expected, uint[] actual)
    {
        int painted = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int ea = (int)(expected[i] >> 24), aa = (int)(actual[i] >> 24);
            int diff = Math.Abs(ea - aa);
            if (ea != 0 && aa != 0)
            {
                painted++;
                for (int s = 0; s < 24; s += 8)
                    diff = Math.Max(diff, Math.Abs((int)((expected[i] >> s) & 0xFF) - (int)((actual[i] >> s) & 0xFF)));
            }
            Assert.True(diff <= 2, $"({i % Canvas},{i / Canvas}): expected {expected[i]:X8}, actual {actual[i]:X8}");
        }
        Assert.True(painted > 0);
    }

    private static void Line(Gdi.Graphics g, params Gdi.PointF[] points)
    {
        using var pen = new Gdi.Pen(LineC, 1);
        g.DrawLines(pen, points);
    }

    private static void Area(Gdi.Graphics g, params Gdi.PointF[] points)
    {
        using var brush = new Gdi.SolidBrush(FillC);
        g.FillPolygon(brush, points);
    }

    private static void Border(Gdi.Graphics g, int width)
    {
        using var pen = new Gdi.Pen(BorderC, width);
        g.DrawRectangle(pen, 0, 0, 40, 20);
    }

    private static Gdi.PointF P(float x, float y) => new(x, y);

    [Fact]
    public void Matches_the_given_alpha_values()
    {
        uint[] canvas = Placed(Chart(), new double[] { 0, 50, 100 }, 0.2);
        foreach (var (x, y, alpha) in new[]
        {
            (20, 25, 0xE4), (20, 26, 0x8E), (20, 27, 0x7E), (20, 28, 0x7E), (20, 29, 0x7E), (20, 30, 0x3F),
            (31, 19, 0x5F), (31, 20, 0xC8), (31, 21, 0x7E), (31, 22, 0x7E), (31, 23, 0x7E), (31, 24, 0x7E),
            (31, 25, 0x7E), (31, 26, 0x7E), (31, 27, 0x7E), (31, 28, 0x7E), (31, 29, 0x7E), (31, 30, 0x3F),
        })
        {
            int actual = (int)(canvas[y * Canvas + x] >> 24);
            Assert.True(Math.Abs(actual - alpha) <= 2, $"({x},{y}): alpha {actual:X2}, expected {alpha:X2}");
        }
    }

    [Fact]
    public void Fill_goes_over_the_line() =>
        AssertSame(Reference(g =>
        {
            Line(g, P(0, 20), P(20, 10), P(40, 0));
            Area(g, P(0, 20), P(0, 20), P(20, 10), P(40, 0), P(40, 20));
        }), Placed(Chart(), new double[] { 0, 50, 100 }, 0.2));

    [Fact]
    public void Newest_side_left_mirrors_x()
    {
        var e = Chart();
        e.NewestSide = "left";
        AssertSame(Reference(g =>
        {
            Line(g, P(40, 15), P(20, 10), P(0, 2));
            Area(g, P(40, 20), P(40, 15), P(20, 10), P(0, 2), P(0, 20));
        }), Placed(e, new double[] { 25, 50, 90 }, 0.2));
    }

    [Fact]
    public void Fractional_y_is_not_rounded()
    {
        float a = 20 - (float)(13 * 0.32), b = 20 - (float)(27 * 0.32), c = 20 - (float)(61 * 0.32);
        AssertSame(Reference(g =>
        {
            Line(g, P(0, a), P(20, b), P(40, c));
            Area(g, P(0, 20), P(0, a), P(20, b), P(40, c), P(40, 20));
        }), Placed(Chart(), new double[] { 13, 27, 61 }, 0.32));
    }

    [Fact]
    public void Y_is_clipped_to_the_box()
    {
        // 200 * 0.2 = 40 (above the box, limited to 0); -100 * 0.2 = -20 (y 40, clipped to box height 20).
        AssertSame(Reference(g =>
        {
            g.SetClip(new Gdi.Rectangle(0, 0, 41, 21));
            Line(g, P(0, 10), P(20, 0), P(40, 40));
            Area(g, P(0, 20), P(0, 10), P(20, 0), P(40, 40), P(40, 20));
        }), Placed(Chart(), new double[] { 50, 200, -100 }, 0.2));
    }

    [Fact]
    public void Points_left_of_the_box_are_clipped_to_box()
    {
        // 4 samples, column width 16: x = -8, 8, 24, 40 -> clipped cleanly to [0..40].
        var e = Chart();
        e.ColumnWidth = 16;
        AssertSame(Reference(g =>
        {
            g.SetClip(new Gdi.Rectangle(0, 0, 41, 21));
            Line(g, P(-8, 5), P(8, 10), P(24, 5), P(40, 10));
            Area(g, P(-8, 20), P(-8, 5), P(8, 10), P(24, 5), P(40, 10), P(40, 20));
        }), Placed(e, new double[] { 75, 50, 75, 50 }, 0.2));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Border_is_centred_on_the_edge_and_drawn_last(int width)
    {
        var e = Chart();
        e.BorderWidth = width;
        AssertSame(Reference(g =>
        {
            Line(g, P(0, 20), P(20, 10), P(40, 0));
            Area(g, P(0, 20), P(0, 20), P(20, 10), P(40, 0), P(40, 20));
            Border(g, width);
        }), Placed(e, new double[] { 0, 50, 100 }, 0.2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Fewer_than_two_samples_draw_only_the_border(int count)
    {
        var e = Chart();
        e.BorderWidth = 1;
        double[] samples = count == 0 ? Array.Empty<double>() : new double[] { 50 };
        AssertSame(Reference(g => Border(g, 1)), Placed(e, samples, 0.2));
    }

    [Fact]
    public void Line_width_zero_draws_only_the_fill()
    {
        var e = Chart();
        e.LineWidth = 0;
        AssertSame(Reference(g => Area(g, P(0, 20), P(0, 20), P(20, 10), P(40, 0), P(40, 20))),
            Placed(e, new double[] { 0, 50, 100 }, 0.2));
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(40, 0)]
    public void Empty_chart_returns_null(int width, int height)
    {
        var e = Chart();
        e.Width = width;
        e.Height = height;
        Assert.Null(Draw(e, new double[] { 0, 50 }, 0.2));
    }
}
