// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T022: dead per-device scope code (SettingScope/ScopeOf/ResolveFahrenheit/EnsureDeviceDefaults and the unused
// device "fahrenheit" read) must stay deleted. String lookups so the file compiles before and after the deletion.

using System;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

public sealed class DeadScopeCodeGuardTests
{
    private static string RepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "OpenTurzx.sln")))
        {
            dir = Path.GetDirectoryName(dir);
        }
        Assert.NotNull(dir);
        return dir!;
    }

    [Fact]
    public void T022_DeadScopeSymbols_AreGone_ReadUnitsRemains()
    {
        var asm = typeof(SettingsScope).Assembly;
        Assert.NotNull(typeof(SettingsScope).GetMethod("ReadUnits"));
        Assert.Null(asm.GetType("OpenTurzx.Core.Settings.SettingScope"));
        Assert.Null(asm.GetType("OpenTurzx.Core.Settings.SettingsStoreScopeExtensions"));
        Assert.Null(typeof(SettingsScope).GetMethod("ScopeOf"));
        Assert.Null(typeof(SettingsScope).GetMethod("ResolveFahrenheit"));
        Assert.DoesNotContain(asm.GetTypes().SelectMany(t => t.GetMethods()), m => m.Name == "EnsureDeviceDefaults");
    }

    [Fact]
    public void T022_DeviceSessionConfigProvider_HasNoFahrenheitLiteral_KeepsAppImperial()
    {
        string src = File.ReadAllText(Path.Combine(RepoRoot(), "src", "OpenTurzx.Core", "Frames", "DeviceSessionConfigProvider.cs"));
        Assert.Contains("AppImperial(store)", src);
        Assert.DoesNotContain("\"fahrenheit\"", src, StringComparison.OrdinalIgnoreCase);
    }
}
