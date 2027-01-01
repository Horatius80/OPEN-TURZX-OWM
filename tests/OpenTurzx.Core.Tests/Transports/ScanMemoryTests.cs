// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Transports.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// R1-A15: a failed device scan is logged and must not look like an unplugged panel.
public class ScanMemoryTests
{
    [Fact]
    public void Failed_scan_keeps_the_previous_list_and_logs_the_type_only()
    {
        var memory = new ScanMemory<string>();
        Assert.Equal(new[] { "COM3" }, memory.Scan(l => l.Add("COM3")));
        using var trace = new TraceCapture();

        Assert.Equal(new[] { "COM3" }, memory.Scan(_ => throw new InvalidOperationException("secret path")));
        Assert.Equal(new[] { "COM3" }, memory.Scan(l => { l.Add("COM9"); throw new InvalidOperationException("secret path"); }));

        Assert.Contains("Warning: 0 : device scan failed: InvalidOperationException", trace.Text);
        Assert.DoesNotContain("secret path", trace.Text);
    }

    [Fact]
    public void Good_scan_replaces_the_list_even_when_empty()
    {
        var memory = new ScanMemory<string>();
        Assert.Empty(memory.Scan(_ => throw new InvalidOperationException()));
        Assert.Equal(new[] { "COM3" }, memory.Scan(l => l.Add("COM3")));

        Assert.Empty(memory.Scan(_ => { }));
        Assert.Empty(memory.Scan(_ => throw new InvalidOperationException()));
    }
}
