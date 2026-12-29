// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text.Json.Nodes;

namespace OpenTurzx.Core.Settings;

public static class SettingsScope
{
    // S08 SCOPE11: "metric" | "imperial"; anything else reads as metric.
    public static string ReadUnits(JsonNode? value)
        => value is JsonValue v && v.TryGetValue(out string? s) && s == "imperial" ? "imperial" : "metric";
}
