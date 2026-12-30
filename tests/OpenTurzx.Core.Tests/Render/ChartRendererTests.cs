// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// T441: chart keeps History+1 samples (original queue holds queueLen+1) so
// History=48, columnWidth 5 spans exactly the 240px box. Measures drawn alpha extents.
public class ChartRendererTests
{
    private const string NoColour = "#00000000";

    private static OpenChartElement Chart(int x, string side, int? history, bool fill, bool line) => new()
    {
        Kind = "chart", Id = "c", Title = string.Empty, X = x, Y = 431, Visible = true, Alpha = 255, Rotation = 0,
        Width = 240, Height = 32, ColumnWidth = 5, Scale = 0.32, NewestSide = side,
        LineColor = line ? "#00FFFF" : NoColour, FillColor = fill ? "#7F00D2D2" : NoColour,
        BorderColor = NoColour, LineWidth = line ? 1 : 0, BorderWidth = 0,
        Binding = history is null ? null : new OpenBinding
        {
            Key = "k", Sub = string.Empty, Min = 0, Max = 100, History = history.Value,
        },
    };

    private static double[] Flat(int n) => Enumerable.Repeat(50.0, n).ToArray();

    private static (int Min, int Max) Extent(OpenChartElement e, IReadOnlyList<double> h)
    {
        Bgra32Image img = ChartRenderer.Draw(e, h, 1920, 480);
        int min = int.MaxValue, max = -1;
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
                if ((img.Pixels[y * img.Width + x] >> 24) != 0) { min = System.Math.Min(min, x); max = System.Math.Max(max, x); }
        return (min, max);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Right_512_samples_history48_spans_full_box(bool fill, bool line)
    {
        (int min, int max) = Extent(Chart(480, "right", 48, fill, line), Flat(512));
        Assert.InRange(min, 480, 481);
        Assert.Equal(719, max);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Left_512_samples_history48_spans_full_box(bool fill, bool line)
    {
        (int min, int max) = Extent(Chart(1200, "left", 48, fill, line), Flat(512));
        Assert.Equal(1200, min);
        Assert.Equal(1439, max);
    }

    [Fact]
    public void History10_with_512_supplied_auto_spans_full_box()
    {
        (int min, int max) = Extent(Chart(480, "right", 10, true, false), Flat(512));
        Assert.InRange(min, 480, 481);
        Assert.Equal(719, max);
    }

    [Fact]
    public void NonMultiple_width_and_columnWidth_spans_full_box_without_gap()
    {
        var e = Chart(480, "right", 40, true, true);
        e.Width = 344;
        e.ColumnWidth = 10; // 344 / 10 = 34.4 -> ceil 35 steps (350px), clipped to 480..823
        (int min, int max) = Extent(e, Flat(512));
        Assert.InRange(min, 480, 481);
        Assert.Equal(480 + 344 - 1, max);
    }

    [Fact]
    public void Ten_samples_history48_right_starts_at_675()
    {
        (int min, _) = Extent(Chart(480, "right", 48, true, false), Flat(10));
        Assert.InRange(min, 675, 676);
        (int lmin, _) = Extent(Chart(480, "right", 48, false, true), Flat(10));
        Assert.True(lmin >= 674, $"line min {lmin}");
    }

    [Fact]
    public void Ten_samples_history48_left_ends_at_1245()
    {
        (_, int max) = Extent(Chart(1200, "left", 48, true, false), Flat(10));
        Assert.InRange(max, 1244, 1245);
    }

    [Fact]
    public void Exactly_49_supplied_spans_full_48_supplied_spans_235()
    {
        (int min49, _) = Extent(Chart(480, "right", 48, true, false), Flat(49));
        (int min48, _) = Extent(Chart(480, "right", 48, true, false), Flat(48));
        Assert.InRange(min49, 480, 481);
        Assert.InRange(min48, 485, 486);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Empty_or_single_sample_draws_nothing(int n)
    {
        (int min, int max) = Extent(Chart(480, "right", 48, true, true), Flat(n));
        Assert.Equal((int.MaxValue, -1), (min, max));
    }

    [Fact]
    public void History0_counts_one_sample_draws_nothing()
    {
        (int min, int max) = Extent(Chart(480, "right", 0, true, true), Flat(512));
        Assert.Equal((int.MaxValue, -1), (min, max));
    }

    [Fact]
    public void Null_binding_uses_history_count_without_plus_one()
    {
        (int min, _) = Extent(Chart(480, "right", null, true, false), Flat(10));
        Assert.InRange(min, 675, 676);
    }
}
