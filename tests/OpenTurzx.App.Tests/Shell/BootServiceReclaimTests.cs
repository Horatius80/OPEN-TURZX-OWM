// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// Fakes only: never touches the live BootService pipe.
public class BootServiceReclaimTests
{
    private int _claims;
    private readonly List<int> _sleeps = new();

    private bool Run(int succeedOn, int lockedAfterClaims = int.MaxValue) =>
        BootServiceClient.ReclaimAfterInstall(
            () => ++_claims == succeedOn,
            () => _claims >= lockedAfterClaims,
            _sleeps.Add);

    [Fact]
    public void FirstTryOk_OneClaim_NoSleep()
    {
        Assert.True(Run(succeedOn: 1));
        Assert.Equal(1, _claims);
        Assert.Empty(_sleeps);
    }

    [Fact]
    public void OkOnThirdTry_ThreeClaims_TwoSleeps()
    {
        Assert.True(Run(succeedOn: 3));
        Assert.Equal(3, _claims);
        Assert.Equal(new[] { 500, 500 }, _sleeps);
    }

    [Fact]
    public void NeverOk_TwentyClaims_NineteenSleeps()
    {
        Assert.False(Run(succeedOn: 0));
        Assert.Equal(20, _claims);
        Assert.Equal(19, _sleeps.Count);
        Assert.All(_sleeps, ms => Assert.Equal(500, ms));
    }

    [Fact]
    public void LockedAtStart_NoClaim()
    {
        Assert.False(Run(succeedOn: 1, lockedAfterClaims: 0));
        Assert.Equal(0, _claims);
    }

    [Fact]
    public void LockedAfterTwoFailures_ExactlyTwoClaims()
    {
        Assert.False(Run(succeedOn: 0, lockedAfterClaims: 2));
        Assert.Equal(2, _claims);
    }
}
