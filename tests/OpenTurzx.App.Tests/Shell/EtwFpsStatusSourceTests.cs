// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Fps;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S13 sec 9 PL6 RED: EtwFpsStatusSource maps fps.mode + EtwFpsSource runtime facts to FpsState; Changed only on Poll() (1000 ms tick) when the mapped state changes.
// Fake is private to this file: no real ETW, no real processes, headless.
public sealed class EtwFpsStatusSourceTests
{
    private sealed class FakeRuntime : IFpsRuntimeStatus
    {
        public FpsSessionStatus Status { get; set; } = FpsSessionStatus.NoTarget;
        public bool IsRunning { get; set; }
        public bool HasTarget { get; set; }
    }

    [Theory]
    [InlineData("off", FpsSessionStatus.Ok, true, true, FpsState.Off)]
    [InlineData("off", FpsSessionStatus.NeedsAdmin, false, false, FpsState.Off)]
    [InlineData("auto", FpsSessionStatus.NeedsAdmin, false, false, FpsState.NeedsElevation)]
    [InlineData("auto", FpsSessionStatus.SessionError, true, true, FpsState.Error)]
    [InlineData("auto", FpsSessionStatus.UnsupportedOs, false, false, FpsState.Error)]
    [InlineData("auto", FpsSessionStatus.Ok, true, true, FpsState.Running)]
    [InlineData("auto", FpsSessionStatus.EventsLost, true, true, FpsState.Running)]
    [InlineData("auto", FpsSessionStatus.NoTarget, true, false, FpsState.Idle)]
    [InlineData("auto", FpsSessionStatus.EventsLost, true, false, FpsState.Idle)]
    [InlineData("auto", FpsSessionStatus.NoTarget, false, false, FpsState.Idle)]
    [InlineData("auto", FpsSessionStatus.Ok, false, true, FpsState.Idle)]
    public void Maps_runtime_state_to_FpsState_per_PL6(string mode, FpsSessionStatus status, bool running, bool target, FpsState expected)
    {
        var runtime = new FakeRuntime { Status = status, IsRunning = running, HasTarget = target };
        var sut = new EtwFpsStatusSource(runtime, () => mode);

        sut.Poll();

        Assert.Equal(expected, sut.State);
    }

    [Fact]
    public void Changed_fires_once_per_mapped_change_on_Poll_only()
    {
        var runtime = new FakeRuntime { Status = FpsSessionStatus.NoTarget };
        var mode = "auto";
        var sut = new EtwFpsStatusSource(runtime, () => mode);
        int fired = 0;
        sut.Changed += (_, _) => fired++;

        // Baseline: Idle established on the first tick (not counted).
        sut.Poll();
        Assert.Equal(FpsState.Idle, sut.State);
        fired = 0;

        // Runtime changes without a tick: no event yet.
        runtime.IsRunning = true;
        runtime.HasTarget = true;
        runtime.Status = FpsSessionStatus.Ok;
        Assert.Equal(0, fired);

        // Tick: Idle -> Running, exactly one event.
        sut.Poll();
        Assert.Equal(FpsState.Running, sut.State);
        Assert.Equal(1, fired);

        // Tick with unchanged mapped state: no event.
        sut.Poll();
        Assert.Equal(1, fired);

        // EventsLost with target still maps to Running: no event.
        runtime.Status = FpsSessionStatus.EventsLost;
        sut.Poll();
        Assert.Equal(FpsState.Running, sut.State);
        Assert.Equal(1, fired);

        // Session error: Running -> Error, one event.
        runtime.Status = FpsSessionStatus.SessionError;
        sut.Poll();
        Assert.Equal(FpsState.Error, sut.State);
        Assert.Equal(2, fired);

        // fps.mode off: Error -> Off, one event.
        mode = "off";
        sut.Poll();
        Assert.Equal(FpsState.Off, sut.State);
        Assert.Equal(3, fired);
    }
}
