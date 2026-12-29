// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.App;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests;

public class CompositionSmokeTests
{
    [Fact]
    public void Composition_ResolvesSettingsAndLocalization()
    {
        var dir = Path.Combine(Path.GetTempPath(), "otz-app-" + Guid.NewGuid().ToString("N"));
        var root = AppComposition_Create(dir);
        Assert.NotNull(root.Settings);
        Assert.NotNull(root.Localization);
    }

    private static AppComposition AppComposition_Create(string dir) =>
        new(dir, new LocalizationOptions { ShippedDir = Path.Combine(dir, "lang") });
}
