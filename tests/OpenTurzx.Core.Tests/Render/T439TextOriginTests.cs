// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T439: text layer y = label y + Bgra32Image.OriginY.
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class T439TextOriginTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);

    [Theory]
    [InlineData(-1, 9)]
    [InlineData(0, 10)]
    public void Label_FirstInkRow_IsLabelYPlusOriginY(int originY, int expectedRow)
    {
        var px = new uint[4 * 3];
        Array.Fill(px, 0xFFFFFFFFu);
        var img = new Bgra32Image(4, 3, px) { OriginY = originY };
        Bgra32Image frame = new OpenThemeRenderer(new NoImages(), new Fake(img)).Render(DocWith(Label()), new NoData(), Now);
        int first = -1;
        for (int y = 0; y < frame.Height && first < 0; y++)
            for (int x = 0; x < frame.Width; x++)
                if ((frame.GetPixel(x, y) & 0x00FFFFFFu) != 0) { first = y; break; }
        Assert.Equal(expectedRow, first);
    }

    private static OpenLabelElement Label() => new()
    {
        Kind = "label",
        Id = "lbl",
        Title = string.Empty,
        X = 0,
        Y = 10,
        Visible = true,
        Rotation = 0,
        Alpha = 255,
        Binding = null,
        Text = "Static",
        Width = 0,
        Font = new OpenFont
        {
            Family = "Segoe UI",
            Fallback = Array.Empty<string>(),
            FontAsset = null,
            Size = 24,
            Bold = false,
            LetterSpacing = 0,
            Align = "left",
            Color = "#FFFFFF",
            Gradient = null,
        },
    };

    private static OpenThemeDocument DocWith(OpenLabelElement label) => new()
    {
        SchemaVersion = "1.0",
        Name = "T439",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 64, Height = 64 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = new OpenElement[] { label },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private sealed class Fake : ITextRasterizer
    {
        private readonly Bgra32Image _img;
        public Fake(Bgra32Image img) => _img = img;
        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => _img;
    }

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new InvalidOperationException("no images");
    }

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }
}
