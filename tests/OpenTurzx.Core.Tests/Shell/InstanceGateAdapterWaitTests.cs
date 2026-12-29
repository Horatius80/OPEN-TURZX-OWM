// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// T14d1: InstanceGateAdapter must really wait (delegate to SingleInstance.TryAcquire(TimeSpan)).
// The IInstanceGate default method falls back to one TryAcquire() = restart wait never waits (bug).
public sealed class InstanceGateAdapterWaitTests
{
    private static string Unique() => "Local\\OpenTURZX.T14d.Test." + Guid.NewGuid().ToString("N");

    // Holder thread owns the mutex (thread affine) and releases it after holdMs.
    private static Thread StartHolder(string name, int holdMs)
    {
        var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            using var holder = new SingleInstance(name, name + ".pipe");
            Assert.True(holder.TryAcquire());
            ready.Set();
            Thread.Sleep(holdMs);
        }) { IsBackground = true };
        t.Start();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(5)), "holder did not acquire");
        return t;
    }

    [Fact]
    public void Seam_Exists_Adapter_Declares_TryAcquire_TimeSpan()
    {
        var m = typeof(InstanceGateAdapter).GetMethod("TryAcquire", new[] { typeof(TimeSpan) });
        Assert.True(m is not null && m.DeclaringType == typeof(InstanceGateAdapter),
            "seam missing: public bool InstanceGateAdapter.TryAcquire(TimeSpan wait) => _inner.TryAcquire(wait)");
    }

    [Fact]
    public void TryAcquire_Wait_ReturnsTrue_WhenHolderReleasesWithinWait()
    {
        var name = Unique();
        var holder = StartHolder(name, 300);
        using var inner = new SingleInstance(name, name + ".pipe");
        IInstanceGate gate = new InstanceGateAdapter(inner);

        var sw = Stopwatch.StartNew();
        bool got = gate.TryAcquire(TimeSpan.FromSeconds(5));
        sw.Stop();
        holder.Join();

        Assert.True(got, "adapter did not wait for the holder to release");
        Assert.True(sw.ElapsedMilliseconds >= 200, "returned before the holder released: " + sw.ElapsedMilliseconds + " ms");
        Assert.True(sw.ElapsedMilliseconds < 4000);
    }

    [Fact]
    public void TryAcquire_Wait_ReturnsFalse_AfterTimeout_WhileHeld()
    {
        var name = Unique();
        var holder = StartHolder(name, 2500);
        using var inner = new SingleInstance(name, name + ".pipe");
        IInstanceGate gate = new InstanceGateAdapter(inner);

        var sw = Stopwatch.StartNew();
        bool got = gate.TryAcquire(TimeSpan.FromMilliseconds(250));
        sw.Stop();

        Assert.False(got);
        Assert.True(sw.ElapsedMilliseconds >= 200, "did not wait the timeout: " + sw.ElapsedMilliseconds + " ms");
        holder.Join();
    }
}
