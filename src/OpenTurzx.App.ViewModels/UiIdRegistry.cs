// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Reflection;
using System.Text.Json;

namespace OpenTurzx.App.ViewModels;

// Loads the embedded ui-ids.json registry (S09 sec 9, A02).
public static class UiIdRegistry
{
    public const string ResourceName = "OpenTurzx.App.ViewModels.ui-ids.json";

    public static IReadOnlyList<string> LoadAll()
    {
        using var stream = typeof(UiIdRegistry).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Missing embedded resource " + ResourceName);
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<string>();
        }
        return JsonSerializer.Deserialize<List<string>>(text)
            ?? throw new JsonException("ui-ids.json must be a JSON array of strings");
    }
}
