// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 sec 2.2.1 HLP2/HLP-T12 + S13 sec 9 PL6 HLP-I4b RED: helper link unavailable maps to FpsState.HelperUnavailable.
// fps.mode off still wins. Fakes are private to this file: no real ETW, no processes, headless.
public sealed class EtwFpsStatusHelperMappingTests
{
    private sealed class FakeRuntime : IFpsRuntimeStatus
    {
        public FpsSessionStatus Status { get; set; } = FpsSessionStatus.NoTarget;
        public bool IsRunning { get; set; }
        public bool HasTarget { get; set; }
    }

    private sealed class FakeHelper : IFpsHelperStatus
    {
        public HelperLinkState HelperState { get; set; } = HelperLinkState.Disconnected;
    }

    [Theory]
    [InlineData("auto", FpsSessionStatus.NeedsAdmin, HelperLinkState.HelperUnavailable, FpsState.HelperUnavailable)]
    [InlineData("auto", FpsSessionStatus.NeedsAdmin, HelperLinkState.Disconnected, FpsState.NeedsElevation)]
    [InlineData("off", FpsSessionStatus.NeedsAdmin, HelperLinkState.HelperUnavailable, FpsState.Off)]
    public void Poll_MapsHelperLinkState_ToFpsState(string mode, FpsSessionStatus status, HelperLinkState helperState, FpsState expected)
    {
        var runtime = new FakeRuntime { Status = status };
        var helper = new FakeHelper { HelperState = helperState };
        var source = new EtwFpsStatusSource(runtime, () => mode, helper);

        source.Poll();

        Assert.Equal(expected, source.State);
    }

    [Fact]
    public void HelperUnavailable_RaisesChangedOnce_AcrossRepeatedPolls()
    {
        var runtime = new FakeRuntime { Status = FpsSessionStatus.NeedsAdmin };
        var helper = new FakeHelper { HelperState = HelperLinkState.HelperUnavailable };
        var source = new EtwFpsStatusSource(runtime, () => "auto", helper);
        int changes = 0;
        source.Changed += (_, _) => changes++;

        source.Poll();
        source.Poll();

        Assert.Equal(FpsState.HelperUnavailable, source.State);
        Assert.Equal(1, changes);
    }
}
