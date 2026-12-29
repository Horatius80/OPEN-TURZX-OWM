// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.App.Editor;

// Pure ring-band hit test (S15 C10; adapted from the B1 Core Edit ArcHit routine).
public static class ArcHit
{
    public const double Tolerance = 4;

    // True when (x,y) lies on the ring of a square box left/top/diameter. thickness<=0 or diameter<=0 -> solid box.
    public static bool OnRing(double x, double y, double left, double top, double diameter, double thickness)
    {
        if (x < left || y < top || x > left + diameter || y > top + diameter) return false;
        if (thickness <= 0 || diameter <= 0) return true;
        double r = diameter / 2, dx = x - (left + r), dy = y - (top + r);
        double d = Math.Sqrt(dx * dx + dy * dy);
        return d >= r - thickness - Tolerance && d <= r + Tolerance;
    }
}
