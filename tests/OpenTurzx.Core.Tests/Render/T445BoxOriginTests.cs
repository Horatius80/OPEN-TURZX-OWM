// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T445: RenderGeometry.Box top = element Y + Bgra32Image.OriginY.
using System;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class T445BoxOriginTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);

    [Theory]
    [InlineData(-1, 9)]
    [InlineData(0, 10)]
    public void Box_Label_TopIsYPlusOriginY(int originY, int expectedY)
    {
        var px = new uint[4 * 3];
        var img = new Bgra32Image(4, 3, px) { OriginY = originY };
        var box = RenderGeometry.Box(Label(), new RenderGeometryContext(new Fake(img), null, Now));
        Assert.Equal(expectedY, box.Y);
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

    private sealed class Fake : ITextRasterizer
    {
        private readonly Bgra32Image _img;

        public Fake(Bgra32Image img) => _img = img;

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => _img;

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb, bool bold) => _img;
    }
}
