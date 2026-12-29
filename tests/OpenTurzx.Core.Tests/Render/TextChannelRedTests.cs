// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S15 6.9 B2 text channel (RED): text-valued data (cpu.model, weather.text) reaches labels through IRenderData.GetText.
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class TextChannelRedTests
{
    private static readonly DateTime Now = new(2026, 11, 16, 10, 0, 0);

    [Fact]
    public void EngineRenderData_GetText_ReturnsOkStringReading()
    {
        using var engine = NewEngine(new FakeProvider("cpu.model", "AMD Ryzen 7 5800X"));
        IRenderData data = new EngineRenderData(engine);

        Assert.Equal("AMD Ryzen 7 5800X", data.GetText("cpu.model"));
    }

    [Fact]
    public void EngineRenderData_GetText_NullForNumericKey()
    {
        using var engine = NewEngine(new FakeProvider("cpu.load", 42.0));
        IRenderData data = new EngineRenderData(engine);

        Assert.Equal(42.0, data.GetValue("cpu.load"));
        Assert.Null(data.GetText("cpu.load"));
    }

    [Fact]
    public void EngineRenderData_GetValue_NullForTextKey()
    {
        using var engine = NewEngine(new FakeProvider("cpu.model", "AMD Ryzen 7 5800X"));
        IRenderData data = new EngineRenderData(engine);

        Assert.Null(data.GetValue("cpu.model"));
    }

    [Fact]
    public void TextOf_LabelBoundToCpuModel_ReturnsModelString()
    {
        var label = Label("m1", "cpu.model");
        var ctx = new RenderGeometryContext(null, new TextData(("cpu.model", "AMD Ryzen 7 5800X")), Now);

        Assert.Equal("AMD Ryzen 7 5800X", RenderGeometry.TextOf(label, ctx));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void TextOf_TextKeyWithoutString_DrawsPlaceholder(string? text)
    {
        var label = Label("m2", "cpu.model");
        var ctx = new RenderGeometryContext(null, new TextData(("cpu.model", text)), Now);

        Assert.Equal("--", RenderGeometry.TextOf(label, ctx));
    }

    // T508 (UD 2026-12-12, S07:25/106): no weather key/data -> weather.text empty; the label renders blank, not "--".
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void TextOf_WeatherTextKeyWithoutString_RendersBlank(string? text)
    {
        var label = Label("w2", "weather.text");
        var ctx = new RenderGeometryContext(null, new TextData(("weather.text", text)), Now);

        Assert.Equal(string.Empty, RenderGeometry.TextOf(label, ctx));
    }

    // T508 acceptance 2: other text channels with a missing value keep the "--" placeholder.
    [Theory]
    [InlineData("gpu.model")]
    [InlineData("ram.model")]
    public void TextOf_NonWeatherTextKeyWithoutString_KeepsPlaceholder(string key)
    {
        var label = Label("m3", key);
        var ctx = new RenderGeometryContext(null, new TextData((key, null)), Now);

        Assert.Equal("--", RenderGeometry.TextOf(label, ctx));
    }

    [Fact]
    public void OptionsRenderData_ForwardsGetText()
    {
        IRenderData session = new OptionsRenderData(
            new TextData(("cpu.model", "AMD Ryzen 7 5800X")),
            new FrameRenderOptions(HideData: false, Fahrenheit: false));

        Assert.Equal("AMD Ryzen 7 5800X", session.GetText("cpu.model"));
    }

    [Fact]
    public void TextOf_WeatherTextKey_ReachesLabel()
    {
        var label = Label("w1", "weather.text");
        var ctx = new RenderGeometryContext(null, new TextData(("weather.text", "Light rain")), Now);

        Assert.Equal("Light rain", RenderGeometry.TextOf(label, ctx));
    }

    private static TelemetryEngine NewEngine(ITelemetryProvider provider)
    {
        var engine = new TelemetryEngine(new Time(), new Immediate(), new[] { provider },
            new TelemetryEngineOptions(SafeMode: false));
        engine.SetDemand(new[] { new TelemetryBinding(provider.Keys[0].Key) });
        engine.Tick();
        return engine;
    }

    private static OpenLabelElement Label(string id, string key) => new()
    {
        Kind = "label",
        Id = id,
        Binding = new OpenBinding { Key = key, Sub = string.Empty },
        Text = string.Empty,
    };

    private sealed class FakeProvider : ITelemetryProvider
    {
        private readonly object? _value;
        private readonly string _key;
        public FakeProvider(string key, object? value) { _key = key; _value = value; }
        public string Id => "RED-FAKE";
        public IReadOnlyList<ProviderKey> Keys => new[] { new ProviderKey(_key, 0) };
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public ProbeResult Probe() => new(true, string.Empty);
        public void Init() { }
        public object? Read(string key, string sub) => _value;
        public void Dispose() { }
    }

    private sealed class Time : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class Immediate : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub)
        {
            try { return new Done(provider.Read(key, sub), null); }
            catch (Exception e) { return new Done(null, e); }
        }

        private sealed class Done : IReadTicket
        {
            public Done(object? value, Exception? fault) { Value = value; Fault = fault; }
            public bool IsCompleted => true;
            public object? Value { get; }
            public Exception? Fault { get; }
        }
    }

    // Text-only fake: numeric lookups return null; text lookups return the mapped string (null/empty allowed).
    private sealed class TextData : IRenderData
    {
        private readonly Dictionary<string, string?> _texts;
        public TextData(params (string Key, string? Value)[] texts) => _texts = texts.ToDictionary(t => t.Key, t => t.Value);
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
        public string? GetText(string key) => _texts.TryGetValue(key, out var v) ? v : null;
    }
}
