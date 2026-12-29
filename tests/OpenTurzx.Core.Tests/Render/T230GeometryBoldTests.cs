// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T230: RenderGeometry.Box passes OpenFont.Bold to the rasterizer 5-arg overload.
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class T230GeometryBoldTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Box_Label_Bold_IsPassedToFiveArgOverload(bool bold)
    {
        var rec = new BoldRecorder();
        RenderGeometry.Box(Label(bold), new RenderGeometryContext(rec, null, Now));
        Assert.Equal(bold, Assert.Single(rec.Bolds));
    }

    [Fact]
    public void Box_LegacyRasterizer_StillCalledViaFourArgFallback()
    {
        var rec = new LegacyRecorder();
        RenderGeometry.Box(Label(true), new RenderGeometryContext(rec, null, Now));
        Assert.Equal("Static", Assert.Single(rec.Texts));
    }

    private static OpenLabelElement Label(bool bold) => new()
    {
        Kind = "label",
        Id = "lbl",
        Title = string.Empty,
        X = 0,
        Y = 0,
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
            Bold = bold,
            LetterSpacing = 0,
            Align = "left",
            Color = "#FFFFFF",
            Gradient = null,
        },
    };

    private sealed class BoldRecorder : ITextRasterizer
    {
        public List<bool> Bolds { get; } = new();

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => null;

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb, bool bold)
        {
            Bolds.Add(bold);
            return null;
        }
    }

    private sealed class LegacyRecorder : ITextRasterizer
    {
        public List<string> Texts { get; } = new();

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            Texts.Add(text);
            return null;
        }
    }
}
