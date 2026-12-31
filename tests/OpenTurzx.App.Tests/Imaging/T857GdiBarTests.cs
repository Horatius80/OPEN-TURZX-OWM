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

// T857: DrawBar of WpfTextRasterizer matches the original GDI+ bar shapes.
[Collection("Views")]
public class T857GdiBarTests
{
    private const int Canvas = 120, At = 10;
    private const string Fill = "#80FFFF", Track = "#FF4020", To = "#2040FF";
    private static readonly Gdi.Color FillC = Gdi.Color.FromArgb(255, 0x80, 0xFF, 0xFF);
    private static readonly Gdi.Color TrackC = Gdi.Color.FromArgb(255, 0xFF, 0x40, 0x20);
    private static readonly Gdi.Color ToC = Gdi.Color.FromArgb(255, 0x20, 0x40, 0xFF);

    private static OpenBarElement Bar(string direction, int length, int thickness) => new()
    {
        Kind = "bar", Id = "b", Title = "b", X = At, Y = At, Visible = true, Alpha = 255,
        Direction = direction, Length = length, Thickness = thickness,
        FillColor = Fill, TrackColor = Track, FillAlpha = 255, TrackAlpha = 255,
    };

    private static Bgra32Image Layer(OpenBarElement e, double rate)
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer text = r;
        Bgra32Image? layer = Assert.IsAssignableFrom<IShapeRasterizer>(text).DrawBar(e, rate);
        Assert.NotNull(layer);
        return layer!;
    }

    private static uint[] Placed(Bgra32Image layer)
    {
        var canvas = new uint[Canvas * Canvas];
        for (int y = 0; y < layer.Height; y++)
            for (int x = 0; x < layer.Width; x++)
                canvas[(At + layer.OriginY + y) * Canvas + At + layer.OriginX + x] = layer.GetPixel(x, y);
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
        int max = 0, painted = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int ea = (int)(expected[i] >> 24), aa = (int)(actual[i] >> 24);
            max = Math.Max(max, Math.Abs(ea - aa));
            if (ea == 0 || aa == 0) continue;
            painted++;
            for (int s = 0; s < 24; s += 8)
                max = Math.Max(max, Math.Abs((int)((expected[i] >> s) & 0xFF) - (int)((actual[i] >> s) & 0xFF)));
        }
        Assert.True(painted > 0);
        Assert.InRange(max, 0, 2);
    }

    private static void Box(Gdi.Graphics g, Gdi.Color c, int x, int y, int w, int h, int radius)
    {
        using var brush = new Gdi.SolidBrush(c);
        if (radius <= 0) { g.FillRectangle(brush, x, y, w, h); return; }
        using GraphicsPath path = Round(x, y, w, h, radius);
        g.FillPath(brush, path);
    }

    private static GraphicsPath Round(int x, int y, int w, int h, int radius)
    {
        int dx = Math.Min(2 * radius, w), dy = Math.Min(2 * radius, h);
        var path = new GraphicsPath();
        path.AddArc(x, y, dx, dy, 180, 90);
        path.AddArc(x + w - dx, y, dx, dy, 270, 90);
        path.AddArc(x + w - dx, y + h - dy, dx, dy, 0, 90);
        path.AddArc(x, y + h - dy, dx, dy, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void AssertAlpha(uint[] canvas, int x, int y, bool alongX, params int[] expected)
    {
        for (int i = 0; i < expected.Length; i++)
        {
            int px = alongX ? x + i : x, py = alongX ? y : y + i;
            int actual = (int)(canvas[py * Canvas + px] >> 24);
            Assert.True(Math.Abs(actual - expected[i]) <= 2, $"({px},{py}): alpha {actual}, expected {expected[i]}");
        }
    }

    [Fact]
    public void AlphaRows_PlainBar()
    {
        var e = Bar("ltr", 50, 10);
        e.TrackColor = Fill;

        uint[] c = Placed(Layer(e, 0.5));

        AssertAlpha(c, 8, 15, true, 0, 0, 128, 255, 255);
        AssertAlpha(c, 33, 15, true, 255, 255, 128, 0);
        AssertAlpha(c, 20, 8, false, 0, 0, 128, 255);
        AssertAlpha(c, 20, 19, false, 255, 128, 0);
        AssertAlpha(c, 10, 10, true, 64);
    }

    [Fact]
    public void AlphaRows_SegmentedOutlinedBar()
    {
        var e = Bar("ltr", 50, 18);
        e.TrackColor = Fill;
        e.Segments = new OpenBarSegments();
        e.TrackVisible = true;
        e.BorderWidth = 1;
        e.CornerRadius = 3;

        uint[] c = Placed(Layer(e, 1));

        AssertAlpha(c, 9, 19, true, 128, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 128, 0, 128, 255, 255);
        AssertAlpha(c, 9, 10, true, 0, 16, 183, 255, 255);
        AssertAlpha(c, 21, 8, false, 0, 128, 255, 128, 0);
        AssertAlpha(c, 55, 27, true, 255, 192, 120, 211, 255, 247, 24, 0);
    }

    [Theory]
    [InlineData("ltr", 0)]
    [InlineData("rtl", 0)]
    [InlineData("ttb", 0)]
    [InlineData("btt", 0)]
    [InlineData("ltr", 6)]
    [InlineData("rtl", 6)]
    [InlineData("ttb", 6)]
    [InlineData("btt", 6)]
    public void Directions_MatchReference(string direction, int radius)
    {
        var e = Bar(direction, 60, 20);
        e.CornerRadius = radius;
        e.TrackVisible = true;
        e.TrackFilled = true;
        e.BorderWidth = 2;

        uint[] actual = Placed(Layer(e, 0.4)); // F = 24

        AssertSame(Reference(g =>
        {
            bool horizontal = direction is "ltr" or "rtl";
            Box(g, TrackC, -2, -2, horizontal ? 64 : 24, horizontal ? 24 : 64, radius);
            if (direction == "ltr") Box(g, FillC, 0, 0, 24, 20, radius);
            if (direction == "rtl") Box(g, FillC, 36, 0, 24, 20, radius);
            if (direction == "ttb") Box(g, FillC, 0, 0, 20, 24, radius);
            if (direction == "btt") Box(g, FillC, 0, 36, 20, 24, radius);
        }), actual);
    }

    [Theory]
    [InlineData("ltr", 0)]
    [InlineData("ltr", 5)]
    [InlineData("ttb", 0)]
    [InlineData("ttb", 5)]
    public void Gradient_MatchesReference(string direction, int radius)
    {
        var e = Bar(direction, 60, 20);
        e.CornerRadius = radius;
        e.Gradient = new OpenGradient { To = To };
        e.FillAlpha = 100;

        uint[] actual = Placed(Layer(e, 0.5)); // F = 30

        AssertSame(Reference(g =>
        {
            bool horizontal = direction == "ltr";
            var rect = new Gdi.Rectangle(0, 0, horizontal ? 30 : 20, horizontal ? 20 : 30);
            using var brush = new LinearGradientBrush(rect, FillC, ToC,
                horizontal ? LinearGradientMode.Vertical : LinearGradientMode.Horizontal);
            if (radius == 0) { g.FillRectangle(brush, rect); return; }
            using GraphicsPath path = Round(rect.X, rect.Y, rect.Width, rect.Height, radius);
            g.FillPath(brush, path);
        }), actual);
    }

    [Fact]
    public void Gradient_WithSegments_DrawsSegmentedGradient()
    {
        var e = Bar("ltr", 60, 20);
        e.Gradient = new OpenGradient { To = To };
        e.Segments = new OpenBarSegments { Length = 8, Gap = 4 };
        e.FillAlpha = 100;

        uint[] actual = Placed(Layer(e, 0.5)); // F = 30

        // Pixel at x=10 (inside first gap 8..12) must be transparent.
        Assert.Equal(0u, actual[(At + 10) * Canvas + At + 10] >> 24);
        // Pixel at x=4 (inside first segment 0..8) must be opaque.
        Assert.Equal(255u, actual[(At + 10) * Canvas + At + 4] >> 24);
    }

    [Fact]
    public void Segments_ZeroGap_HasNoForcedGap()
    {
        var e = Bar("ltr", 40, 12);
        e.Segments = new OpenBarSegments { Length = 8, Gap = 0 };

        uint[] actual = Placed(Layer(e, 1.0));

        // Every pixel along x=1..38 at y=6 must be fully opaque (no 2 px gap at x=8..10).
        for (int x = 1; x < 39; x++)
            Assert.Equal(255u, actual[(At + 6) * Canvas + At + x] >> 24);
    }

    [Theory]
    [InlineData("ltr", true)]
    [InlineData("ltr", false)]
    [InlineData("rtl", true)]
    [InlineData("btt", false)]
    public void Segments_MatchReference(string direction, bool filled)
    {
        var e = Bar(direction, 30, 12);
        e.Segments = new OpenBarSegments { Length = 5, Gap = 3 };
        e.TrackVisible = true;
        e.TrackFilled = filled;
        e.BorderWidth = 1;
        e.CornerRadius = 2;

        uint[] actual = Placed(Layer(e, 0.5)); // F = 15

        AssertSame(Reference(g =>
        {
            var box = direction == "btt" ? new Gdi.Rectangle(0, 0, 12, 30) : new Gdi.Rectangle(0, 0, 30, 12);
            using var clip = Round(0, 0, box.Width, box.Height, 2);
            if (filled)
            {
                var st = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                using var brush = new Gdi.SolidBrush(TrackC);
                // Track blocks aligned on box (0..30): 0..5, 8..13, 16..21, 24..29.
                foreach (int a in new[] { 0, 8, 16, 24 })
                {
                    Gdi.Rectangle block = direction switch
                    {
                        "ltr" => new Gdi.Rectangle(a, 0, 5, 12),
                        "rtl" => new Gdi.Rectangle(30 - 5 - a, 0, 5, 12),
                        _ => new Gdi.Rectangle(0, 30 - 5 - a, 12, 5),
                    };
                    g.FillRectangle(brush, block);
                }
                g.Restore(st);
            }
            // Fill blocks clipped to rounded box: 0..5 and 8..13 from the start end; 16 is past F.
            {
                var st = g.Save();
                g.SetClip(clip, CombineMode.Intersect);
                if (direction == "ltr") { Box(g, FillC, 0, 0, 5, 12, 0); Box(g, FillC, 8, 0, 5, 12, 0); }
                if (direction == "rtl") { Box(g, FillC, 25, 0, 5, 12, 0); Box(g, FillC, 17, 0, 5, 12, 0); }
                if (direction == "btt") { Box(g, FillC, 0, 25, 12, 5, 0); Box(g, FillC, 0, 17, 12, 5, 0); }
                g.Restore(st);
            }
            if (!filled)
            {
                using var pen = new Gdi.Pen(TrackC, 2);
                g.DrawPath(pen, clip);
            }
        }), actual);
    }

    [Theory]
    [InlineData(0.0, 0, 0)]
    [InlineData(0.05, 6, 8)]
    [InlineData(0.05, 0, 5)]
    [InlineData(1.0, 0, 100)]
    public void RateEdges_MatchReference(double rate, int radius, int fill)
    {
        var e = Bar("ltr", 100, 16);
        e.CornerRadius = radius;
        e.TrackVisible = true;
        e.TrackFilled = true;
        e.TrackAlpha = 100;
        e.FillAlpha = 0; // counts as opaque

        uint[] actual = Placed(Layer(e, rate));

        AssertSame(Reference(g =>
        {
            Box(g, Gdi.Color.FromArgb(100, TrackC), 0, 0, 100, 16, radius);
            if (fill > 0) Box(g, FillC, 0, 0, fill, 16, radius);
        }), actual);
    }

    [Theory]
    [InlineData("ltr", 30, 6)]
    [InlineData("rtl", 30, 6)]
    [InlineData("ttb", 6, 30)]
    [InlineData("btt", 6, 30)]
    public void Knob_DrawnAtFillHead(string direction, int cx, int cy)
    {
        var e = Bar(direction, 60, 12);
        e.KnobSize = 18;

        uint[] actual = Placed(Layer(e, 0.5)); // F = 30

        AssertSame(Reference(g =>
        {
            if (direction == "ltr") Box(g, FillC, 0, 0, 30, 12, 0);
            if (direction == "rtl") Box(g, FillC, 30, 0, 30, 12, 0);
            if (direction == "ttb") Box(g, FillC, 0, 0, 12, 30, 0);
            if (direction == "btt") Box(g, FillC, 0, 30, 12, 30, 0);
            using var outline = new Gdi.SolidBrush(TrackC);
            using var dot = new Gdi.SolidBrush(FillC);
            g.FillEllipse(outline, cx - 9, cy - 9, 18, 18);
            g.FillEllipse(dot, cx - 8, cy - 8, 16, 16);
        }), actual);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    public void EmptyBar_ReturnsNull(int length, int thickness)
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer text = r;

        Assert.Null(Assert.IsAssignableFrom<IShapeRasterizer>(text).DrawBar(Bar("ltr", length, thickness), 0.5));
    }

    [Fact]
    public void NothingDrawn_ReturnsOneTransparentPixel()
    {
        Bgra32Image layer = Layer(Bar("ltr", 50, 10), 0);

        Assert.Equal((1, 1, 0, 0, 0u), (layer.Width, layer.Height, layer.OriginX, layer.OriginY, layer.Pixels[0]));
    }
}
