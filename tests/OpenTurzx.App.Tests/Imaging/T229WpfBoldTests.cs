// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T229: WpfTextRasterizer honours the bold flag of ITextRasterizer.Draw.
[Collection("Views")]
public class T229WpfBoldTests
{
    private static long AlphaSum(Bgra32Image img) => img.Pixels.Sum(p => (long)(p >> 24));

    [Fact]
    public void Bold_Draw_HasMoreAlphaThanRegular()
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer rast = r;
        var bold = rast.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFF, true);
        var regular = rast.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFF, false);
        Assert.NotNull(bold);
        Assert.NotNull(regular);
        Assert.True(AlphaSum(bold!) > AlphaSum(regular!));
    }

    [Fact]
    public void FourArgDraw_EqualsNonBold()
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer rast = r;
        var four = rast.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFF);
        var five = rast.Draw("Hi", "Segoe UI", 24, 0xFFFFFFFF, false);
        Assert.NotNull(four);
        Assert.NotNull(five);
        Assert.Equal(five!.Width, four!.Width);
        Assert.Equal(five.Height, four.Height);
        Assert.Equal(five.Pixels, four.Pixels);
    }
}
