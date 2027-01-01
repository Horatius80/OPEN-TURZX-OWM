// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.BootService;
using Xunit;

namespace OpenTurzx.Core.Tests.Service;

public sealed class BootServiceFailureLogT1319Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t1319-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = new();
    private readonly List<string> _cleanups = new();

    public BootServiceFailureLogT1319Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1060)]
    [InlineData(1072)]
    public void SelfUninstall_DeletedService_StartsTheFolderCleanup(int scExit)
    {
        string? arguments = null;

        int code = WindowsServiceHost.RemoveSelf(_dir, a => { arguments = a; return scExit; }, _cleanups.Add, _log.Add);

        Assert.Equal(0, code);
        Assert.StartsWith("delete ", arguments);
        string cleanup = Assert.Single(_cleanups);
        Assert.Contains("rmdir /s /q \"" + _dir + "\"", cleanup);
        Assert.Contains("if exist \"" + _dir + "\" echo Cannot delete the service folder>>", cleanup);
        Assert.Empty(_log);
    }

    [Fact]
    public void SelfUninstall_FailedDelete_IsLogged_AndKeepsTheFolder()
    {
        int code = WindowsServiceHost.RemoveSelf(_dir, _ => 5, _cleanups.Add, _log.Add);

        Assert.Equal(5, code);
        Assert.Empty(_cleanups);
        Assert.Equal("sc delete failed (exit 5)", Assert.Single(_log));
    }

    [Fact]
    public void SelfUninstall_ScNotStarted_IsLogged()
    {
        int code = WindowsServiceHost.RemoveSelf(_dir, _ => throw new InvalidOperationException(), _cleanups.Add, _log.Add);

        Assert.Equal(1, code);
        Assert.Empty(_cleanups);
        Assert.Equal("sc delete failed: InvalidOperationException", Assert.Single(_log));
    }

    [Fact]
    public void SelfUninstall_CleanupNotStarted_IsLogged()
    {
        int code = WindowsServiceHost.RemoveSelf(_dir, _ => 0, _ => throw new InvalidOperationException(), _log.Add);

        Assert.Equal(1, code);
        Assert.Equal("Cannot delete the service folder: InvalidOperationException", Assert.Single(_log));
    }

    [Fact]
    public void ServiceFailure_IsLoggedOncePerPlaceAndType()
    {
        var failures = new ServiceFailureLog(_log.Add);

        failures.Report("standby display", new InvalidOperationException());
        failures.Report("standby display", new InvalidOperationException());
        failures.Report("standby display", new IOException());
        failures.Report("orphan check", new IOException());

        Assert.Equal(new[]
        {
            "standby display failed: InvalidOperationException",
            "standby display failed: IOException",
            "orphan check failed: IOException",
        }, _log);
    }
}
