// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

public sealed class LockQueryTests
{
    [Fact]
    public void OnlyTheDefaultDesktopIsUnlocked()
    {
        Assert.False(BootServiceClient.IsLockedDesktop(() => "Default"));
        Assert.True(BootServiceClient.IsLockedDesktop(() => "Winlogon"));
    }

    [Fact]
    public void FailedQueryIsNotUnlocked()
    {
        Assert.True(BootServiceClient.IsLockedDesktop(() => null));
        Assert.True(BootServiceClient.IsLockedDesktop(() => throw new InvalidOperationException()));
    }
}
