// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Logging;
using Xunit;

namespace OpenTurzx.Core.Tests.Logging;

// Trace listeners are process global: every marker is unique. Files are read only after the listener is removed.
public sealed class RollingLogTraceListenerT1267Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t1267-" + Guid.NewGuid().ToString("N"));
    private readonly string _marker = "m" + Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private RollingLog NewLog(Func<DateTimeOffset>? clock = null) =>
        new(new RollingLogOptions { Directory = _dir, Clock = clock ?? (() => DateTimeOffset.UtcNow) });

    private string[] Lines() => Directory.GetFiles(_dir, "app-*.log").SelectMany(File.ReadAllLines)
        .Where(l => l.Contains(_marker, StringComparison.Ordinal)).ToArray();

    [Fact]
    public void WarningsAndErrors_AreWritten_OtherTraceOutputIsNot()
    {
        using var log = NewLog();
        using (RollingLogTraceListener.Attach(log))
        {
            Trace.TraceWarning(_marker + " warn");
            Trace.TraceError(_marker + " error {0}", 42);
            Trace.TraceInformation(_marker + " info");
            Trace.WriteLine(_marker + " plain");
        }

        string[] lines = Lines();
        Assert.Equal(2, lines.Length);
        Assert.Contains("WARN trace " + _marker + " warn", lines[0]);
        Assert.Contains("ERROR trace " + _marker + " error 42", lines[1]);
    }

    [Fact]
    public void AttachTwice_WritesOnce_AndDisposeRemovesTheListener()
    {
        using var log = NewLog();
        var first = RollingLogTraceListener.Attach(log);
        var second = RollingLogTraceListener.Attach(log);
        Trace.TraceWarning(_marker + " once");
        second.Dispose();
        first.Dispose();
        Trace.TraceWarning(_marker + " after");

        Assert.Single(Lines());
        Assert.DoesNotContain(first, Trace.Listeners.Cast<TraceListener>());
        Assert.DoesNotContain(second, Trace.Listeners.Cast<TraceListener>());
    }

    [Fact]
    public void TraceFromInsideTheLog_IsDropped()
    {
        bool armed = false;
        using var log = NewLog(() =>
        {
            if (armed) Trace.TraceError(_marker + " inner");
            return DateTimeOffset.UtcNow;
        });
        using (RollingLogTraceListener.Attach(log))
        {
            armed = true;
            Trace.TraceError(_marker + " outer");
            armed = false;
        }

        Assert.Contains("outer", Assert.Single(Lines()));
    }

    [Fact]
    public void BadFormat_DoesNotThrow_AndTheLogStillRedacts()
    {
        using var log = NewLog();
        var listener = RollingLogTraceListener.Attach(log);
        listener.TraceEvent(null, "t", TraceEventType.Error, 0, "{0} {1}", new object[] { "one" });
        listener.TraceEvent(null, "t", TraceEventType.Warning, 0, _marker + " https://host/x?appid=abc123");
        listener.Dispose();

        string line = Assert.Single(Lines());
        Assert.Contains("https://host/x", line);
        Assert.DoesNotContain("abc123", line);
    }
}
