// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S08 SCOPE11 / S07 sec 2 Units: weather units equal the global display.units (metric | imperial); no separate
// weather unit setting. Pure functions, no network, no clock.

using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

public sealed class WeatherUnitsScopeTests
{
    [Fact]
    public void SCOPE11_DisplayUnitsImperial_DerivesImperialWeatherUnits()
    {
        Assert.Equal("imperial", WeatherUnitsScope.Derive("imperial"));
    }

    [Fact]
    public void SCOPE11_DisplayUnitsMetric_DerivesMetricWeatherUnits()
    {
        Assert.Equal("metric", WeatherUnitsScope.Derive("metric"));
    }

    [Fact]
    public void SCOPE11_StoredLegacyMetricUnits_AreIgnored_DisplayImperialWins()
    {
        Assert.Equal("imperial", WeatherUnitsScope.Resolve(storedUnits: "metric", displayUnits: "imperial"));
    }

    [Fact]
    public void SCOPE11_StoredLegacyImperialUnits_AreIgnored_DisplayMetricWins()
    {
        Assert.Equal("metric", WeatherUnitsScope.Resolve(storedUnits: "imperial", displayUnits: "metric"));
    }

    [Theory]
    [InlineData("metric")]
    [InlineData("imperial")]
    public void SCOPE11_WeatherUnitsEqualDisplayUnits_ForEveryValue(string displayUnits)
    {
        Assert.Equal(displayUnits, WeatherUnitsScope.Derive(displayUnits));
        Assert.Equal(displayUnits, WeatherUnitsScope.Resolve(storedUnits: null, displayUnits: displayUnits));
    }
}
