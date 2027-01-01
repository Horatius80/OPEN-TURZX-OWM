// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.Text;

namespace OpenTurzx.Core.Tests;

// Collects Trace output while it is alive. Listeners are process global, so assert with Contains only.
internal sealed class TraceCapture : TraceListener
{
    private readonly StringBuilder _text = new();

    public TraceCapture() => Trace.Listeners.Add(this);

    public string Text
    {
        get { lock (_text) { return _text.ToString(); } }
    }

    public override void Write(string? message)
    {
        lock (_text) { _text.Append(message); }
    }

    public override void WriteLine(string? message)
    {
        lock (_text) { _text.AppendLine(message); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Trace.Listeners.Remove(this);
        base.Dispose(disposing);
    }
}
