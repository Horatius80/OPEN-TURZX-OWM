// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.App;

// Composition root: plain class, no window, no UI thread requirement.
public sealed class AppComposition
{
    public AppComposition(string settingsDir, LocalizationOptions localization)
    {
        Settings = new SettingsStore(settingsDir);
        Localization = new LocalizationService(localization);
    }

    public SettingsStore Settings { get; }

    public LocalizationService Localization { get; }
}
