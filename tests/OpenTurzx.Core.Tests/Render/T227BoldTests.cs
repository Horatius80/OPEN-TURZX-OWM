// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T227: OpenThemeRenderer passes OpenFont.Bold to the rasterizer 5-arg overload.
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class T227BoldTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Label_Bold_IsPassedToFiveArgOverload(bool bold)
    {
        var rec = new BoldRecorder();
        new OpenThemeRenderer(new NoImages(), rec).Render(DocWith(Label(bold)), new NoData(), Now);
        Assert.Equal(bold, Assert.Single(rec.Bolds));
    }

    [Fact]
    public void LegacyRasterizer_BoldLabel_StillCalledViaFourArgFallback()
    {
        var rec = new LegacyRecorder();
        new OpenThemeRenderer(new NoImages(), rec).Render(DocWith(Label(true)), new NoData(), Now);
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

    private static OpenThemeDocument DocWith(OpenLabelElement label) => new()
    {
        SchemaVersion = "1.0",
        Name = "T227",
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
