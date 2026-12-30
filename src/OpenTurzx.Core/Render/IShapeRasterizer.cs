// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Render;

// Optional seam for bar/ring/chart drawing (same pattern as ITextRasterizer.DrawAnchored).
// The returned layer is cropped: OriginX/OriginY = offset of its top-left pixel from (e.X, e.Y).
// null = not supported, caller uses the built-in renderer.
public interface IShapeRasterizer
{
    Bgra32Image? DrawBar(OpenBarElement e, double rate) => null;

    Bgra32Image? DrawRing(OpenRingElement e, double rate) => null;

    Bgra32Image? DrawNeedle(OpenNeedleElement e, double rate, Bgra32Image? customImage = null) => null;

    // samples are oldest first; scale = pixels per value unit.
    Bgra32Image? DrawChart(OpenChartElement e, IReadOnlyList<double> samples, double scale) => null;

    Bgra32Image? DrawWeatherIcon(string iconCode, int size, string iconSet, uint monoArgb) => null;
}

public static class ShapeColour
{
    // #RRGGBB or #AARRGGBB as ARGB; alpha >= 0 replaces the alpha byte (clamped to 255).
    public static uint Of(string colour, int alpha = -1)
    {
        uint argb = Raster.ParseColour(colour);
        return alpha < 0 ? argb : (argb & 0x00FFFFFFu) | ((uint)Math.Clamp(alpha, 0, 255) << 24);
    }
}
