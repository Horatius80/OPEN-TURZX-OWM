// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.Globalization;

namespace OpenTurzx.Core.Logging;

// T1267: forwards Trace warnings and errors to the rolling log. Redaction and file handling are the log's.
// Trace.Write lines and information events are not forwarded.
public sealed class RollingLogTraceListener : TraceListener
{
    private static readonly object Gate = new();
    private static RollingLogTraceListener? _current;

    // Set while this thread is inside the log, so a trace from there is dropped instead of recursing.
    [ThreadStatic] private static bool _writing;

    private readonly RollingLog _log;

    private RollingLogTraceListener(RollingLog log) : base("RollingLog") => _log = log;

    // Only one forwarder is registered at a time; a new one replaces the old one. Dispose removes it.
    public static RollingLogTraceListener Attach(RollingLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        lock (Gate)
        {
            _current?.Dispose();
            _current = new RollingLogTraceListener(log);
            Trace.Listeners.Add(_current);
            return _current;
        }
    }

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message) =>
        Forward(eventType, message, null);

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args) =>
        Forward(eventType, format, args);

    public override void Write(string? message) { }

    public override void WriteLine(string? message) { }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (Gate)
            {
                Trace.Listeners.Remove(this);
                if (ReferenceEquals(_current, this)) _current = null;
            }
        }
        base.Dispose(disposing);
    }

    private void Forward(TraceEventType type, string? text, object?[]? args)
    {
        // Critical, Error and Warning have the lowest values; everything above is information or less.
        if (_writing || type > TraceEventType.Warning) return;
        _writing = true;
        try
        {
            string message = text is null || args is null ? text ?? "" : string.Format(CultureInfo.InvariantCulture, text, args);
            _log.Write(type == TraceEventType.Warning ? LogLevel.Warn : LogLevel.Error, "trace", message);
        }
        catch (Exception) { /* logging must never throw into the caller */ }
        finally { _writing = false; }
    }
}
