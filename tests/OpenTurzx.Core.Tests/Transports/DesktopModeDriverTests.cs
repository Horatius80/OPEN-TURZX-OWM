// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.ComponentModel;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

public sealed class DesktopModeDriverTests
{
    [Fact]
    public void IsDriverPresent_TreatsProbeExceptionsAsAbsent()
    {
        var drv = new DesktopModeDriver(
            pnpProbe: () => throw new InvalidOperationException("wmi down"),
            fileExists: _ => throw new UnauthorizedAccessException("denied"));
        Assert.False(drv.IsDriverPresent());
    }

    [Theory]
    [InlineData(0, DriverInstallResult.Ok)]
    [InlineData(3010, DriverInstallResult.Ok)]
    [InlineData(1, DriverInstallResult.Failed)]
    public void InstallDriver_MapsExitCodes(int exitCode, DriverInstallResult expected)
    {
        var drv = new DesktopModeDriver(fileExists: _ => true, runElevated: (_, _) => exitCode);
        Assert.Equal(expected, drv.InstallDriver("TURZX_display_driver.inf"));
    }

    [Fact]
    public void InstallDriver_UacDeclined1223_ReturnsUacDeclined_AndMissingInfReturnsFailed()
    {
        var uac = new DesktopModeDriver(fileExists: _ => true, runElevated: (_, _) => throw new Win32Exception(1223));
        Assert.Equal(DriverInstallResult.UacDeclined, uac.InstallDriver("TURZX_display_driver.inf"));

        var missing = new DesktopModeDriver(fileExists: _ => false, runElevated: (_, _) => 0);
        Assert.Equal(DriverInstallResult.Failed, missing.InstallDriver("missing.inf"));
    }
}
