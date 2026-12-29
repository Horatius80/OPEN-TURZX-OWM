// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Localization;

// S15 6.9: display names for telemetry data ids (data.<neutralId>.name), current language then en.
public static class DataNames
{
    // Set by the editor whenever its language pack changes; read on every call so names follow a live switch.
    public static LocalizationService? Pack { get; set; }

    // Display name, or null when no pack/key exists.
    public static string? TryOf(string? id)
    {
        if (string.IsNullOrEmpty(id) || Pack is null) return null;
        string neutral = TelemetryCatalogue.Resolve(id)?.NeutralId ?? id!;
        string v = Pack.Get("data." + neutral + ".name");
        return v.StartsWith("[!", StringComparison.Ordinal) ? null : v;
    }

    // Display name, falling back to the raw key (picker rule).
    public static string Of(string id) => TryOf(id) ?? id;

    // Group heading (data.group.<group>), falling back to the raw group.
    public static string GroupOf(string group)
    {
        if (Pack is null) return group;
        string v = Pack.Get("data.group." + group);
        return v.StartsWith("[!", StringComparison.Ordinal) ? group : v;
    }
}
