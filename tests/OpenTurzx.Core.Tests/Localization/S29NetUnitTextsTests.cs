// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace OpenTurzx.Core.Tests.Localization;

// Network unit choices (user 2026-12-27): every pack names the unit pair of each choice and explains them in 5 lines.
public sealed class S29NetUnitTextsTests
{
    [Theory]
    [InlineData("cs")]
    [InlineData("sk")]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void EveryPack_HasFourUnitPairs_AndFiveLineTip(string lang)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) dir = dir.Parent;
        Assert.NotNull(dir);
        using var pack = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "lang", lang + ".json")));
        string Text(string key) => pack.RootElement.TryGetProperty("settings.netUnit." + key, out var v) ? v.GetString()! : "";

        Assert.StartsWith("KiB/s, MiB/s", Text("bytes"), StringComparison.Ordinal);
        Assert.StartsWith("Kib/s, Mib/s", Text("bits1024"), StringComparison.Ordinal);
        Assert.StartsWith("KB/s, MB/s", Text("bytes1000"), StringComparison.Ordinal);
        Assert.StartsWith("Kb/s, Mb/s", Text("bits"), StringComparison.Ordinal);
        Assert.Equal(5, Text("tip").Split('\n').Length);
    }
}
