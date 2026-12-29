// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S29 (RED): device/theme label text bound to net.up/net.down with empty binding unit follows RenderGeometryContext.NetMode.
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

public sealed class S29RenderNetUnitTests
{
    private static readonly DateTime Now = new(2026, 11, 19, 10, 0, 0);

    [Fact]
    public void TextOf_NetDownNoUnit_BytesMode_ScalesToMiBps()
    {
        var label = Label("n1", "net.down", unit: null);
        var ctx = new RenderGeometryContext(null, new NumData(("net.down", 1536.0)), Now) { NetMode = NetUnitMode.Bytes };

        Assert.Equal("1.5MiB/s", RenderGeometry.TextOf(label, ctx));
    }

    [Fact]
    public void TextOf_NetDownNoUnit_BitsMode_ScalesToKbps()
    {
        var label = Label("n2", "net.down", unit: null);
        var ctx = new RenderGeometryContext(null, new NumData(("net.down", 100.0)), Now) { NetMode = NetUnitMode.Bits };

        Assert.Equal("819.2Kb/s", RenderGeometry.TextOf(label, ctx));
    }

    [Fact]
    public void TextOf_NetDownNoUnit_BytesMode_BelowMebibyte_UsesKiBps()
    {
        var label = Label("n3", "net.down", unit: null);
        var ctx = new RenderGeometryContext(null, new NumData(("net.down", 512.0)), Now) { NetMode = NetUnitMode.Bytes };

        Assert.Equal("512.0KiB/s", RenderGeometry.TextOf(label, ctx));
    }

    [Fact]
    public void TextOf_NetDownNoUnit_DefaultNetMode_IsBytes()
    {
        var label = Label("n4", "net.down", unit: null);
        var ctx = new RenderGeometryContext(null, new NumData(("net.down", 1536.0)), Now);

        Assert.Equal("1.5MiB/s", RenderGeometry.TextOf(label, ctx));
    }

    [Fact]
    public void TextOf_NetDownExplicitUnit_IgnoresNetMode()
    {
        var label = Label("n5", "net.down", unit: "KB/s");
        var ctx = new RenderGeometryContext(null, new NumData(("net.down", 1536.0)), Now) { NetMode = NetUnitMode.Bits };

        Assert.Equal("1536.0KB/s", RenderGeometry.TextOf(label, ctx));
    }

    private static OpenLabelElement Label(string id, string key, string? unit) => new()
    {
        Kind = "label",
        Id = id,
        Binding = new OpenBinding { Key = key, Sub = string.Empty, Decimals = 1, Unit = unit, ShowUnit = true },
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
