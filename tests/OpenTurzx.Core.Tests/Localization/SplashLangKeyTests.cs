// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenTurzx.Core.Tests.Localization;

// T828: every shipped pack carries the 8 splash screen keys.
public sealed class SplashLangKeyTests
{
    private static readonly string[] SplashKeys =
    {
        "splash.cat.loading", "splash.cat.searching", "splash.cat.checking",
        "splash.step.settings", "splash.step.devices", "splash.step.displays",
        "splash.step.autostart", "splash.step.sensors",
    };

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void ShippedPack_HasAllSplashKeysNonEmpty(string tag)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var pack = JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "lang", tag + ".json")))!.AsObject();
        foreach (var key in SplashKeys)
            Assert.False(string.IsNullOrWhiteSpace((string?)pack[key]), $"{tag}: '{key}' missing or empty");
    }
}
