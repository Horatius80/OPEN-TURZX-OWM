// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

public sealed class UsbIdTableTests
{
    [Theory]
    [InlineData(0x1CBE, 0x0088, true)]
    [InlineData(0x1CBE, 0x0080, true)]
    [InlineData(0x1CBE, 0x0050, true)]
    [InlineData(0x1CBE, 0x0046, true)]
    [InlineData(0x1CBE, 0x0123, true)]
    [InlineData(0x1CBE, 0x0005, false)]
    [InlineData(0x1CBE, 0xA065, false)]
    [InlineData(0x0525, 0xA4A7, false)]
    [InlineData(0x1A86, 0xAD11, false)]
    public void IsDesktopCapable_MatchesSpecTable(int vid, int pid, bool expected)
    {
        Assert.Equal(expected, UsbIdTable.IsDesktopCapable(vid, pid));
    }
}
