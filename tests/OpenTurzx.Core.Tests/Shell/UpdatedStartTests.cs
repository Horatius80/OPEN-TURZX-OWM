// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// A start made by the update applier carries its own arguments and waits for the instance.
public sealed class UpdatedStartTests
{
    [Fact]
    public void Updated_TakesTheVersion()
    {
        LaunchArgs la = LaunchArgs.Parse(new[] { "--updated", "9.8.7.6" });

        Assert.Equal("9.8.7.6", la.UpdatedVersion);
        Assert.False(la.UpdateFailed);
        Assert.False(la.HasError);
        Assert.Empty(la.Unknown);
    }

    [Fact]
    public void UpdateFailed_IsParsed()
    {
        LaunchArgs la = LaunchArgs.Parse(new[] { "--update-failed" });

        Assert.True(la.UpdateFailed);
        Assert.Null(la.UpdatedVersion);
        Assert.False(la.HasError);
        Assert.Empty(la.Unknown);
    }

    [Fact]
    public void Updated_WithoutValue_IsAnError()
    {
        LaunchArgs la = LaunchArgs.Parse(new[] { "--updated" });

        Assert.True(la.HasError);
        Assert.Null(la.UpdatedVersion);
        Assert.Empty(la.Unknown);
    }

    [Theory]
    [InlineData("--updated", "9.8.7.6")]
    [InlineData("--update-failed")]
    public void UpdateStart_WaitsTenSecondsForTheInstance(params string[] args)
    {
        var gate = new Gate();

        Start(gate, args);

        Assert.Equal(new TimeSpan?[] { TimeSpan.FromSeconds(10) }, gate.Acquires);
    }

    [Fact]
    public void NormalStart_DoesNotWait()
    {
        var gate = new Gate();

        Start(gate, Array.Empty<string>());

        Assert.Equal(new TimeSpan?[] { null }, gate.Acquires);
    }

    // The gate refuses ownership, so the start ends after the acquire and one message to the owner.
    private static void Start(Gate gate, string[] args)
    {
        var host = new Host();
        new AppLifecycle(gate, host, host, host, host, host).Start(args);
    }

    private sealed class Gate : IInstanceGate
    {
        public List<TimeSpan?> Acquires { get; } = new();
        public bool TryAcquire() { Acquires.Add(null); return false; }
        public bool TryAcquire(TimeSpan wait) { Acquires.Add(wait); return false; }
        public SendResult Send(string command) => new(0, "OK");
        public void RunServer(Func<string, string> handler) => throw new NotSupportedException();
        public void Release() => throw new NotSupportedException();
    }

    private sealed class Host : ISettingsBootstrap, ITrayHost, IDeviceRuntime, IMainWindowHost, IHelperHost
    {
        public bool Load(string? settingsDir) => throw new NotSupportedException();
        public void Start() => throw new NotSupportedException();
        public void Remove() => throw new NotSupportedException();
        public void StartDiscovery() => throw new NotSupportedException();
        public void StopPipeline() => throw new NotSupportedException();
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => throw new NotSupportedException();
        public void Show() => throw new NotSupportedException();
        public void Hide() => throw new NotSupportedException();
        public void Stop() => throw new NotSupportedException();
    }
}
