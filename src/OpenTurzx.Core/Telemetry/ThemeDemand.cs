// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Telemetry;

// S06 sec 4 demand set: bindings used by one theme. History default 10 when unset (S03).
public static class ThemeDemand
{
    public static IReadOnlyList<TelemetryBinding> Collect(OpenThemeDocument doc)
    {
        var list = new List<TelemetryBinding>();
        foreach (OpenElement e in doc.Elements)
        {
            OpenBinding? b = e.Binding;
            if (b is null || string.IsNullOrEmpty(b.Key))
            {
                // S07 1.5: a weather element needs polling even without a binding.
                if (e is OpenWeatherElement we)
            {
                list.Add(new TelemetryBinding("weather.text", "", 10));
                if (string.Equals(we.DisplayMode, "forecast3Row", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(we.DisplayMode, "forecast3Col", StringComparison.OrdinalIgnoreCase))
                    list.Add(new TelemetryBinding("weather.forecast", "", 10));
                if (we.Field is "aqi" or "pm25"
                    || (!string.IsNullOrEmpty(we.Format) && (we.Format.Contains("{aqi}", StringComparison.OrdinalIgnoreCase) || we.Format.Contains("{pm25}", StringComparison.OrdinalIgnoreCase))))
                    list.Add(new TelemetryBinding("weather.aqi", "", 10));
            }
                continue;
            }
            int history = b.History > 0 ? b.History : 10;
            // Chart draws max(History, ceil(Width / ColumnWidth)) + 1 points so the curve spans the full box.
            if (e is OpenChartElement ce)
            {
                int minSteps = ce.Width > 0 && ce.ColumnWidth > 0
                    ? Math.Min(512, (int)Math.Ceiling((double)ce.Width / ce.ColumnWidth))
                    : 0;
                history = Math.Max(history, minSteps) + 1;
            }
            list.Add(new TelemetryBinding(TelemetryCatalogue.Resolve(b.Key)?.NeutralId ?? b.Key, b.Sub ?? "", history));
            // T699: weather element always demands weather.text even with a non-weather binding.
            if (e is OpenWeatherElement we2)
            {
                list.Add(new TelemetryBinding("weather.text", "", 10));
                if (string.Equals(we2.DisplayMode, "forecast3Row", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(we2.DisplayMode, "forecast3Col", StringComparison.OrdinalIgnoreCase))
                    list.Add(new TelemetryBinding("weather.forecast", "", 10));
                if (we2.Field is "aqi" or "pm25"
                    || (!string.IsNullOrEmpty(we2.Format) && (we2.Format.Contains("{aqi}", StringComparison.OrdinalIgnoreCase) || we2.Format.Contains("{pm25}", StringComparison.OrdinalIgnoreCase))))
                    list.Add(new TelemetryBinding("weather.aqi", "", 10));
            }
        }
        return list;
    }
}
