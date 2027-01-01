// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.ComponentModel;
using System.Diagnostics;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// Fake runner only: nothing is elevated or started.
public class BootServiceInstallTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(null, false)]
    [InlineData(1, false)]
    public void TryRunElevated_MapsExitCode(int? exit, bool expected)
    {
        ProcessStartInfo? seen = null;
        bool ok = BootServiceClient.TryRunElevated("svc.exe", "--install", psi => { seen = psi; return exit; });

        Assert.Equal(expected, ok);
        Assert.Equal("runas", seen!.Verb);
        Assert.True(seen.UseShellExecute);
        Assert.Equal(ProcessWindowStyle.Hidden, seen.WindowStyle);
    }

    [Fact]
    public void TryRunElevated_UacCancelled_ReturnsFalse()
    {
        Assert.False(BootServiceClient.TryRunElevated("svc.exe", "--install", _ => throw new Win32Exception(1223)));
    }
}
