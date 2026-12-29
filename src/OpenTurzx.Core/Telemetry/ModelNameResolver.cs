// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.Core.Telemetry;

// S24 rules 1-2: single source for the effective CPU/GPU model name.
public static class ModelNameResolver
{
    public static string? Resolve(string? detected, string? overrideText, bool shortNames)
    {
        if (!string.IsNullOrWhiteSpace(overrideText))
        {
            return overrideText.Trim();
        }

        return shortNames && detected is not null ? ModelNameShortener.Shorten(detected) : detected;
    }
}
