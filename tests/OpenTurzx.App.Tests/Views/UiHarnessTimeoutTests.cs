// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T271: a stuck UI-thread work item must surface as TimeoutException, never hang the test host.
// Each call runs on a Task and is awaited with a bounded delay, so a hang shows up as a failed assertion.
[Collection("Views")]
public sealed class UiHarnessTimeoutTests
{
    [Fact]
    public async Task Invoke_BlockedUiThread_ThrowsTimeoutException_WithinOverride()
    {
        var previous = UiSession.InvokeTimeoutOverride;
        UiSession.InvokeTimeoutOverride = TimeSpan.FromSeconds(2);
        var release = new ManualResetEventSlim(false);
        using var ui = new UiSession();
        try
        {
            var call = Task.Run(() => ui.Invoke<int>(() => { release.Wait(); return 1; }));
            var clock = Stopwatch.StartNew();
            var finished = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(15)));
            clock.Stop();
            Assert.Same(call, finished);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"Invoke took {clock.Elapsed}");
            Assert.True(call.IsFaulted);
            var ex = Assert.IsType<TimeoutException>(call.Exception!.InnerException);
            Assert.Contains("UiSession.Invoke", ex.Message);
        }
        finally
        {
            release.Set();
            UiSession.InvokeTimeoutOverride = previous;
        }
    }

    [Fact]
    public void Invoke_NormalWork_ReturnsValue_AndExceptionsPropagateUnchanged()
    {
        using var ui = new UiSession();
        Assert.Equal(42, ui.Invoke(() => 42));
        var thrown = Assert.Throws<InvalidOperationException>(() => ui.Invoke<int>(() => throw new InvalidOperationException("boom")));
        Assert.Equal("boom", thrown.Message);
    }

    // T273: a nested Invoke issued on the UI thread must run inline, not self-deadlock until the bound.
    [Fact]
    public void NestedInvoke_RunsInline()
    {
        var previous = UiSession.InvokeTimeoutOverride;
        UiSession.InvokeTimeoutOverride = TimeSpan.FromSeconds(5);
        try
        {
            using var ui = new UiSession();
            var outer = ui.Invoke(() => ui.Invoke(() => 7) + 1);
            Assert.Equal(8, outer);
        }
        finally
        {
            UiSession.InvokeTimeoutOverride = previous;
        }
    }

    [Fact]
    public async Task Dispose_AfterTimedOutInvoke_DoesNotHang()
    {
        var previous = UiSession.InvokeTimeoutOverride;
        UiSession.InvokeTimeoutOverride = TimeSpan.FromSeconds(2);
        var release = new ManualResetEventSlim(false);
        var ui = new UiSession();
        try
        {
            var call = Task.Run(() => ui.Invoke<int>(() => { release.Wait(); return 1; }));
            var invoked = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(15)));
            Assert.Same(call, invoked);
            // Bounded: 2 s per timed-out dispatcher call plus 10 s thread join; 30 s guard keeps a regression from hanging the host.
            var disposing = Task.Run(() => ui.Dispose());
            var disposed = await Task.WhenAny(disposing, Task.Delay(TimeSpan.FromSeconds(30)));
            Assert.Same(disposing, disposed);
        }
        finally
        {
            release.Set();
            UiSession.InvokeTimeoutOverride = previous;
        }
    }
}
