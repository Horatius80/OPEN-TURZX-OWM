// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

public class CompanionWakeTests
{
    [Fact]
    public void CompanionOnly_WakeCompanion_FiresOnceAfterDelay_AndResetsWhenCleared()
    {
        var now = new DateTimeOffset(2026, 12, 27, 21, 0, 0, TimeSpan.Zero);
        bool companionPresent = true;
        int wakeCalls = 0;

        var sched = new NoOpScheduler();
        var rt = new DeviceRuntime(
            () => Array.Empty<DeviceCandidate>(),
            _ => throw new InvalidOperationException("no candidate expected"),
            sched,
            new DeviceRuntimeOptions
            {
                CompanionPresent = () => companionPresent,
                Clock = () => now,
                WakeCompanion = () => wakeCalls++,
                CompanionWakeDelay = TimeSpan.FromSeconds(5),
            });

        rt.StartDiscovery();
        Assert.Equal(0, wakeCalls);

        now = now.AddSeconds(4);
        sched.TickAll();
        Assert.Equal(0, wakeCalls);

        now = now.AddSeconds(2);
        sched.TickAll();
        Assert.Equal(1, wakeCalls);

        // Must not spam on subsequent ticks while companion remains present.
        now = now.AddSeconds(10);
        sched.TickAll();
        Assert.Equal(1, wakeCalls);

        // Dropping companion resets the one-shot latch for a future episode.
        companionPresent = false;
        sched.TickAll();
        companionPresent = true;
        sched.TickAll();
        now = now.AddSeconds(6);
        sched.TickAll();
        Assert.Equal(2, wakeCalls);
    }

    private sealed class NoOpScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();
        public IDisposable Every(TimeSpan interval, Action tick)
        {
            _ticks.Add(tick);
            return new Dummy();
        }
        public void TickAll()
        {
            foreach (var t in _ticks.ToArray()) t();
        }
        private sealed class Dummy : IDisposable { public void Dispose() { } }
    }
}


