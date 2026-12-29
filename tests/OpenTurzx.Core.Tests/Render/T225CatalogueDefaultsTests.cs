// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T225 (RED): label text bound to a catalogue key with null Unit/Decimals uses the catalogue default unit and decimals.
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class T225CatalogueDefaultsTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0);

    [Theory]
    [InlineData("cpu.temp", 88.0, "88\u00B0")]
    [InlineData("gpu.temp", 87.6, "88\u00B0")]
    [InlineData("disk.temp", 38.0, "38\u00B0")]
    [InlineData("CPUTEMP", 88.0, "88\u00B0")]
    [InlineData("cpu.voltage", 1.8, "1.80V")]
    [InlineData("gpu.voltage", 1.234, "1.23V")]
    [InlineData("cpu.fan", 1888.0, "1888R")]
    [InlineData("fan.case1", 850.0, "850R")]
    [InlineData("gpu.fan", 1500.0, "1500R")]
    [InlineData("gpu.clock", 2000.0, "2000M")]
    [InlineData("gpu.mem.used", 8888.0, "8888M")]
    [InlineData("ram.used", 8888.0, "8888M")]
    [InlineData("cpu.power", 200.0, "200W")]
    [InlineData("gpu.power", 200.0, "200W")]
    [InlineData("fps", 800.0, "800FPS")]
    [InlineData("cpu.load", 88.0, "88%")]
    [InlineData("Volume", 100.0, "100%")]
    [InlineData("audio.volume", 100.0, "100%")]
    [InlineData("cpu.temp", -0.4, "0\u00B0")]
    [InlineData("foo.bar", 5.5, "6")]
    [InlineData("weather.temp", 20.0, "20.0°C / °F")]
    public void TextOf_NullUnitNullDecimals_UsesCatalogueDefaults(string key, double value, string expected)
        => Assert.Equal(expected, Text(Label(key, null, null, true), value));

    [Fact]
    public void TextOf_Fahrenheit_ForcesDegreeF()
        => Assert.Equal("140\u00B0F", Text(Label("cpu.temp", null, null, true, fahrenheit: true), 60.0));

    [Fact]
    public void TextOf_ExplicitUnitAndDecimals_NotOverridden()
    {
        Assert.Equal("60\u00B0C", Text(Label("cpu.temp", "\u00B0C", 0, true), 60.0));
        Assert.Equal("1.8mV", Text(Label("cpu.voltage", "mV", 1, true), 1.8));
    }

    [Fact]
    public void TextOf_ExplicitEmptyUnit_MeansNoUnit()
        => Assert.Equal("88", Text(Label("cpu.load", "", null, true), 88.0));

    [Fact]
    public void TextOf_ShowUnitFalse_NoUnit()
        => Assert.Equal("88", Text(Label("cpu.temp", null, null, false), 88.0));

    [Fact]
    public void TextOf_ExplicitDecimals_WinOverCatalogue_UnitStillCatalogue()
    {
        Assert.Equal("1.8V", Text(Label("cpu.voltage", null, 1, true), 1.8));
        Assert.Equal("2V", Text(Label("cpu.voltage", null, 0, true), 1.8));
    }

    [Fact]
    public void TextOf_NetDownNullUnit_NetRatePathUnchanged()
        => Assert.Equal("1.5MiB/s", Text(Label("net.down", null, 1, true), 1536.0));

    [Fact]
    public void TextOf_NoValue_DoubleDash()
    {
        var label = Label("cpu.temp", null, null, true);
        Assert.Equal("--", RenderGeometry.TextOf(label, new RenderGeometryContext(null, new NumData(), Now)));
        Assert.Equal("--", RenderGeometry.TextOf(label, new RenderGeometryContext(null, null, Now)));
    }

    private static string? Text(OpenLabelElement label, double value)
    {
        var ctx = new RenderGeometryContext(null, new NumData((label.Binding!.Key, value)), Now);
        return RenderGeometry.TextOf(label, ctx);
    }

    private static OpenLabelElement Label(string key, string? unit, int? decimals, bool showUnit, bool fahrenheit = false) => new()
    {
        Kind = "label",
        Id = "t225",
        Binding = new OpenBinding { Key = key, Sub = string.Empty, Decimals = decimals, Unit = unit, ShowUnit = showUnit, Fahrenheit = fahrenheit },
        Text = string.Empty,
    };

    private sealed class NumData : IRenderData
    {
        private readonly Dictionary<string, double> _values = new(StringComparer.Ordinal);
        public NumData(params (string Key, double Value)[] values)
        {
            foreach (var (k, v) in values) _values[k] = v;
        }
        public double? GetValue(string key) => _values.TryGetValue(key, out var v) ? v : null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }
}
