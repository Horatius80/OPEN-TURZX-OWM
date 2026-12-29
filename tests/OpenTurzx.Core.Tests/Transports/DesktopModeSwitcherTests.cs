// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

public sealed class DesktopModeSwitcherTests
{
    [Fact]
    public void SwitchToDesktop_DriverMissing_NeverSendsOp150()
    {
        var drv = new DesktopModeDriver(pnpProbe: () => false, fileExists: _ => false);
        var sw = new DesktopModeSwitcher(drv);
        bool sent = false;
        var res = sw.SwitchToDesktop("SN1", () => { sent = true; return true; }, () => true, _ => { });
        Assert.Equal(DesktopSwitchResult.DriverMissing, res);
        Assert.False(sent);
    }

    [Fact]
    public void SwitchToDesktop_SucceedsWhenHidAppears_FailsOnTimeout()
    {
        var drv = new DesktopModeDriver(pnpProbe: () => true);
        var sw = new DesktopModeSwitcher(drv);
        int polls = 0;
        Assert.Equal(DesktopSwitchResult.Ok, sw.SwitchToDesktop("SN1", () => true, () => ++polls >= 2, _ => { }, maxPolls: 5));
        Assert.Equal(DesktopSwitchResult.Failed, sw.SwitchToDesktop("SN1", () => true, () => false, _ => { }, maxPolls: 3));
    }

    [Fact]
    public void SwitchToMonitor_WorksWithoutDriver_RetriesOnce_AndReturnsReturnFailed()
    {
        var drv = new DesktopModeDriver(pnpProbe: () => false, fileExists: _ => false);
        var sw = new DesktopModeSwitcher(drv);
        int attempts = 0;
        var res = sw.SwitchToMonitor("SN1", () => ++attempts == 2, () => true, _ => { }, maxPolls: 2);
        Assert.Equal(DesktopSwitchResult.Ok, res);
        Assert.Equal(2, attempts);

        Assert.Equal(DesktopSwitchResult.ReturnFailed, sw.SwitchToMonitor("SN1", () => false, () => true, _ => { }, maxPolls: 2));
        Assert.Equal(DesktopSwitchResult.ReturnFailed, sw.SwitchToMonitor("SN1", () => true, () => false, _ => { }, maxPolls: 3));
    }
}
