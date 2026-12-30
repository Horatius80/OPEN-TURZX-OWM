// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class RenderLoadingTests
{
    private sealed class FakeLogoDecoder : IImageDecoder
    {
        public int DecodeCount { get; private set; }
        public Bgra32Image Decode(string assetName, byte[] bytes)
        {
            DecodeCount++;
            Assert.NotEmpty(bytes);
            // Return a solid white 100x40 image to verify scaling and compositing.
            var img = new Bgra32Image(100, 40, new uint[100 * 40]);
            Array.Fill(img.Pixels, 0xFFFFFFFFu);
            return img;
        }
    }

    private sealed class FailingDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new InvalidOperationException("no decoder");
    }

    [Fact]
    public void EmbeddedLoadingLogoResource_ExistsAndIsPng()
    {
        using var s = typeof(OpenThemeRenderer).Assembly.GetManifestResourceStream("OpenTurzx.Core.Resources.loading-logo.png");
        Assert.NotNull(s);
        var header = new byte[8];
        int n = s!.Read(header, 0, header.Length);
        Assert.Equal(8, n);
        // PNG magic bytes: 89 50 4E 47 0D 0A 1A 0A
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, header);
    }

    [Theory]
    [InlineData(1920, 480, "NAČÍTÁM ...")]
    [InlineData(480, 1920, "LOADING ...")]
    [InlineData(800, 480, "LÄDT ...")]
    [InlineData(480, 320, "ЗАВАНТАЖЕННЯ ...")]
    public void RenderLoading_WithLogo_RendersCenteredLogoAcrossAspectRatios(int w, int h, string text)
    {
        var dec = new FakeLogoDecoder();
        var renderer = new OpenThemeRenderer(dec);

        var frame = renderer.RenderLoading(w, h, text);

        Assert.Equal(w, frame.Width);
        Assert.Equal(h, frame.Height);
        Assert.Equal(1, dec.DecodeCount);
        // Background corners must stay #0D1117 and center band must contain composited logo pixels.
        Assert.Equal(0xFF0D1117u, frame.Pixels[0]);
        Assert.Equal(0xFF0D1117u, frame.Pixels[frame.Pixels.Length - 1]);
        int nonBg = frame.Pixels.Count(p => p != 0xFF0D1117u);
        Assert.True(nonBg > 500, $"Expected visible scaled logo pixels on {w}x{h}, got {nonBg}");
    }

    [Fact]
    public void RenderLoading_DecoderThrows_FallsBackCleanlyWithoutThrowing()
    {
        var renderer = new OpenThemeRenderer(new FailingDecoder());
        var frame = renderer.RenderLoading(480, 320, "NAČÍTÁM ...");
        Assert.Equal(480, frame.Width);
        Assert.Equal(320, frame.Height);
    }

    [Theory]
    [InlineData(1920, 480, false)]
    [InlineData(480, 1920, true)]
    [InlineData(480, 320, false)]
    public void RenderStandby_RendersLogoClockAndDateAcrossResolutions(int w, int h, bool use12Hour)
    {
        var dec = new FakeLogoDecoder();
        var renderer = new OpenThemeRenderer(dec);
        var frame = renderer.RenderStandby(w, h, new DateTime(2026, 12, 30, 9, 15, 0), use12Hour, System.Globalization.CultureInfo.GetCultureInfo("cs-CZ"));

        Assert.Equal(w, frame.Width);
        Assert.Equal(h, frame.Height);
        Assert.Equal(0xFF0D1117u, frame.Pixels[0]);
        Assert.True(frame.Pixels.Count(p => p != 0xFF0D1117u) > 500);
    }
}
