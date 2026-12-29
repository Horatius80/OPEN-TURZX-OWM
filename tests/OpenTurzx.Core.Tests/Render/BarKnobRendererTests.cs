// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T62b RED: knob = filled dot (diameter knobSize) at the fill head (S03 3.6). Runtime lookup for KnobSize.
// Rotation is applied to the whole element layer by OpenThemeRenderer; Rotated_bar_dot_lands_at_rotated_head asserts it.
public class BarKnobRendererTests
{
    private const int W = 100, H = 100;
    private static readonly uint Red = Raster.ParseColour("#FFFF0000");

    private static OpenBarElement Bar(string dir, int knob, int fillAlpha = 255)
    {
        var e = new OpenBarElement
        {
            Id = "b", Kind = "bar", X = 30, Y = 40, Direction = dir, Length = 40, Thickness = 8,
            CornerRadius = 0, BorderWidth = 0, TrackVisible = false, TrackFilled = true,
            FillColor = "#FF0000", TrackColor = "#0000FF", FillAlpha = fillAlpha, TrackAlpha = 255,
        };
        SetKnob(e, knob);
        return e;
    }

    private static void SetKnob(OpenBarElement e, int v)
    {
        var p = typeof(OpenBarElement).GetProperty("KnobSize");
        Assert.True(p is not null, "OpenBarElement.KnobSize (int) does not exist yet");
        p!.SetValue(e, v);
    }

    private static int Opaque(Bgra32Image img) => img.Pixels.Count(p => (p >> 24) != 0);

    // ltr, rate .5: fill x 30..49 (head x=50), box y 40..47; d=12 -> centre (50,44), overflows above y<40.
    [Fact]
    public void Ltr_dot_is_centred_on_fill_head_and_overflows_bar_box()
    {
        Bgra32Image img = BarRenderer.Draw(Bar("ltr", 12), 0.5, W, H);
        Assert.Equal(Red, img.GetPixel(52, 44));
        Assert.Equal(Red, img.GetPixel(50, 39));
        Assert.Equal(0u, img.GetPixel(44, 39));
        Assert.Equal(0u, img.GetPixel(56, 44));
        Assert.Equal(0u, img.GetPixel(44, 36));
    }

    [Fact]
    public void Knob_zero_is_identical_to_old_render()
    {
        Bgra32Image a = BarRenderer.Draw(Bar("ltr", 0), 0.5, W, H);
        Assert.Equal(20 * 8, Opaque(a));
        Assert.Equal(0u, a.GetPixel(52, 44));
    }

    [Fact]
    public void Rtl_dot_at_fill_left_edge()
    {
        Bgra32Image img = BarRenderer.Draw(Bar("rtl", 12), 0.5, W, H);
        Assert.Equal(Red, img.GetPixel(48, 44));
        Assert.Equal(0u, img.GetPixel(40, 44));
    }

    [Fact]
    public void Vertical_directions_place_dot_at_head()
    {
        // ttb rate .5: fill y 40..59, head y=60, box x 30..37, centre (34,60).
        Bgra32Image t = BarRenderer.Draw(Bar("ttb", 12), 0.5, W, H);
        Assert.Equal(Red, t.GetPixel(34, 62));
        Assert.Equal(0u, t.GetPixel(34, 68));
        // btt rate .5: head y=60 (fill 60..79), dot reaches y 54..65.
        Bgra32Image b = BarRenderer.Draw(Bar("btt", 12), 0.5, W, H);
        Assert.Equal(Red, b.GetPixel(34, 57));
        Assert.Equal(0u, b.GetPixel(34, 50));
    }

    [Fact]
    public void Rate_zero_dot_at_track_start()
    {
        Bgra32Image img = BarRenderer.Draw(Bar("ltr", 12), 0.0, W, H);
        Assert.Equal(Red, img.GetPixel(32, 44));
        Assert.Equal(0u, img.GetPixel(40, 44));
    }

    [Fact]
    public void Rate_one_dot_at_track_end_clipped_by_canvas()
    {
        OpenBarElement e = Bar("ltr", 40);
        e.X = 80;
        e.Length = 20;
        Bgra32Image img = BarRenderer.Draw(e, 1.0, W, H);
        Assert.Equal(Red, img.GetPixel(99, 44));
        Assert.True(Opaque(img) > 20 * 8);
    }

    [Fact]
    public void Dot_uses_fill_alpha()
    {
        Bgra32Image img = BarRenderer.Draw(Bar("ltr", 12, fillAlpha: 128), 0.5, W, H);
        uint px = img.GetPixel(52, 44);
        Assert.NotEqual(0u, px);
        Assert.NotEqual(255u, px >> 24);
    }

    [Fact]
    public void Segments_bar_still_draws_dot()
    {
        OpenBarElement e = Bar("ltr", 12);
        e.Segments = new OpenBarSegments { Length = 5, Gap = 2 };
        Bgra32Image img = BarRenderer.Draw(e, 0.5, W, H);
        Assert.NotEqual(0u, img.GetPixel(52, 44));
    }

    // T867: a theme may carry a negative segments gap; the used gap is clamped to >= 0 so the block pitch stays positive.
    [Fact]
    public void Negative_gap_zero_length_does_not_crash()
    {
        OpenBarElement e = Bar("ltr", 0);
        e.Segments = new OpenBarSegments { Length = 0, Gap = -10 };
        Bgra32Image img = BarRenderer.Draw(e, 0.5, W, H);
        // segLen defaults to 10, negative gap falls back to the 2 px default -> pitch 12; fill 20 px -> 2 blocks (18 px) per row.
        Assert.Equal(18 * 8, Opaque(img));
        Assert.Equal(Red, img.GetPixel(32, 44));  // block 0
        Assert.Equal(0u, img.GetPixel(40, 44));   // gap
        Assert.Equal(Red, img.GetPixel(42, 44));  // block 1
    }

    [Fact]
    public void Negative_gap_positive_length_does_not_crash()
    {
        OpenBarElement e = Bar("ltr", 0);
        e.Segments = new OpenBarSegments { Length = 5, Gap = -5 };
        Bgra32Image img = BarRenderer.Draw(e, 0.5, W, H);
        // gap clamped to 0 -> pitch 5, no gaps; fill 20 px is solid.
        Assert.Equal(Red, img.GetPixel(32, 44)); // first fill pixel
        Assert.Equal(Red, img.GetPixel(49, 44)); // last fill pixel (x 30..49)
        Assert.Equal(0u, img.GetPixel(50, 44));  // past the fill head
        Assert.Equal(20 * 8, Opaque(img));
    }

    [Fact]
    public void Gradient_bar_dot_uses_flat_fill_colour()
    {
        OpenBarElement e = Bar("ltr", 12);
        e.Gradient = new OpenGradient { To = "#0000FF" };
        Bgra32Image img = BarRenderer.Draw(e, 0.5, W, H);
        Assert.Equal(Red, img.GetPixel(52, 44));
        Assert.Equal(Red, img.GetPixel(50, 39));
        uint mid = img.GetPixel(35, 44);
        Assert.NotEqual(0u, mid);
        Assert.NotEqual(Red, mid); // gradient is active on the fill body
    }

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => 75;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private sealed class NoDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new NotSupportedException();
    }

    // bar (30,30) L=40 T=8, rate .75 -> head (60,34), knob 20 (dot overflows box up to src y 24). Rotation 90 about centre (50,34):
    // dst(x,y) samples src(cx+dy, cy-dx). Dot-only src pixel (59,25) maps to dst (58,43); unrotated (60,26) must stay empty.
    [Fact]
    public void Rotated_bar_dot_lands_at_rotated_head()
    {
        OpenBarElement e = Bar("ltr", 20);
        e.X = 30; e.Y = 30; e.Rotation = 90; e.Visible = true; e.Alpha = 255;
        e.Binding = new OpenBinding { Key = "k", Sub = string.Empty, Min = 0, Max = 100 };
        var doc = new OpenThemeDocument
        {
            SchemaVersion = "1.0", Name = "t", Author = "t",
            Canvas = new OpenCanvas { Width = 300, Height = 300 },
            Background = "#000000", RefreshMs = 1000,
            Elements = new OpenElement[] { e },
            Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
            Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
        };
        Bgra32Image f = new OpenThemeRenderer(new NoDecoder()).Render(doc, new NoData(), new DateTime(2026, 1, 1));
        Assert.Equal(Red, f.GetPixel(50, 43)); // rotated head centre
        Assert.Equal(Red, f.GetPixel(58, 43)); // dot-only (overflow) pixel, rotated
        Assert.Equal(0xFF000000u, f.GetPixel(60, 26)); // unrotated dot position is empty
        Assert.Equal(0xFF000000u, f.GetPixel(60, 34));
    }
}
