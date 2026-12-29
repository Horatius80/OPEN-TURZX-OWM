// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using OpenTurzx.Core.Transports.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 0.1: read-only OS enumeration smoke tests; no device required, no handles opened.
public class WindowsEnumeratorSmokeTests
{
    [Fact]
    public void Usb_enumerator_runs_and_ids_are_valid()
    {
        var items = new UsbDeviceEnumerator().Enumerate().ToList();
        Assert.NotNull(items);
        Assert.All(items, e => { Assert.InRange(e.Vid, 0, 0xFFFF); Assert.InRange(e.Pid, 0, 0xFFFF); Assert.False(string.IsNullOrEmpty(e.DevicePath)); });
    }

    [Fact]
    public void Hid_enumerator_runs_and_ids_are_valid()
    {
        var items = new HidEnumerator().Enumerate().ToList();
        Assert.NotNull(items);
        Assert.All(items, e => { Assert.InRange(e.Vid, 0, 0xFFFF); Assert.InRange(e.Pid, 0, 0xFFFF); Assert.False(string.IsNullOrEmpty(e.DevicePath)); });
    }

    [Fact]
    public void Serial_enumerator_runs_and_entries_are_complete()
    {
        var items = new SerialPortEnumerator().Enumerate().ToList();
        Assert.NotNull(items);
        Assert.All(items, e => { Assert.False(string.IsNullOrEmpty(e.PortName)); Assert.False(string.IsNullOrEmpty(e.PnpDeviceId)); });
    }
}
