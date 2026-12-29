// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T297: OpenThemeRenderer.CultureSource drives DateTime element day/month names.
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class OpenThemeRendererCultureTests
{
    private static readonly DateTime Saturday = new(2026, 11, 14, 12, 0, 0);

    [Theory]
    [InlineData(true, "Saturday")]
    [InlineData(false, "sobota")]
    public void DateTime_Dddd_UsesCultureSourceElseCurrentCulture(bool withSource, string expected)
    {
        CultureInfo prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("cs-CZ");
            var rec = new Recorder();
            var r = new OpenThemeRenderer(new NoImages(), rec)
            {
                CultureSource = withSource ? () => CultureInfo.GetCultureInfo("en-US") : null,
            };
            r.Render(DocWith(), new NoData(), Saturday);
            Assert.Equal(expected, Assert.Single(rec.Texts));
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    private static OpenThemeDocument DocWith() => new()
    {
        SchemaVersion = "1.0",
        Name = "T297",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 64, Height = 64 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = new OpenElement[]
        {
            new OpenDateTimeElement
            {
                Kind = "datetime", Id = "dt", Title = string.Empty, X = 0, Y = 0, Visible = true, Rotation = 0, Alpha = 255, Binding = null,
                Pattern = "dddd", Width = 0,
                Font = new OpenFont
                {
                    Family = "Segoe UI", Fallback = Array.Empty<string>(), FontAsset = null, Size = 24, Bold = false,
                    LetterSpacing = 0, Align = "left", Color = "#FFFFFF", Gradient = null,
                },
            },
        },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private sealed class Recorder : ITextRasterizer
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
