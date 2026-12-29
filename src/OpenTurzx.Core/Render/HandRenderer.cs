// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Render;

// S03 sec 3.10 clock hand. Pure managed, no WPF/GDI.
internal static class HandGeometry
{
    // Angle in degrees, clockwise from 12 o'clock: startAngle + rate x sweep.
    // part: "second" | "minute" | "hour". smooth=false uses integer fields only.
    public static double AngleDegrees(string part, DateTime localTime, double startAngle, double sweep, bool smooth)
    {
        double ms = smooth ? localTime.Millisecond : 0;
        double s = localTime.Second + ms / 1000.0;
        double m = localTime.Minute + (smooth ? s / 60.0 : 0);
        double h = localTime.Hour % 12 + (smooth ? m / 60.0 : 0);
        double rate = part switch
        {
            "second" => s / 60.0,
            "minute" => m / 60.0,
            "hour" => h / 12.0,
            _ => 0,
        };
        return startAngle + rate * sweep;
    }
}

internal static class HandRenderer
{
    // Canvas-sized layer: image (angle 0 = 12 o'clock) rotated about its anchor pixel, whose centre
    // lands on the pivot pixel centre.
    public static Bgra32Image Draw(OpenHandElement e, Bgra32Image image, DateTime localNow, int w, int h)
    {
        int ax = e.AnchorX ?? image.Width / 2;
        int ay = e.AnchorY ?? image.Height / 2;
        double angle = HandGeometry.AngleDegrees(e.Part, localNow, e.StartAngle, e.Sweep, e.Smooth);
        return Raster.Rotate(image, e.PivotX - ax, e.PivotY - ay, e.PivotX + 0.5, e.PivotY + 0.5, angle, w, h);
    }
}
