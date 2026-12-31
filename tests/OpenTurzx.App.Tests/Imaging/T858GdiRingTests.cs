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

// T858: DrawRing of WpfTextRasterizer matches the original GDI+ ring shapes.
[Collection("Views")]
public class T858GdiRingTests
{
    private const int Canvas = 120, At = 10;
    private const string Fill = "#80FFFF", Track = "#FF4020", To = "#2040FF";
    private static readonly Gdi.Color FillC = Gdi.Color.FromArgb(255, 0x80, 0xFF, 0xFF);
    private static readonly Gdi.Color TrackC = Gdi.Color.FromArgb(255, 0xFF, 0x40, 0x20);
    private static readonly Gdi.Color ToC = Gdi.Color.FromArgb(255, 0x20, 0x40, 0xFF);

    private static OpenRingElement Ring(int thickness = 5) => new()
    {
        Kind = "ring", Id = "r", Title = "r", X = At, Y = At, Visible = true, Alpha = 255,
        Diameter = 40, Thickness = thickness, StartAngle = 0, Sweep = 360,
        FillColor = Fill, TrackColor = Track, FillAlpha = 255, TrackAlpha = 255,
    };

    private static Bgra32Image? Draw(OpenRingElement e, double rate)
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer text = r;
        return Assert.IsAssignableFrom<IShapeRasterizer>(text).DrawRing(e, rate);
    }

    private static uint[] Placed(OpenRingElement e, double rate)
    {
        Bgra32Image? layer = Draw(e, rate);
        Assert.NotNull(layer);
        var canvas = new uint[Canvas * Canvas];
        for (int y = 0; y < layer!.Height; y++)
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
        int at = Array.FindIndex(expected, p => p != 0);
        for (int i = 0; i < expected.Length; i++)
            if (Math.Abs((int)(expected[i] >> 24) - (int)(actual[i] >> 24)) > 2) { at = i; break; }
        Assert.True(max <= 2, $"max {max} at ({at % Canvas},{at / Canvas}): expected {expected[at]:X8}, actual {actual[at]:X8}");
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

    private static void Arc(Gdi.Graphics g, Gdi.Color c, float start, float sweep)
    {
        using var pen = new Gdi.Pen(c, 5);
        g.DrawArc(pen, new Gdi.Rectangle(0, 0, 40, 40), start, sweep);
    }

    // 5 px cap around the integer centre (x, y).
    private static void Cap(Gdi.Graphics g, Gdi.Color c, int x, int y)
    {
        using var brush = new Gdi.SolidBrush(c);
        g.FillEllipse(brush, x - 2, y - 2, 5, 5);
    }

    [Fact]
    public void Plain_quarter_matches_alpha_rows()
    {
        uint[] canvas = Placed(Ring(), 0.25);
        AssertAlpha(canvas, 35, 7, false, 0, 72, 255, 255, 255, 255, 247, 0);
        AssertAlpha(canvas, 46, 25, true, 0, 199, 255, 255, 255, 255, 128, 0);
        AssertAlpha(canvas, 29, 10, true, 0, 96, 255, 255);
        AssertAlpha(canvas, 50, 29, false, 255, 191, 0, 0);
        AssertSame(Reference(g => Arc(g, FillC, -90, 90)), canvas);
    }

    [Fact]
    public void Round_caps_match_alpha_rows_and_reference()
    {
        var e = Ring();
        e.RoundCaps = true;
        uint[] canvas = Placed(e, 0.25);
        AssertAlpha(canvas, 27, 10, true, 0, 80, 255, 255, 255);
        AssertAlpha(canvas, 50, 31, false, 255, 255, 128, 0);
        AssertSame(Reference(g => { Arc(g, FillC, -90, 90); Cap(g, FillC, 20, 0); Cap(g, FillC, 40, 20); }), canvas);
    }

    [Fact]
    public void Even_thickness_draws_like_the_next_odd_one() =>
        Assert.Equal(Placed(Ring(5), 0.25), Placed(Ring(4), 0.25));

    [Fact]
    public void Reverse_fills_from_the_sweep_end()
    {
        var e = Ring();
        e.Reverse = true;
        AssertSame(Reference(g => Arc(g, FillC, 180, 90)), Placed(e, 0.25));
    }

    [Fact]
    public void Partial_sweep_with_track_and_caps()
    {
        var e = Ring();
        e.Sweep = 270;
        e.StartAngle = 225;
        e.TrackVisible = true;
        e.TrackAlpha = 128;
        e.RoundCaps = true;
        var track = Gdi.Color.FromArgb(128, TrackC);
        AssertSame(Reference(g =>
        {
            // start 135, end 405; cap centres are truncated in canvas coordinates.
            Arc(g, track, 135, 270);
            Cap(g, track, 5, 34);
            Cap(g, track, 34, 34);
            Arc(g, FillC, 135, 135);
            Cap(g, FillC, 5, 34);
            // 270 deg: canvas x = 30 + 20 * cos = 29.999..., truncated to 29.
            Cap(g, FillC, 19, 0);
        }), Placed(e, 0.5));
    }

    [Fact]
    public void Default_segments_draw_aligned_track_and_fill_blocks()
    {
        var e = Ring();
        e.TrackVisible = true;
        e.Segments = new OpenRingSegments();
        AssertSame(Reference(g =>
        {
            for (double off = 0; off < 360; off += 19)
                Arc(g, TrackC, (float)(-90 + off), (float)Math.Min(15, 360 - off));
            foreach (var (start, sweep) in new[] { (-90, 15), (-71, 15), (-52, 15), (-33, 15), (-14, 14) })
                Arc(g, FillC, start, sweep);
        }), Placed(e, 0.25));
    }

    [Fact]
    public void Segments_zero_gap_has_no_forced_gap()
    {
        var e = Ring();
        e.Segments = new OpenRingSegments { Arc = 10, Gap = 0 };
        AssertSame(Reference(g => Arc(g, FillC, -90, 90)), Placed(e, 0.25));
    }

    [Fact]
    public void Reverse_segments_align_track_and_fill()
    {
        var e = Ring();
        e.Reverse = true;
        e.TrackVisible = true;
        e.Segments = new OpenRingSegments { Arc = 10, Gap = 5 };
        AssertSame(Reference(g =>
        {
            for (double off = 0; off < 360; off += 15)
                Arc(g, TrackC, (float)(270 - off - Math.Min(10, 360 - off)), (float)Math.Min(10, 360 - off));
            for (double off = 0; off < 90; off += 15)
                Arc(g, FillC, (float)(270 - off - Math.Min(10, 90 - off)), (float)Math.Min(10, 90 - off));
        }), Placed(e, 0.25));
    }

    [Fact]
    public void Stored_segments_draw_track_blocks_and_fill_blocks()
    {
        var e = Ring();
        e.TrackVisible = true;
        e.RoundCaps = true;
        e.Segments = new OpenRingSegments { Arc = 10, Gap = 5 };
        AssertSame(Reference(g =>
        {
            for (int i = 0; i < 24; i++) Arc(g, TrackC, -90 + i * 15, 10);
            for (int i = 0; i < 6; i++) Arc(g, FillC, -90 + i * 15, 10);
        }), Placed(e, 0.25));
    }

    [Fact]
    public void Gradient_without_segments_uses_a_linear_brush_and_gradient_end_cap()
    {
        var e = Ring();
        e.Gradient = new OpenGradient { To = To };
        e.RoundCaps = true;
        AssertSame(Reference(g =>
        {
            using (var brush = new LinearGradientBrush(new Gdi.PointF(20, -20), new Gdi.PointF(60, 20), FillC, ToC))
            using (var pen = new Gdi.Pen(brush, 5))
                g.DrawArc(pen, new Gdi.Rectangle(0, 0, 40, 40), -90, 90);
            Cap(g, FillC, 20, 0);
            Cap(g, ToC, 40, 20);
        }), Placed(e, 0.25));
    }

    [Fact]
    public void Gradient_between_vertically_aligned_points_is_solid()
    {
        var e = Ring();
        e.Gradient = new OpenGradient { To = To };
        AssertSame(Reference(g => Arc(g, FillC, -90, 180)), Placed(e, 0.5));
    }

    [Fact]
    public void Gradient_with_segments_uses_one_colour_per_block()
    {
        var e = Ring();
        e.Gradient = new OpenGradient { To = To };
        e.Segments = new OpenRingSegments { Arc = 30, Gap = 10 };
        AssertSame(Reference(g =>
        {
            Arc(g, FillC, -90, 30);
            Arc(g, Gdi.Color.FromArgb(255, 85, 170, 255), -50, 30);   // t = 40/90
            Arc(g, Gdi.Color.FromArgb(255, 43, 85, 255), -10, 10);    // t = 80/90
        }), Placed(e, 0.25));
    }

    [Fact]
    public void Border_draws_outer_and_inner_outline()
    {
        var e = Ring();
        e.Border = true;
        AssertSame(Reference(g =>
        {
            Arc(g, FillC, -90, 90);
            using var pen = new Gdi.Pen(FillC, 1);
            g.DrawEllipse(pen, -2, -2, 45, 45);
            g.DrawEllipse(pen, 2, 2, 35, 35);
        }), Placed(e, 0.25));
    }

    [Fact]
    public void Rate_zero_draws_nothing_without_caps_or_track() =>
        Assert.All(Placed(Ring(), 0), p => Assert.Equal(0u, p >> 24));

    [Fact]
    public void Rate_zero_still_draws_the_caps()
    {
        var e = Ring();
        e.RoundCaps = true;
        AssertSame(Reference(g => { Cap(g, FillC, 20, 0); Cap(g, FillC, 20, 0); }), Placed(e, 0));
    }

    [Fact]
    public void Rate_one_fills_the_whole_ring() =>
        AssertSame(Reference(g => Arc(g, FillC, -90, 360)), Placed(Ring(), 1));

    [Theory]
    [InlineData(0, 5)]
    [InlineData(40, 0)]
    public void Empty_ring_returns_null(int diameter, int thickness)
    {
        var e = Ring(thickness);
        e.Diameter = diameter;
        Assert.Null(Draw(e, 0.5));
    }
}
