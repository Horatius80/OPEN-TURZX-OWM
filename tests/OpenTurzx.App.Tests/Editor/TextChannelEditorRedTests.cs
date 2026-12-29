// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S15 6.9 B2 text channel, editor side (RED): sample source text defaults reach a canvas label via RenderGeometry.TextOf.
using System;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

public sealed class TextChannelEditorRedTests
{
    [Fact]
    public void SampleSource_TextDefault_CpuModelIsEnSample()
    {
        IRenderData source = new TelemetrySampleSource(TelemetrySourceMode.Fake);

        Assert.Equal("I9 10900K", source.GetText("cpu.model"));
    }

    [Fact]
    public void Canvas_CpuModelLabel_DrawsSampleText()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        var label = new OpenLabelElement
        {
            Kind = "label",
            Id = "cpu-model",
            Binding = new OpenBinding { Key = "cpu.model", Sub = string.Empty },
            Text = string.Empty,
        };
        var ctx = new RenderGeometryContext(null, source, DateTime.Now);

        Assert.Equal("I9 10900K", RenderGeometry.TextOf(label, ctx));
    }
}
