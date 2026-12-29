// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S08 sec 2.1 launch arguments. Pure parsing, headless.
public sealed class LaunchArgsTests
{
    [Fact]
    public void Autostart_And_NoActivate_AreDetected()
    {
        var a = LaunchArgs.Parse(new[] { "--autostart", "--no-activate" });
        Assert.True(a.Autostart);
        Assert.True(a.NoActivate);
        Assert.False(a.HasError);
    }

    [Fact]
    public void AutoAlias_SetsAutostart_WithoutUnknown()
    {
        var a = LaunchArgs.Parse(new[] { "-auto" });
        Assert.True(a.Autostart);
        Assert.Empty(a.Unknown);
        Assert.False(a.HasError);
    }

    [Fact]
    public void AutoAlias_CombinesWithOtherArguments()
    {
        var a = LaunchArgs.Parse(new[] { "--autostart", "-auto", "--settings-dir", "X" });
        Assert.True(a.Autostart);
        Assert.Equal("X", a.SettingsDir);
        Assert.Empty(a.Unknown);
        Assert.False(a.HasError);
    }

    [Fact]
    public void Editor_IsDetected()
    {
        Assert.True(LaunchArgs.Parse(new[] { "--editor" }).Editor);
        Assert.False(LaunchArgs.Parse(Array.Empty<string>()).Editor);
    }

    [Fact]
    public void SettingsDir_And_Port_TakeFollowingValue()
    {
        var a = LaunchArgs.Parse(new[] { "--settings-dir", @"X:\tmp\cfg", "--port", "COM7" });
        Assert.Equal(@"X:\tmp\cfg", a.SettingsDir);
        Assert.Equal("COM7", a.Port);
        Assert.False(a.HasError);
    }

    [Fact]
    public void Version_IsDetected()
    {
        var a = LaunchArgs.Parse(new[] { "--version" });
        Assert.True(a.Version);
        Assert.False(a.Autostart);
    }

    [Fact]
    public void NoArguments_YieldsDefaults()
    {
        var a = LaunchArgs.Parse(Array.Empty<string>());
        Assert.False(a.Autostart);
        Assert.False(a.NoActivate);
        Assert.False(a.Version);
        Assert.Null(a.SettingsDir);
        Assert.Null(a.Port);
        Assert.False(a.HasError);
    }

    [Fact]
    public void UnknownArgument_IsNotAnError_AndKnownFlagsStillParse()
    {
        var a = LaunchArgs.Parse(new[] { "--bogus", "--autostart" });
        Assert.True(a.Autostart);
        Assert.False(a.HasError);
        Assert.NotNull(a.Unknown);
    }

    [Fact]
    public void SettingsDir_MissingValue_SetsErrorWithoutThrowing()
    {
        var a = LaunchArgs.Parse(new[] { "--autostart", "--settings-dir" });
        Assert.True(a.HasError);
        Assert.Null(a.SettingsDir);
        Assert.True(a.Autostart);
    }

    [Fact]
    public void Port_MissingValue_SetsErrorWithoutThrowing()
    {
        var a = LaunchArgs.Parse(new[] { "--port" });
        Assert.True(a.HasError);
        Assert.Null(a.Port);
    }
}
