// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// T831: DeviceRuntime.FirstScan completes once the first scan has run.
public class DeviceRuntimeFirstScanTests
{
    private sealed class InlineScheduler : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Handle();
    }

    private sealed class ThreadedScheduler : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Handle();
        public Task RunFirst(Action work) => Task.Run(work);
    }

    private sealed class Handle : IDisposable
    {
        public void Dispose() { }
    }

    private static DeviceRuntime Runtime(Func<IReadOnlyList<DeviceCandidate>> scan, IDeviceScheduler? scheduler = null) =>
        new(scan, _ => throw new InvalidOperationException("no displays expected"), scheduler ?? new InlineScheduler());

    [Fact]
    public void NotStarted_IsNotCompleted()
    {
        var runtime = Runtime(() => Array.Empty<DeviceCandidate>());

        Assert.False(runtime.FirstScan.IsCompleted);
    }

    [Fact]
    public void NoDisplays_CompletesAfterStart()
    {
        var runtime = Runtime(() => Array.Empty<DeviceCandidate>());

        runtime.StartDiscovery();

        Assert.True(runtime.FirstScan.IsCompletedSuccessfully);
    }

    [Fact]
    public void ScanThrows_StillCompletes()
    {
        var runtime = Runtime(() => throw new InvalidOperationException("boom"));

        runtime.StartDiscovery();

        Assert.True(runtime.FirstScan.IsCompletedSuccessfully);
    }

    [Fact]
    public void SecondStartDiscovery_KeepsCompletedTask()
    {
        var runtime = Runtime(() => Array.Empty<DeviceCandidate>());
        runtime.StartDiscovery();
        Task first = runtime.FirstScan;

        runtime.StartDiscovery();

        Assert.Same(first, runtime.FirstScan);
        Assert.True(runtime.FirstScan.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task SlowScan_CompletesOnlyWhenScanEnds_EvenIfStartedTwice()
    {
        using var release = new ManualResetEventSlim();
        var runtime = Runtime(() =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return Array.Empty<DeviceCandidate>();
        }, new ThreadedScheduler());

        runtime.StartDiscovery();
        runtime.StartDiscovery(); // second first-scan bails out on the busy tick gate
        Assert.False(runtime.FirstScan.IsCompleted);

        release.Set();
        await runtime.FirstScan.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(runtime.FirstScan.IsCompletedSuccessfully);
    }
}
