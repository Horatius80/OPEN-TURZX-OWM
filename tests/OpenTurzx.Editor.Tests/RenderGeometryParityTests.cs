// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Editor.Tests;

// S11 P02: the editor box is the renderer's box (one implementation), text measured through the same seam.
public sealed class RenderGeometryParityTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 10, 0, 0);
    private const string Font = "\"font\":{\"family\":\"Arial\",\"fallback\":[],\"size\":{0},\"bold\":false,\"letterSpacing\":0,\"align\":\"{1}\",\"color\":\"#FFFFFFFF\"}";

    private static string F(int size, string align) => Font.Replace("{0}", size.ToString()).Replace("{1}", align);

    private static string Json(string kind, int rot) => kind switch
    {
        "label" => $$"""{"kind":"label","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"text":"Hello","width":0,{{F(14, "left")}} }""",
        "label-center-w" => $$"""{"kind":"label","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"text":"Hello","width":50,{{F(14, "center")}} }""",
        "label-right-w" => $$"""{"kind":"label","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"text":"Hi","width":50,{{F(20, "right")}} }""",
        "datetime" => $$"""{"kind":"datetime","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"pattern":"HH:mm","width":0,{{F(18, "left")}} }""",
        "weather" => $$"""{"kind":"weather","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"field":"text","width":0,{{F(16, "left")}} }""",
        "bar-ltr" => $$"""{"kind":"bar","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"direction":"ltr","length":40,"thickness":6,"binding":{"key":"k","min":0,"max":1} }""",
        "bar-ttb" => $$"""{"kind":"bar","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"direction":"ttb","length":40,"thickness":6,"binding":{"key":"k","min":0,"max":1} }""",
        "ring" => $$"""{"kind":"ring","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"diameter":30,"binding":{"key":"k","min":0,"max":1} }""",
        "chart" => $$"""{"kind":"chart","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"width":50,"height":20,"binding":{"key":"k","min":0,"max":1} }""",
        "image" => $$"""{"kind":"image","id":"e","title":"t","x":10,"y":12,"visible":true,"rotation":{{rot}},"source":"a.png","width":25,"height":15}""",
        _ => throw new ArgumentException(kind),
    };

    // Size depends on text, size and nothing else; solid white block.
    private sealed class SizedRasterizer : ITextRasterizer
    {
        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            int w = (int)Math.Round(text.Length * sizePx * 0.55), h = (int)Math.Round(sizePx * 1.3);
            var px = new uint[w * h];
            Array.Fill(px, 0xFFFFFFFFu);
            return new Bgra32Image(w, h, px);
        }
    }

    private sealed class Data : IRenderData
    {
        public double? GetValue(string key) => 0.5;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("label", 0)]
    [InlineData("label", 30)]
    [InlineData("label-center-w", 0)]
    [InlineData("label-center-w", 30)]
    [InlineData("label-right-w", 0)]
    [InlineData("label-right-w", 45)]
    [InlineData("datetime", 0)]
    [InlineData("datetime", 90)]
    [InlineData("weather", 0)]
    [InlineData("weather", 30)]
    [InlineData("bar-ltr", 0)]
    [InlineData("bar-ltr", 30)]
    [InlineData("bar-ttb", 0)]
    [InlineData("ring", 0)]
    [InlineData("ring", 30)]
    [InlineData("chart", 0)]
    [InlineData("chart", 30)]
    [InlineData("image", 0)]
    [InlineData("image", 30)]
    public void EditorBoxEqualsRendererBox(string kind, int rotation)
    {
        OpenThemeDocument model = GeometryKit.Doc(new FakeClock(), 64, 64, Json(kind, rotation)).Model;
        OpenElement e = model.Elements[0];
        var text = new SizedRasterizer();
        var ctx = new RenderGeometryContext(text, new Data(), Now);

        (double w, double h) = ElementGeometry.BoxSize(e, ctx);
        (double ox, double oy) = ElementGeometry.Origin(e, ctx);

        (double ew, double eh, double ex) = kind switch
        {
            "label" => T("Hello", 14, 10 + 2),
            "label-center-w" => T("Hello", 14, 10 + (50 - (int)Expect("Hello", 14).W) / 2),
            "label-right-w" => T("Hi", 20, 10 + 50 - (int)Expect("Hi", 20).W),
            "datetime" => T("10:00", 18, 10 + 3),
            "weather" => T("--", 16, 10 + 3),
            "bar-ltr" => (40.0, 6.0, 10.0),
            "bar-ttb" => (6.0, 40.0, 10.0),
            "ring" => (30.0, 30.0, 10.0),
            "chart" => (50.0, 20.0, 10.0),
            _ => (25.0, 15.0, 10.0),
        };

        Assert.Equal(ew, w);
        Assert.Equal(eh, h);
        Assert.Equal(ex, ox);
        Assert.Equal(12.0, oy);

        // Rotation turns about the box centre (S03 3.3): rotated bounds centre == box centre.
        var b = ElementGeometry.Bounds(e, ctx);
        Assert.Equal(ox + w / 2, (b.Left + b.Right) / 2, 6);
        Assert.Equal(oy + h / 2, (b.Top + b.Bottom) / 2, 6);
    }

    [Theory]
    [InlineData("label")]
    [InlineData("label-center-w")]
    [InlineData("label-right-w")]
    [InlineData("datetime")]
    public void TextBoxMatchesRenderedPixels(string kind)
    {
        OpenThemeDocument model = EditorTestKit.LoadTheme(Json(kind, 0));
        OpenElement e = model.Elements[0];
        var ctx = new RenderGeometryContext(new SizedRasterizer(), new Data(), Now);
        Bgra32Image frame = new OpenThemeRenderer(new NoImages(), ctx.Text).Render(model, ctx.Data!, Now);

        uint bg = frame.Pixels[0];
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
                if (frame.GetPixel(x, y) != bg)
                {
                    minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                }

        (double w, double h) = ElementGeometry.BoxSize(e, ctx);
        (double ox, double oy) = ElementGeometry.Origin(e, ctx);
        Assert.Equal((double)minX, ox);
        Assert.Equal((double)minY, oy);
        Assert.Equal((double)(maxX - minX + 1), w);
        Assert.Equal((double)(maxY - minY + 1), h);
    }

    [Theory]
    [InlineData("left", 21, 4)]
    [InlineData("right", 21, -4)]
    [InlineData("center", 29, 0)]
    [InlineData("left", 0, 0)]
    [InlineData("left", -5, 0)]
    [InlineData("left", 24, 4)]
    [InlineData("left", 29, 5)]
    [InlineData("left", 1, 0)]
    [InlineData("left", 3, 1)]
    [InlineData("left", 5, 1)]
    [InlineData("other", 21, 4)]
    public void TextInsetFollowsFontSize(string align, int size, int expected) =>
        Assert.Equal(expected, RenderGeometry.TextInset(align, size));

    [Fact]
    public void TextInsetHugeSizeDoesNotOverflow() =>
        Assert.True(RenderGeometry.TextInset("left", int.MaxValue) > 0);

    [Theory]
    [InlineData("left", 100, 0, 50, 21, 104)]
    [InlineData("right", 1560, 0, 100, 29, 1455)]
    [InlineData("right", 260, 0, 85, 29, 170)]
    [InlineData("left", 1590, 0, 139, 24, 1594)]
    [InlineData("center", 100, 0, 50, 29, 75)]
    [InlineData("right", 10, 50, 30, 20, 30)]
    [InlineData("left", 10, 50, 30, 20, 10)]
    [InlineData("center", 10, 50, 30, 20, 20)]
    [InlineData("left", 100, 0, 50, 0, 100)]
    [InlineData("left", 100, 0, 50, -3, 100)]
    [InlineData("left", -10, 0, 0, 21, -6)]
    public void TextOriginXAppliesInsetOnlyWithoutWidth(string align, int x, int width, int imageWidth, int size, int expected) =>
        Assert.Equal(expected, RenderGeometry.TextOriginX(align, x, width, imageWidth, size));

    [Fact]
    public void TextOriginXDefaultFontSizeKeepsOldBehaviour() =>
        Assert.Equal(100, RenderGeometry.TextOriginX("left", 100, 0, 50));

    private static (double W, double H) Expect(string text, int size) =>
        ((int)Math.Round(text.Length * size * 0.55), (int)Math.Round(size * 1.3));

    private static (double, double, double) T(string text, int size, double x) => (Expect(text, size).W, Expect(text, size).H, x);
}
