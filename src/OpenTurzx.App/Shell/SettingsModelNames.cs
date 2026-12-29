// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.App.Shell;

// S24 rule 4: effective auto model name shown in Settings while Auto is checked.
internal static class SettingsModelNames
{
    public static string? AutoName(Func<string, object?> get, bool shortNames, string controlId)
    {
        var key = controlId switch { "Set.Model.Cpu" => "cpu.model.full", "Set.Model.Gpu" => "gpu.model.full", "Set.Model.Ram" => "ram.model.full", _ => null };
        return key is null ? null : ModelNameResolver.Resolve(get(key) as string, null, shortNames && controlId != "Set.Model.Ram");
    }
}
