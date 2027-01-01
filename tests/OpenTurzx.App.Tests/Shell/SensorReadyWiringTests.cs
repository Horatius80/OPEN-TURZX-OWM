// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// A-003: the composed runtime samples cpu.load without any device session, so the sensor-ready wait can finish.
public sealed class SensorReadyWiringTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-sensorready-" + Guid.NewGuid().ToString("N"));

    public SensorReadyWiringTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private ComposedDevices Compose(IDeviceScheduler scheduler) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(ComposeTestSeams.WithoutHelper(o) with
        {
            Scheduler = scheduler,
            AppBuild = null,
            FpsSessionFactory = null,
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            PawnIoProbe = () => false,
        }));

    [Fact]
    public async Task NoSession_SchedulerTicks_MakeCpuLoadReady()
    {
        var scheduler = new TickScheduler();
        using ComposedDevices devices = Compose(scheduler);
        var cpu = Assert.Single(devices.Engine!.AvailableProviders.OfType<CpuCoreProvider>());
        typeof(CpuCoreProvider).GetField("_cores", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(cpu, new FakeCores());

        bool sampled = SpinWait.SpinUntil(() =>
        {
            scheduler.Tick();
            return devices.Engine.Get("cpu.load").Value is not null;
        }, TimeSpan.FromSeconds(10));

        Assert.True(sampled, "cpu.load was not sampled without a device session");
        Assert.Equal(0, devices.Sessions.ActiveSessionCount);
        Assert.True(await devices.WaitSensorReadyAsync(TimeSpan.Zero));
    }

    [Fact]
    public async Task Disposed_WaitReturnsNotReadyPromptly()
    {
        ComposedDevices devices = Compose(new TickScheduler());
        devices.Dispose();

        Assert.False(await devices.WaitSensorReadyAsync(TimeSpan.FromSeconds(30)).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed class FakeCores : ICpuCores
    {
        public IReadOnlyList<double> LoadPercent { get; } = new[] { 25.0, 75.0 };
    }

    // Ticks run only when the test asks.
    private sealed class TickScheduler : IDeviceScheduler
    {
        private sealed class Job : IDisposable
        {
            public Action Run = () => { };
            public bool Cancelled;
            public void Dispose() => Cancelled = true;
        }

        private readonly List<Job> _jobs = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var job = new Job { Run = tick };
            _jobs.Add(job);
            return job;
        }

        public void Tick()
        {
            foreach (var job in _jobs.Where(j => !j.Cancelled).ToArray()) job.Run();
        }
    }
}
