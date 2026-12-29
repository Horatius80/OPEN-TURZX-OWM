// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T226: live label path resolves text keys (cpu.model/gpu.model) via IRenderData.GetText.
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class T226LiveTextKeyTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);

    [Fact]
    public void LiveLabel_CpuModel_DrawsModelString()
    {
        Assert.Equal("AMD Ryzen 7 5800X", Drawn("cpu.model", string.Empty, new TextData(("cpu.model", "AMD Ryzen 7 5800X"))));
    }

    [Theory]
    [InlineData("cpu.model", "AMD Ryzen 7 5800X")]
    [InlineData("CPUMODEL", "AMD Ryzen 7 5800X")]
    [InlineData("gpu.model", "NVIDIA RTX 3070")]
    [InlineData("GPUMODEL", "NVIDIA RTX 3070")]
    public void LiveLabel_TextKeys_DrawMappedString(string key, string text)
    {
        Assert.Equal(text, Drawn(key, string.Empty, new TextData((key, text))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void LiveLabel_TextKeyWithoutString_DrawsPlaceholder(string? text)
    {
        Assert.Equal("--", Drawn("cpu.model", string.Empty, new TextData(("cpu.model", text))));
    }

    [Fact]
    public void LiveLabel_DataWithoutGetText_DrawsPlaceholder()
    {
        Assert.Equal("--", Drawn("cpu.model", string.Empty, new NumData(88)));
    }

    [Fact]
    public void FormatBindingText_NullData_TextKey_ReturnsPlaceholder()
    {
        var b = new OpenBinding { Key = "cpu.model", Sub = string.Empty };
        Assert.Equal("--", RenderGeometry.FormatBindingText(null, b, NetUnitMode.Bytes));
    }

    [Fact]
    public void LiveLabel_TextKeyWithSub_AsksGetTextWithKeyPipeSub()
    {
        Assert.Equal("Core0", Drawn("cpu.model", "0", new TextData(("cpu.model|0", "Core0"))));
    }

    [Fact]
    public void LiveLabel_MatchesTextOf()
    {
        var data = new TextData(("gpu.model", "NVIDIA RTX 3070"));
        var label = Label("gpu.model", string.Empty);
        var ctx = new RenderGeometryContext(null, data, Now);
        Assert.Equal(RenderGeometry.TextOf(label, ctx), Drawn("gpu.model", string.Empty, data));
    }

    [Fact]
    public void LiveLabel_NumericKey_Unchanged()
    {
        Assert.Equal("88", Drawn("cpu.load", string.Empty, new NumData(88)));
    }

    [Fact]
    public void LiveLabel_WithoutBinding_KeepsLabelText()
    {
        var label = Label("cpu.model", string.Empty);
        label.Binding = null;
        label.Text = "Static";
        Assert.Equal("Static", Render(label, new TextData(("cpu.model", "X"))));
    }

    private static string Drawn(string key, string sub, IRenderData data) => Render(Label(key, sub), data);

    private static string Render(OpenLabelElement label, IRenderData data)
    {
        var rec = new Recorder();
        new OpenThemeRenderer(new NoImages(), rec).Render(DocWith(label), data, Now);
        return Assert.Single(rec.Texts);
    }

    private static OpenLabelElement Label(string key, string sub) => new()
    {
        Kind = "label",
        Id = "lbl",
        Title = string.Empty,
        X = 0,
        Y = 0,
        Visible = true,
        Rotation = 0,
        Alpha = 255,
        Binding = new OpenBinding { Key = key, Sub = sub },
        Text = string.Empty,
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
        Name = "T226",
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

    private sealed class NumData : IRenderData
    {
        private readonly double _v;
        public NumData(double v) => _v = v;
        public double? GetValue(string key) => _v;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private sealed class TextData : IRenderData
    {
        private readonly Dictionary<string, string?> _texts;
        public TextData(params (string Key, string? Value)[] texts) => _texts = texts.ToDictionary(t => t.Key, t => t.Value);
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
        public string? GetText(string key) => _texts.TryGetValue(key, out var v) ? v : null;
    }
}
