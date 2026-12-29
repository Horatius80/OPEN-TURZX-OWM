// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 5 T01-T05, T41, T46, T49.
public sealed class TelemetryCatalogueTests
{
    private static readonly string[] ExpectedLegacy =
    {
        "CPULOAD", "CPUTEMP", "CPUCLOCK", "CPUCLOCK_G", "CPUPWR", "CPUFAN", "CPUVOLTAGE", "CPUMODEL",
        "GPULOAD", "GPUTEMP", "GPUCLOCK", "GPUCLOCK_G", "GPUPWR", "GPUFAN", "GPUVOLTAGE", "GPUMODEL",
        "GPURAM", "GPURAMLOAD", "GPUVALIDRAM", "FPS", "RAM", "RAM_GB", "RAMLOAD", "RAMTOTAL", "RAMTOTAL_GB",
        "RAMVALID", "RAMVALID_GB", "RAMMODEL", "DRVLOAD", "HDDUSED", "HDDTEMP", "UPSPEED", "DOWNDSPEED",
        "CASEFAN1", "CASEFAN2", "WATERPUMP", "Volume", "DATE", "TIME", "DAY", "APM", "Weather",
    };

    private static void AssertRow(string neutral, string? legacy, TelemetryValueType type, string? unit,
        int? decimals, int? interval, TelemetrySafeClass safe)
    {
        var row = TelemetryCatalogue.FindByNeutralId(neutral);
        Assert.NotNull(row);
        Assert.Equal(legacy, row!.LegacyKey);
        Assert.Equal(type, row.Type);
        Assert.Equal(unit, row.Unit);
        Assert.Equal(decimals, row.Decimals);
        Assert.Equal(interval, row.IntervalMs);
        Assert.Equal(safe, row.Safe);
    }

    // T01 catalogue completeness: exactly 42 legacy ids, each resolving to a row.
    [Fact]
    public void T01_CatalogueHasExactly42LegacyIds()
    {
        var legacy = TelemetryCatalogue.Rows.Where(r => r.LegacyKey != null).Select(r => r.LegacyKey!).ToList();

        Assert.Equal(42, ExpectedLegacy.Length);
        Assert.Equal(ExpectedLegacy.Length, legacy.Count);
        Assert.Equal(ExpectedLegacy.OrderBy(k => k, StringComparer.Ordinal),
                     legacy.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var key in ExpectedLegacy)
        {
            var row = TelemetryCatalogue.Resolve(key);
            Assert.NotNull(row);
            Assert.Equal(key, row!.LegacyKey);
        }
    }

    // T02 StaticText is a label item, not a telemetry key.
    [Fact]
    public void T02_StaticTextIsNotATelemetryKey()
    {
        Assert.Null(TelemetryCatalogue.Resolve("StaticText"));
        Assert.Null(TelemetryCatalogue.FindByLegacyKey("StaticText"));
        Assert.Null(TelemetryCatalogue.FindByNeutralId("StaticText"));
        Assert.DoesNotContain(TelemetryCatalogue.Rows,
            r => r.LegacyKey == "StaticText" || r.NeutralId == "StaticText");
    }

    // T03 legacy and neutral ids resolve to the same row; uniqueness; case-sensitive lookup.
    [Fact]
    public void T03_LegacyAndNeutralResolveIdentically()
    {
        var rows = TelemetryCatalogue.Rows;
        Assert.NotEmpty(rows);

        foreach (var row in rows)
        {
            Assert.Equal(row, TelemetryCatalogue.Resolve(row.NeutralId));
            Assert.Equal(row, TelemetryCatalogue.FindByNeutralId(row.NeutralId));
            if (row.LegacyKey != null)
            {
                Assert.Equal(row, TelemetryCatalogue.Resolve(row.LegacyKey));
                Assert.Equal(row, TelemetryCatalogue.FindByLegacyKey(row.LegacyKey));
            }
        }

        Assert.Equal(rows.Count, rows.Select(r => r.NeutralId).Distinct(StringComparer.Ordinal).Count());
        var legacy = rows.Where(r => r.LegacyKey != null).Select(r => r.LegacyKey!).ToList();
        Assert.Equal(legacy.Count, legacy.Distinct(StringComparer.Ordinal).Count());

        Assert.NotNull(TelemetryCatalogue.Resolve("cpu.load"));
        Assert.Null(TelemetryCatalogue.Resolve("cpuload"));
        Assert.Null(TelemetryCatalogue.Resolve("cpu.LOAD"));
        Assert.Null(TelemetryCatalogue.FindByLegacyKey("cpuload"));
        Assert.Null(TelemetryCatalogue.FindByNeutralId("CPU.LOAD"));
    }

    // T04 row rules: type, decimals rule (none for text/time), interval (multiple of 250 or delegated), safe class.
    [Fact]
    public void T04_EveryRowHasTypeDecimalsIntervalAndSafeClass()
    {
        var rows = TelemetryCatalogue.Rows;
        Assert.NotEmpty(rows);

        foreach (var row in rows)
        {
            Assert.True(Enum.IsDefined(row.Type), $"type of {row.NeutralId}");
            Assert.True(Enum.IsDefined(row.Safe), $"safe class of {row.NeutralId}");

            if (row.Type == TelemetryValueType.Number)
            {
                Assert.NotNull(row.Decimals);
            }
            else
            {
                Assert.Null(row.Decimals);
            }

            if (row.IntervalMs is null)
            {
                Assert.StartsWith("weather.", row.NeutralId, StringComparison.Ordinal);
            }
            else
            {
                Assert.True(row.IntervalMs.Value > 0, $"interval of {row.NeutralId}");
                Assert.Equal(0, row.IntervalMs.Value % 250);
            }
        }
    }

    // T05 unknown and 64-char Unicode keys return null without throwing.
    [Fact]
    public void T05_UnknownAndLongKeysReturnNull()
    {
        var longKey = new string('中', 64);
        Assert.Equal(64, longKey.Length);

        Assert.Null(TelemetryCatalogue.Resolve("NOT_A_KEY"));
        Assert.Null(TelemetryCatalogue.Resolve(""));
        Assert.Null(TelemetryCatalogue.Resolve(longKey));
        Assert.Null(TelemetryCatalogue.FindByLegacyKey(longKey));
        Assert.Null(TelemetryCatalogue.FindByNeutralId(longKey));
    }

    // S26 B3: fan.cpuopt (CPU OPT) and SYS #N case fans fan.case3..fan.case8 (CEO default N=8).
    // New keys have no legacy id, numeric rpm, unit "R", legacy scale max 8000 like the other fan keys.
    [Theory]
    [InlineData("fan.cpuopt")]
    [InlineData("fan.case3")]
    [InlineData("fan.case4")]
    [InlineData("fan.case5")]
    [InlineData("fan.case6")]
    [InlineData("fan.case7")]
    [InlineData("fan.case8")]
    public void S26_FanKeysCatalogued_NumericRpm_ScaleMax8000(string neutral)
    {
        var row = TelemetryCatalogue.FindByNeutralId(neutral);
        Assert.NotNull(row);
        Assert.Null(row!.LegacyKey);
        Assert.Equal(TelemetryValueType.Number, row.Type);
        Assert.Equal("R", row.Unit);
        Assert.Equal(8000d, TelemetryCatalogue.GetLegacyScaleMax(neutral, null, false));
    }

    // T41 legacy scale max (S06 sec 2.3) by neutral id.
    [Fact]
    public void T41_LegacyScaleMaxValues()
    {
        Assert.Equal(6000d, TelemetryCatalogue.GetLegacyScaleMax("cpu.clock", null, false));
        Assert.Equal(6000d, TelemetryCatalogue.GetLegacyScaleMax("gpu.clock", null, false));

        foreach (var fan in new[] { "cpu.fan", "gpu.fan", "fan.case1", "fan.case2", "fan.pump" })
        {
            Assert.Equal(8000d, TelemetryCatalogue.GetLegacyScaleMax(fan, null, false));
        }

        Assert.Equal(500d, TelemetryCatalogue.GetLegacyScaleMax("cpu.power", null, false));
        Assert.Equal(500d, TelemetryCatalogue.GetLegacyScaleMax("gpu.power", null, false));
        Assert.Equal(100d, TelemetryCatalogue.GetLegacyScaleMax("cpu.load", null, false));
        Assert.Equal(100d, TelemetryCatalogue.GetLegacyScaleMax("cpu.temp", null, false));
        Assert.Equal(250d, TelemetryCatalogue.GetLegacyScaleMax("cpu.temp", null, true));
    }

    // T46 fps rows (S06 sec 2.1 and note).
    [Fact]
    public void T46_FpsRowsExistWithSpecRules()
    {
        AssertRow("fps", "FPS", TelemetryValueType.Number, "FPS", 0, 250, TelemetrySafeClass.Y);
        AssertRow("fps.low1", null, TelemetryValueType.Number, "FPS", 0, 250, TelemetrySafeClass.Y);
        AssertRow("fps.frametime", null, TelemetryValueType.Number, "ms", 1, 250, TelemetrySafeClass.Y);
        AssertRow("fps.mode", null, TelemetryValueType.Text, null, null, 250, TelemetrySafeClass.Y);
        AssertRow("fps.target", null, TelemetryValueType.Text, null, null, 250, TelemetrySafeClass.Y);
    }

    // T49 weather rows (S06 sec 2.1, S07 sec 2): 13 keys, only weather.text has a legacy id.
    [Fact]
    public void T49_WeatherRowsExistWithSpecRules()
    {
        AssertRow("weather.text", "Weather", TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y);
        AssertRow("weather.temp", null, TelemetryValueType.Number, "°C / °F", 1, null, TelemetrySafeClass.Y);
        AssertRow("weather.feels", null, TelemetryValueType.Number, "°C / °F", 1, null, TelemetrySafeClass.Y);
        AssertRow("weather.min", null, TelemetryValueType.Number, "°C / °F", 1, null, TelemetrySafeClass.Y);
        AssertRow("weather.max", null, TelemetryValueType.Number, "°C / °F", 1, null, TelemetrySafeClass.Y);
        AssertRow("weather.humidity", null, TelemetryValueType.Number, "%", 0, null, TelemetrySafeClass.Y);
        AssertRow("weather.wind", null, TelemetryValueType.Number, "m/s or mph", 1, null, TelemetrySafeClass.Y);
        AssertRow("weather.windDir", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y);
        AssertRow("weather.beaufort", null, TelemetryValueType.Number, null, 0, null, TelemetrySafeClass.Y);
        AssertRow("weather.cond", null, TelemetryValueType.Number, null, 0, null, TelemetrySafeClass.Y);
        AssertRow("weather.icon", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y);
        AssertRow("weather.city", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y);
        AssertRow("weather.updated", null, TelemetryValueType.Time, null, null, null, TelemetrySafeClass.Y);

        var weather = TelemetryCatalogue.Rows.Where(r => r.NeutralId.StartsWith("weather.", StringComparison.Ordinal)).ToList();
        Assert.Equal(13, weather.Count);
        Assert.Equal(1, weather.Count(r => r.LegacyKey != null));
    }

    // Drift guard: converter table (S05, ThemeMappers.cs MapUtil.LegacyScaleMax) must equal the catalogue
    // for the S06 sec 2.3 legacy keys. Converter method is internal; reached by reflection, no product change.
    [Fact]
    public void ConverterLegacyScaleMax_EqualsCatalogueForS06Keys()
    {
        var keys = new[] { "CPULOAD", "CPUTEMP", "CPUCLOCK", "GPUCLOCK", "CPUPWR", "GPUPWR",
                           "CPUFAN", "GPUFAN", "CASEFAN1", "CASEFAN2", "WATERPUMP" };
        var mapUtil = typeof(OpenTurzx.Core.Conversion.ConvertOptions).Assembly
            .GetType("OpenTurzx.Core.Conversion.MapUtil", throwOnError: true)!;
        var method = mapUtil.GetMethod("LegacyScaleMax",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(method);

        foreach (var key in keys)
        {
            foreach (var fahrenheit in new[] { false, true })
            {
                double expected = TelemetryCatalogue.GetLegacyScaleMax(key, null, fahrenheit);
                var args = new object?[] { key, null, fahrenheit, false };
                double actual = (double)method!.Invoke(null, args)!;
                Assert.True(expected == actual, $"{key} fahrenheit={fahrenheit}: catalogue {expected} vs converter {actual}");
            }
        }
    }
}
