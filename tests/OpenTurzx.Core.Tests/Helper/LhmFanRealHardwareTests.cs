// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using OpenTurzx.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// Opt-in real board probe (S26 Plan step 8): runs only when OPENTURZX_REAL_FANS=1 and the process is elevated
// (SuperIO fans are invisible without elevation). Read-only; no install, no consent flow.
public sealed class LhmFanRealHardwareTests
{
    [RealFansFact]
    public void Read_OnRealBoard_ReturnsAtLeastOneNamedFan()
    {
        using var reader = LhmFanReader.CreateDefault();

        var response = reader.Read();

        Assert.NotNull(response);
        Assert.Equal("ok", response.Driver);
        Assert.NotEmpty(response.Fans);
        Assert.All(response.Fans, fan => Assert.False(string.IsNullOrWhiteSpace(fan.Name)));
    }

    [RealFansFact]
    public void Read_OnRealBoard_NamesIncludeCpuFan()
    {
        using var reader = LhmFanReader.CreateDefault();

        var response = reader.Read();

        Assert.NotNull(response);
        Assert.Contains(response.Fans, fan => fan.Name == "CPU Fan");
    }
}

// Env gate in the same style as RealGpuFactAttribute (OPENTURZX_REAL_GPU).
public sealed class RealFansFactAttribute : FactAttribute
{
    public RealFansFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("OPENTURZX_REAL_FANS") != "1") Skip = "OPENTURZX_REAL_FANS not set";
    }
}
