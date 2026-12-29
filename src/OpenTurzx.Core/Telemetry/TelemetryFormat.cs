// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Core.Telemetry;

// S06 sec 2.3 / 4 / 5 T06-T12.

// Binding overrides from S03 sec 2.3: decimals, unit, showUnit, fahrenheit.
public sealed record TelemetryBindingOverrides(
    int? Decimals = null,
    string? Unit = null,
    bool ShowUnit = true,
    bool Fahrenheit = false);

public static class TelemetryFormatter
{
    // Default formatting via OpenTurzx.Core.Render.ValueFormatter (S03 sec 3.8).
    public static string Format(TelemetryRow row, double? value, TelemetryBindingOverrides? overrides = null, NetUnitMode netMode = NetUnitMode.Bytes)
    {
        overrides ??= new TelemetryBindingOverrides();
        if (value is null) return ValueFormatter.Placeholder;
        var v = value.Value;
        var unit = overrides.Unit ?? row.Unit;
        if (overrides.Fahrenheit && row.NeutralId is "cpu.temp" or "gpu.temp" or "disk.temp")
        {
            v = Math.Truncate(TelemetryTransforms.Fahrenheit(Math.Truncate(v)));
            if (overrides.Unit is null) unit = "°F";
        }
        else if (overrides.Unit is null && row.NeutralId is "net.up" or "net.down")
            (v, unit) = NetRate.Scale(v, netMode);
        return ValueFormatter.Format(v, overrides.Decimals ?? row.Decimals, unit, overrides.ShowUnit, false);
    }
}

public static class TelemetryTransforms
{
    // Net rate in KB/s from two byte counters; null on counter reset (sec 3.2, T11).
    public static double? NetRateKbps(long previousBytes, long currentBytes, double elapsedSeconds)
        => currentBytes < previousBytes || elapsedSeconds <= 0
            ? null
            : (currentBytes - previousBytes) / 1024.0 / elapsedSeconds;

    // Floor 0.1 when traffic > 0 but the rate rounds to 0 (sec 2.3, T10).
    public static double ApplyNetFloor(double kbps, long deltaBytes)
        => deltaBytes > 0 && Math.Round(kbps, 1, MidpointRounding.AwayFromZero) == 0 ? 0.1 : kbps;

    // Range clamp (percent 0..100, rates >= 0) (sec 2.3, T12).
    public static double Clamp(double value, double min, double max)
        => Math.Min(max, Math.Max(min, value));

    // Out-of-range temperature = sensor error = null (sec 2.3, T12).
    public static double? ValidTemperature(double? celsius, double min, double max)
        => celsius is { } c && c >= min && c <= max ? c : null;

    // F = 32 + C x 1.8 (sec 2.3, T08).
    public static double Fahrenheit(double celsius)
        => 32.0 + celsius * 1.8;
}
