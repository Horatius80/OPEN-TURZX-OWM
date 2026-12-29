// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.Render;
using Xunit;
using Gdi = System.Drawing;

namespace OpenTurzx.App.Tests.Imaging;

// T855: DrawAnchored of WpfTextRasterizer matches a plain GDI+ anti-aliased DrawString.
[Collection("Views")]
public class T855GdiAnchoredTextTests
{
    private const int RefWidth = 600, RefHeight = 200, AnchorX = 300, AnchorY = 50;
    private const uint White = 0xFFFFFFFF;

    [Theory]
    [InlineData("GPU FREQUENCY", 21, 64f / 3, false, "left")]
    [InlineData("GPU FREQUENCY", 21, 64f / 3, false, "center")]
    [InlineData("GPU FREQUENCY", 21, 64f / 3, false, "right")]
    [InlineData("2020-12-31", 29, 88f / 3, true, "left")]
    [InlineData("1888R", 32, 32f, false, "left")]
    [InlineData("GPU FREQUENCY", 22, 22f, false, "left")]
    public void DrawAnchored_MatchesGdiReference(string text, int sizePx, float refSize, bool bold, string align)
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer rast = r;

        Bgra32Image? layer = rast.DrawAnchored(text, "Arial", sizePx, White, bold, align);

        Assert.NotNull(layer);
        byte[] expected = Reference(text, refSize, bold, align);
        byte[] actual = OverBlack(layer!);
        int max = 0;
        for (int i = 0; i < expected.Length; i++) max = Math.Max(max, Math.Abs(expected[i] - actual[i]));
        Assert.InRange(max, 0, 2);
    }

    [Fact]
    public void DrawAnchored_UnknownFamily_ReturnsNull()
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer rast = r;

        Assert.Null(rast.DrawAnchored("abc", "No Such Family T855", 21, White, false, "left"));
    }

    [Fact]
    public void DrawAnchored_Spaces_ReturnsTransparentLayer()
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer rast = r;

        Bgra32Image? layer = rast.DrawAnchored("   ", "Arial", 21, White, false, "left");

        Assert.NotNull(layer);
        Assert.All(layer!.Pixels, p => Assert.Equal(0u, p));
    }

    [Fact]
    public void DrawAnchored_AssetFont_IsDrawn()
    {
        var catalog = new WpfFontCatalog();
        Assert.True(catalog.TryLoadAsset("assets/t855.ttf", File.ReadAllBytes("C:/Windows/Fonts/arial.ttf"), out string family));
        using var r = new WpfTextRasterizer();
        ITextRasterizer rast = r;

        Bgra32Image? layer = rast.DrawAnchored("1888R", family, 32, White, false, "left");

        Assert.NotNull(layer);
        Assert.Contains(layer!.Pixels, p => (p >> 24) != 0);
    }

    [Fact]
    public void Draw_And_DrawAnchored_ShareOneWorker()
    {
        using var r = new WpfTextRasterizer();
        ITextRasterizer rast = r;
        int before = WpfTextRasterizer.ThreadsCreated;

        Assert.NotNull(rast.Draw("Hi", "Arial", 21, White));
        Assert.NotNull(rast.DrawAnchored("Hi", "Arial", 21, White, false, "left"));

        Assert.InRange(WpfTextRasterizer.ThreadsCreated - before, 0, 1);
    }

    // BGR bytes of white text drawn by plain GDI+ on opaque black.
    private static byte[] Reference(string text, float size, bool bold, string align)
    {
        using var bmp = new Gdi.Bitmap(RefWidth, RefHeight, Gdi.Imaging.PixelFormat.Format32bppArgb);
        bmp.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(bmp))
        using (var font = new Gdi.Font("Arial", size, bold ? Gdi.FontStyle.Bold : Gdi.FontStyle.Regular, Gdi.GraphicsUnit.Pixel))
        using (var format = new Gdi.StringFormat())
        {
            format.Alignment = align switch
            {
                "center" => Gdi.StringAlignment.Center,
                "right" => Gdi.StringAlignment.Far,
                _ => Gdi.StringAlignment.Near,
            };
            g.Clear(Gdi.Color.Black);
            g.TextRenderingHint = Gdi.Text.TextRenderingHint.AntiAlias;
            g.DrawString(text, font, Gdi.Brushes.White, AnchorX, AnchorY, format);
        }
        var result = new byte[RefWidth * RefHeight * 3];
        for (int y = 0; y < RefHeight; y++)
            for (int x = 0; x < RefWidth; x++)
            {
                Gdi.Color c = bmp.GetPixel(x, y);
                int i = (y * RefWidth + x) * 3;
                result[i] = c.B;
                result[i + 1] = c.G;
                result[i + 2] = c.R;
            }
        return result;
    }

    private static byte[] OverBlack(Bgra32Image layer)
    {
        var result = new byte[RefWidth * RefHeight * 3];
        for (int y = 0; y < layer.Height; y++)
            for (int x = 0; x < layer.Width; x++)
            {
                uint p = layer.GetPixel(x, y);
                uint a = p >> 24;
                if (a == 0) continue;
                int i = ((AnchorY + layer.OriginY + y) * RefWidth + AnchorX + layer.OriginX + x) * 3;
                for (int c = 0; c < 3; c++)
                    result[i + c] = (byte)((((p >> (8 * c)) & 0xFF) * a + 127) / 255);
            }
        return result;
    }
}
