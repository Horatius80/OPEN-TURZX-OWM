// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S08 SCOPE11 / S07 sec 2.

namespace OpenTurzx.Core.Weather;

public static class WeatherUnitsScope
{
    // Weather units equal the global display.units (metric | imperial). A stored weather `units` is ignored.
    public static string Derive(string displayUnits) => displayUnits == "imperial" ? "imperial" : "metric";

    public static string Resolve(string? storedUnits, string displayUnits) => Derive(displayUnits);
}
