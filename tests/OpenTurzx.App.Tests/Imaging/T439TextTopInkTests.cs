// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T439: ink rows above the bitmap top (WPF half-leading shifted by dy) must not be clipped; OriginY carries the overhang.
[Collection("Views")]
public class T439TextTopInkTests
{
    private const int RefPad = 100;
    private const string Text = "0123456789";

    private static (int Top, int Height) InkSpan(uint[] px, int w, int h)
    {
        int top = -1, bottom = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if ((px[y * w + x] >> 24) > 128)
                {
                    if (top < 0) top = y;
                    bottom = y;
                    break;
                }
        return (top, bottom - top + 1);
    }

    // Unclipped reference: same text drawn with a 100px top pad; returns ink span relative to the draw origin and dy.
    private static (int RefTop, int RefHeight, int Dy) Reference(string family, double size, bool bold)
    {
        var typeface = new Typeface(new FontFamily(family), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var gt), $"font '{family}' must be installed for T439");
        var ft = new FormattedText(Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.White, 1.0);
        ft.MaxLineCount = 1;
        int w = (int)Math.Ceiling(Math.Max(ft.WidthIncludingTrailingWhitespace, ft.Width));
        int h = (int)Math.Ceiling(ft.Height) + 2 * RefPad;
        int dy = (int)Math.Round(ft.Baseline - gt.Baseline * size, MidpointRounding.AwayFromZero);
        var dv = new DrawingVisual();
        TextOptions.SetTextFormattingMode(dv, TextFormattingMode.Ideal);
        using (var dc = dv.RenderOpen()) dc.DrawText(ft, new Point(0, RefPad));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var raw = new byte[w * 4 * h];
        rtb.CopyPixels(raw, w * 4, 0);
        var px = new uint[w * h];
        for (int i = 0; i < px.Length; i++) px[i] = (uint)raw[i * 4 + 3] << 24;
        var (top, height) = InkSpan(px, w, h);
        return (top - RefPad, height, dy);
    }

    private static Bgra32Image Draw(string family, double size, bool bold)
    {
        using var r = new WpfTextRasterizer();
        var img = ((ITextRasterizer)r).Draw(Text, family, size, 0xFFFFFFFF, bold);
        Assert.NotNull(img);
        return img!;
    }

    [Theory]
    [InlineData("Alien Encounters", 35.0, false, 25, -1)]
    [InlineData("Alien Encounters", 32.0, false, 22, 0)]
    [InlineData("Alien Encounters", 53.0, false, 37, 0)]
    [InlineData("Arial", 29.0, false, 21, 0)]
    public void Ink_is_complete_and_origin_carries_overhang(string family, double size, bool bold, int inkHeight, int originY)
    {
        var (refTop, refHeight, dy) = Reference(family, size, bold);
        Assert.Equal(inkHeight, refHeight);
        var img = Draw(family, size, bold);
        var (top, height) = InkSpan(img.Pixels, img.Width, img.Height);
        Assert.Equal(refHeight, height);
        Assert.Equal(originY, img.OriginY);
        Assert.Equal(refTop - dy, img.OriginY + top);
    }
}
