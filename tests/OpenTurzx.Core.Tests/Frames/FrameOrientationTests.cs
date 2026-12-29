// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S02 sec 2.2a (canvas -> panel buffer rule, T-ROT1..6), S01 sec A1 (dev2 flag), S01 sec A8 (model table).
// Pure functions, synthetic bitmaps, no hardware.
public class FrameOrientationTests
{
    private const uint Tl = 0xFFFF0000u; // top-left: red
    private const uint Tr = 0xFF00FF00u; // top-right: green
    private const uint Bl = 0xFF0000FFu; // bottom-left: blue
    private const uint Br = 0xFFFFFF00u; // bottom-right: yellow
    private const uint Fill = 0xFF000000u;

    // (name, buffer W, buffer H) from S01 A8
    private static readonly (string Name, int W, int H)[] NonSquare =
    {
        ("5inch", 800, 480),
        ("88inch", 480, 1920),
        ("46inch", 320, 960),
        ("68inch", 1080, 2320),
        ("3.38 inch", 180, 640),
        ("4.3 inch", 480, 272),
        ("35inchO", 480, 320),
    };

    private static readonly (string Name, int W, int H)[] Square =
    {
        ("4inch", 720, 720),
        ("G-GEAR aio", 320, 320),
    };

    private static Bgra32Image Canvas(int w, int h)
    {
        uint[] px = new uint[w * h];
        System.Array.Fill(px, Fill);
        px[0] = Tl;
        px[w - 1] = Tr;
        px[(h - 1) * w] = Bl;
        px[(h * w) - 1] = Br;
        return new Bgra32Image(w, h, px);
    }

    private static uint At(Bgra32Image img, int x, int y) => img.Pixels[(y * img.Width) + x];

    // Clockwise mapping of source pixel (x,y) in a w x h image to its position after a total rotation.
    private static (int X, int Y) Map(int x, int y, int w, int h, int total) => total switch
    {
        0 => (x, y),
        90 => (h - 1 - y, x),
        180 => (w - 1 - x, h - 1 - y),
        270 => (y, w - 1 - x),
        _ => throw new System.ArgumentOutOfRangeException(nameof(total)),
    };

    // Checks output size and that all four corner colours of src land on the mapped corners of dst.
    private static void AssertCornersMapped(Bgra32Image src, Bgra32Image dst, int total)
    {
        int w = src.Width, h = src.Height;
        bool swapped = total == 90 || total == 270;
        Assert.Equal(swapped ? h : w, dst.Width);
        Assert.Equal(swapped ? w : h, dst.Height);

        (int X, int Y, uint Color)[] corners =
        {
            (0, 0, Tl),
            (w - 1, 0, Tr),
            (0, h - 1, Bl),
            (w - 1, h - 1, Br),
        };
        foreach (var (x, y, color) in corners)
        {
            (int dx, int dy) = Map(x, y, w, h, total);
            Assert.Equal(color, At(dst, dx, dy));
        }
    }

    private static (int W, int H) RealCanvas(string kind, int bw, int bh) => kind switch
    {
        "landscape" => (System.Math.Max(bw, bh), System.Math.Min(bw, bh)),
        "portrait" => (System.Math.Min(bw, bh), System.Math.Max(bw, bh)),
        _ => (bw, bh),
    };

    private static (int W, int H) SmallCanvas(string kind) => kind switch
    {
        "landscape" => (8, 2),
        "portrait" => (2, 8),
        _ => (4, 4),
    };

    public static IEnumerable<object[]> RotationRows()
    {
        foreach (var (name, w, h) in NonSquare)
        {
            foreach (string canvas in new[] { "landscape", "portrait" })
            {
                foreach (int u in new[] { 0, 180 })
                {
                    bool panelLandscape = w > h;
                    bool canvasLandscape = canvas == "landscape";
                    int m = canvasLandscape != panelLandscape ? 90 : 0;
                    yield return new object[] { name, w, h, canvas, u, (m + u) % 360 };
                }
            }
        }

        foreach (var (name, w, h) in Square)
        {
            foreach (int u in new[] { 0, 90, 180, 270 })
            {
                yield return new object[] { name, w, h, "square", u, u };
            }
        }
    }

    // T-ROT1: table-driven over S01 A8 models x canvas orientation x u (square: 0/90/180/270).
    [Theory]
    [MemberData(nameof(RotationRows))]
    public void T_ROT1_TotalRotation_OutputSize_And_Corners_Follow_Rule(
        string model, int bw, int bh, string canvasKind, int u, int expectedTotal)
    {
        var (cw, ch) = RealCanvas(canvasKind, bw, bh);
        FrameOrientationResult r = FrameOrientation.Resolve(model, cw, ch, u, dev2Reply: false);
        Assert.Equal(expectedTotal, r.TotalRotation);
        Assert.Equal(bw, r.OutWidth);
        Assert.Equal(bh, r.OutHeight);
        Assert.False(r.Warning);

        var (sw, sh) = SmallCanvas(canvasKind);
        Bgra32Image small = Canvas(sw, sh);
        Bgra32Image dst = FrameOrientation.Apply(small, model, u, dev2Reply: false);
        AssertCornersMapped(small, dst, expectedTotal);
    }

    // T-ROT2: 88inch 1920x480 landscape theme, u=0 -> 90 CW into 480x1920; canvas (0,0) -> buffer (479,0).
    [Fact]
    public void T_ROT2_88inch_Landscape_Theme_U0_Turns_90_Cw_TopLeft_To_479_0()
    {
        FrameOrientationResult r = FrameOrientation.Resolve("88inch", 1920, 480, 0, dev2Reply: false);
        Assert.Equal(90, r.TotalRotation);
        Assert.Equal(480, r.OutWidth);
        Assert.Equal(1920, r.OutHeight);

        Bgra32Image canvas = Canvas(1920, 480);
        Bgra32Image dst = FrameOrientation.Apply(canvas, "88inch", 0, dev2Reply: false);
        Assert.Equal(Tl, At(dst, 479, 0));
        AssertCornersMapped(canvas, dst, 90);
    }

    // T-ROT2 (u=180 branch): same theme, u=180 -> 270 CW; canvas (0,0) -> buffer (0,1919).
    [Fact]
    public void T_ROT2_88inch_Landscape_Theme_U180_Turns_270_Cw_TopLeft_To_0_1919()
    {
        FrameOrientationResult r = FrameOrientation.Resolve("88inch", 1920, 480, 180, dev2Reply: false);
        Assert.Equal(270, r.TotalRotation);
        Assert.Equal(480, r.OutWidth);
        Assert.Equal(1920, r.OutHeight);

        Bgra32Image canvas = Canvas(1920, 480);
        Bgra32Image dst = FrameOrientation.Apply(canvas, "88inch", 180, dev2Reply: false);
        Assert.Equal(Tl, At(dst, 0, 1919));
        AssertCornersMapped(canvas, dst, 270);
    }

    // T-ROT3: dev2 reply swaps u 0 <-> 180 for wide-set panels only.
    [Fact]
    public void T_ROT3_Dev2_Reply_Swaps_U0_And_U180_On_Wide_Set_Panel()
    {
        Assert.Equal(270, FrameOrientation.Resolve("88inch", 1920, 480, 0, dev2Reply: true).TotalRotation);
        Assert.Equal(90, FrameOrientation.Resolve("88inch", 1920, 480, 180, dev2Reply: true).TotalRotation);
        Assert.Equal(180, FrameOrientation.Resolve("88inch", 480, 1920, 0, dev2Reply: true).TotalRotation);
        Assert.Equal(0, FrameOrientation.Resolve("88inch", 480, 1920, 180, dev2Reply: true).TotalRotation);
    }

    [Fact]
    public void T_ROT3_Dev2_Reply_Has_No_Effect_When_Wide_Gate_Is_Off()
    {
        Assert.Equal(0, FrameOrientation.Resolve("5inch", 800, 480, 0, dev2Reply: true).TotalRotation);
        Assert.Equal(180, FrameOrientation.Resolve("5inch", 800, 480, 180, dev2Reply: true).TotalRotation);
    }

    // T-ROT4: portrait canvas on portrait buffer -> identity at u=0, 180 at u=180.
    [Fact]
    public void T_ROT4_Portrait_Canvas_On_88inch_U0_Is_Identity()
    {
        FrameOrientationResult r = FrameOrientation.Resolve("88inch", 480, 1920, 0, dev2Reply: false);
        Assert.Equal(0, r.TotalRotation);
        Assert.Equal(480, r.OutWidth);
        Assert.Equal(1920, r.OutHeight);

        Bgra32Image small = Canvas(2, 8);
        Bgra32Image dst = FrameOrientation.Apply(small, "88inch", 0, dev2Reply: false);
        Assert.Equal(small.Pixels, dst.Pixels);
        AssertCornersMapped(small, dst, 0);
    }

    [Fact]
    public void T_ROT4_Portrait_Canvas_On_88inch_U180_Is_180()
    {
        FrameOrientationResult r = FrameOrientation.Resolve("88inch", 480, 1920, 180, dev2Reply: false);
        Assert.Equal(180, r.TotalRotation);
        Assert.Equal(480, r.OutWidth);
        Assert.Equal(1920, r.OutHeight);

        Bgra32Image small = Canvas(2, 8);
        Bgra32Image dst = FrameOrientation.Apply(small, "88inch", 180, dev2Reply: false);
        AssertCornersMapped(small, dst, 180);
    }

    // T-ROT5: non-square panel: u 90/270 is clamped to 0 or 180 (total is m or m+180, never m+90/m+270).
    [Theory]
    [InlineData(1920, 480, 90)]
    [InlineData(1920, 480, 270)]
    [InlineData(480, 1920, 90)]
    [InlineData(480, 1920, 270)]
    public void T_ROT5_NonSquare_Panel_Clamps_U_To_0_Or_180(int canvasW, int canvasH, int u)
    {
        int m = canvasW > canvasH ? 90 : 0;
        FrameOrientationResult r = FrameOrientation.Resolve("88inch", canvasW, canvasH, u, dev2Reply: false);
        Assert.Contains(r.TotalRotation, new[] { m, (m + 180) % 360 });
        Assert.False(r.Warning);
    }

    // T-ROT6: unknown model -> identity, canvas size used as native, warning flag set.
    [Fact]
    public void T_ROT6_Unknown_Model_Is_Identity_With_Warning()
    {
        FrameOrientationResult r = FrameOrientation.Resolve("NoSuchPanel", 800, 600, 90, dev2Reply: false);
        Assert.Equal(0, r.TotalRotation);
        Assert.Equal(800, r.OutWidth);
        Assert.Equal(600, r.OutHeight);
        Assert.True(r.Warning);

        Bgra32Image small = Canvas(8, 2);
        Bgra32Image dst = FrameOrientation.Apply(small, "NoSuchPanel", 90, dev2Reply: false);
        Assert.Equal(8, dst.Width);
        Assert.Equal(2, dst.Height);
        Assert.Equal(small.Pixels, dst.Pixels);
    }

    [Fact]
    public void T_ROT6_Known_Model_Has_No_Warning()
    {
        Assert.False(FrameOrientation.Resolve("88inch", 1920, 480, 0, dev2Reply: false).Warning);
    }
}
