// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Telemetry;

// S06 sec 1-2 key catalogue.

public enum TelemetryValueType { Number, Text, Time }

public enum TelemetrySafeClass { Y, N, P }

// Unit: default unit text (null = none). Decimals: null for Text/Time rows.
// IntervalMs: null = delegated to another spec (S07 weather rows).
public sealed record TelemetryRow(
    string NeutralId,
    string? LegacyKey,
    TelemetryValueType Type,
    string? Unit,
    int? Decimals,
    int? IntervalMs,
    TelemetrySafeClass Safe);

public static class TelemetryCatalogue
{
    private static readonly TelemetryRow[] RowArray =
    {
        new("cpu.load", "CPULOAD", TelemetryValueType.Number, "%", 0, 250, TelemetrySafeClass.Y),
        new("cpu.max.load", null, TelemetryValueType.Number, "%", 0, 250, TelemetrySafeClass.Y),
        new("cpu.temp", "CPUTEMP", TelemetryValueType.Number, "°C", 0, 250, TelemetrySafeClass.P),
        new("cpu.temp.avg", null, TelemetryValueType.Number, "°C", 0, 250, TelemetrySafeClass.N),
        new("cpu.temp.max", null, TelemetryValueType.Number, "°C", 0, 250, TelemetrySafeClass.N),
        new("cpu.ccd1.temp", null, TelemetryValueType.Number, "°C", 0, 250, TelemetrySafeClass.N),
        new("cpu.ccd2.temp", null, TelemetryValueType.Number, "°C", 0, 250, TelemetrySafeClass.N),
        new("cpu.clock", "CPUCLOCK", TelemetryValueType.Number, "M", 0, 250, TelemetrySafeClass.Y),
        new("cpu.clock.ghz", "CPUCLOCK_G", TelemetryValueType.Number, "G", 2, 250, TelemetrySafeClass.Y),
        new("cpu.power", "CPUPWR", TelemetryValueType.Number, "W", 0, 250, TelemetrySafeClass.N),
        new("cpu.fan", "CPUFAN", TelemetryValueType.Number, "R", 0, 250, TelemetrySafeClass.N),
        new("cpu.voltage", "CPUVOLTAGE", TelemetryValueType.Number, "V", 2, 250, TelemetrySafeClass.N),
        new("cpu.model", "CPUMODEL", TelemetryValueType.Text, null, null, 60000, TelemetrySafeClass.Y),
        new("gpu.load", "GPULOAD", TelemetryValueType.Number, "%", 0, 250, TelemetrySafeClass.Y),
        new("gpu.temp", "GPUTEMP", TelemetryValueType.Number, "°C", 0, 250, TelemetrySafeClass.Y),
        new("gpu.hotspot", null, TelemetryValueType.Number, "°C", 0, 250, TelemetrySafeClass.Y),
        new("gpu.mem.temp", null, TelemetryValueType.Number, "°C", 0, 250, TelemetrySafeClass.Y),
        new("gpu.clock", "GPUCLOCK", TelemetryValueType.Number, "M", 0, 250, TelemetrySafeClass.Y),
        new("gpu.clock.ghz", "GPUCLOCK_G", TelemetryValueType.Number, "G", 2, 250, TelemetrySafeClass.Y),
        new("gpu.power", "GPUPWR", TelemetryValueType.Number, "W", 0, 250, TelemetrySafeClass.Y),
        new("gpu.fan", "GPUFAN", TelemetryValueType.Number, "R", 0, 250, TelemetrySafeClass.Y),
        new("gpu.fan.pct", null, TelemetryValueType.Number, "%", 0, 250, TelemetrySafeClass.Y),
        new("gpu.video.load", null, TelemetryValueType.Number, "%", 0, 250, TelemetrySafeClass.Y),
        new("gpu.voltage", "GPUVOLTAGE", TelemetryValueType.Number, "V", 2, 250, TelemetrySafeClass.P),
        new("gpu.model", "GPUMODEL", TelemetryValueType.Text, null, null, 60000, TelemetrySafeClass.Y),
        new("gpu.mem.used", "GPURAM", TelemetryValueType.Number, "M", 0, 250, TelemetrySafeClass.Y),
        new("gpu.mem.load", "GPURAMLOAD", TelemetryValueType.Number, "%", 0, 250, TelemetrySafeClass.Y),
        new("gpu.mem.free", "GPUVALIDRAM", TelemetryValueType.Number, "M", 0, 250, TelemetrySafeClass.Y),
        new("gpu.mem.clock", null, TelemetryValueType.Number, "M", 0, 250, TelemetrySafeClass.Y),
        new("fps", "FPS", TelemetryValueType.Number, "FPS", 0, 250, TelemetrySafeClass.Y),
        new("fps.low1", null, TelemetryValueType.Number, "FPS", 0, 250, TelemetrySafeClass.Y),
        new("fps.frametime", null, TelemetryValueType.Number, "ms", 1, 250, TelemetrySafeClass.Y),
        new("fps.mode", null, TelemetryValueType.Text, null, null, 250, TelemetrySafeClass.Y),
        new("fps.target", null, TelemetryValueType.Text, null, null, 250, TelemetrySafeClass.Y),
        new("ram.used", "RAM", TelemetryValueType.Number, "M", 0, 500, TelemetrySafeClass.Y),
        new("ram.used.gb", "RAM_GB", TelemetryValueType.Number, "G", 1, 500, TelemetrySafeClass.Y),
        new("ram.load", "RAMLOAD", TelemetryValueType.Number, "%", 0, 500, TelemetrySafeClass.Y),
        new("ram.total", "RAMTOTAL", TelemetryValueType.Number, "M", 0, 60000, TelemetrySafeClass.Y),
        new("ram.total.gb", "RAMTOTAL_GB", TelemetryValueType.Number, "G", 1, 60000, TelemetrySafeClass.Y),
        new("ram.free", "RAMVALID", TelemetryValueType.Number, "M", 0, 500, TelemetrySafeClass.Y),
        new("ram.free.gb", "RAMVALID_GB", TelemetryValueType.Number, "G", 1, 500, TelemetrySafeClass.Y),
        new("ram.model", "RAMMODEL", TelemetryValueType.Text, null, null, 60000, TelemetrySafeClass.Y),
        new("disk.volume.used", "DRVLOAD", TelemetryValueType.Number, "%", 0, 5000, TelemetrySafeClass.Y),
        new("disk.activity", "HDDUSED", TelemetryValueType.Number, "%", 0, 1000, TelemetrySafeClass.Y),
        new("disk.temp", "HDDTEMP", TelemetryValueType.Number, "°C", 0, 5000, TelemetrySafeClass.P),
        new("disk.health", null, TelemetryValueType.Number, "%", 0, 5000, TelemetrySafeClass.P),
        new("disk.read", null, TelemetryValueType.Number, "MB/s", 1, 1000, TelemetrySafeClass.P),
        new("disk.write", null, TelemetryValueType.Number, "MB/s", 1, 1000, TelemetrySafeClass.P),
        new("mb.vrm.temp", null, TelemetryValueType.Number, "°C", 0, 1000, TelemetrySafeClass.N),
        new("mb.chipset.temp", null, TelemetryValueType.Number, "°C", 0, 1000, TelemetrySafeClass.N),
        new("net.up", "UPSPEED", TelemetryValueType.Number, "KB/s", 1, 500, TelemetrySafeClass.Y),
        new("net.down", "DOWNDSPEED", TelemetryValueType.Number, "KB/s", 1, 500, TelemetrySafeClass.Y),
        new("fan.case1", "CASEFAN1", TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.case2", "CASEFAN2", TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.pump", "WATERPUMP", TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.cpuopt", null, TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.case3", null, TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.case4", null, TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.case5", null, TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.case6", null, TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.case7", null, TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("fan.case8", null, TelemetryValueType.Number, "R", 0, 1000, TelemetrySafeClass.N),
        new("audio.volume", "Volume", TelemetryValueType.Number, "%", 0, 250, TelemetrySafeClass.Y),
        new("clock.date", "DATE", TelemetryValueType.Text, null, null, 1000, TelemetrySafeClass.Y),
        new("clock.time", "TIME", TelemetryValueType.Text, null, null, 1000, TelemetrySafeClass.Y),
        new("clock.day", "DAY", TelemetryValueType.Text, null, null, 1000, TelemetrySafeClass.Y),
        new("clock.ampm", "APM", TelemetryValueType.Text, null, null, 1000, TelemetrySafeClass.Y),
        new("weather.text", "Weather", TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y),
        new("weather.temp", null, TelemetryValueType.Number, "°C / °F", 1, null, TelemetrySafeClass.Y),
        new("weather.feels", null, TelemetryValueType.Number, "°C / °F", 1, null, TelemetrySafeClass.Y),
        new("weather.min", null, TelemetryValueType.Number, "°C / °F", 1, null, TelemetrySafeClass.Y),
        new("weather.max", null, TelemetryValueType.Number, "°C / °F", 1, null, TelemetrySafeClass.Y),
        new("weather.humidity", null, TelemetryValueType.Number, "%", 0, null, TelemetrySafeClass.Y),
        new("weather.wind", null, TelemetryValueType.Number, "m/s or mph", 1, null, TelemetrySafeClass.Y),
        new("weather.windDir", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y),
        new("weather.beaufort", null, TelemetryValueType.Number, null, 0, null, TelemetrySafeClass.Y),
        new("weather.cond", null, TelemetryValueType.Number, null, 0, null, TelemetrySafeClass.Y),
        new("weather.icon", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y),
        new("weather.city", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y),
        new("weather.updated", null, TelemetryValueType.Time, null, null, null, TelemetrySafeClass.Y),
        new("weather.pressure", null, TelemetryValueType.Number, "hPa", 0, null, TelemetrySafeClass.Y),
        new("weather.clouds", null, TelemetryValueType.Number, "%", 0, null, TelemetrySafeClass.Y),
        new("weather.visibility", null, TelemetryValueType.Number, "km / mi", 1, null, TelemetrySafeClass.Y),
        new("weather.gust", null, TelemetryValueType.Number, "m/s or mph", 1, null, TelemetrySafeClass.Y),
        new("weather.sunrise", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y),
        new("weather.sunset", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y),
        new("weather.rain1h", null, TelemetryValueType.Number, "mm", 1, null, TelemetrySafeClass.Y),
        new("weather.aqi", null, TelemetryValueType.Number, null, 0, null, TelemetrySafeClass.Y),
        new("weather.pm25", null, TelemetryValueType.Number, "µg/m³", 1, null, TelemetrySafeClass.Y),
        new("weather.moon.phase", null, TelemetryValueType.Text, null, null, null, TelemetrySafeClass.Y),
        new("weather.moon.illum", null, TelemetryValueType.Number, "%", 0, null, TelemetrySafeClass.Y),
        new("weather.moon.age", null, TelemetryValueType.Number, "d", 1, null, TelemetrySafeClass.Y),
    };

    private static readonly Dictionary<string, TelemetryRow> ByLegacy = BuildIndex(true);
    private static readonly Dictionary<string, TelemetryRow> ByNeutral = BuildIndex(false);

    private static Dictionary<string, TelemetryRow> BuildIndex(bool legacy)
    {
        var d = new Dictionary<string, TelemetryRow>(StringComparer.Ordinal);
        foreach (var r in RowArray)
        {
            var k = legacy ? r.LegacyKey : r.NeutralId;
            if (k != null) d[k] = r;
        }
        return d;
    }

    public static IReadOnlyList<TelemetryRow> Rows => RowArray;

    // Optional hardware-dependent catalogue keys: hidden in editor picker when not present on this PC
    // (unless already bound on the selected element).
    public static readonly IReadOnlySet<string> HardwareOptionalKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "gpu.hotspot", "gpu.mem.temp", "gpu.mem.clock", "gpu.fan.pct", "gpu.video.load",
        "cpu.max.load", "cpu.ccd1.temp", "cpu.ccd2.temp",
        "mb.vrm.temp", "mb.chipset.temp",
        "disk.health", "disk.read", "disk.write",
    };

    // T340 / R1-data-sources cpu.temp row: whole-CPU temperature sources selectable in Settings -> CPU Temp.
    public const string CpuTempDefaultSource = "CPU Temp";
    public const string CpuTempTctlTdieSource = "CPU (Tctl/Tdie / Package)";
    public const string CpuTempDieAverageSource = "CPU Die (average)";
    public const string CpuTempCoreMaxSource = "CPU Max (Core / CCD)";
    public static readonly string[] CpuTempSources = { CpuTempTctlTdieSource, CpuTempDieAverageSource, CpuTempCoreMaxSource };

    // T340: telemetry.cpuTempSensor -> source to serve. Unset / blank / "auto" / default name = default source;
    // Die Average and Core Max map to their respective modes; any other unknown name = null ("--").
    public static string? ResolveCpuTempSource(string? setting)
    {
        var name = setting?.Trim();
        if (string.IsNullOrEmpty(name) || name.Equals("auto", StringComparison.OrdinalIgnoreCase)
            || name.Equals(CpuTempDefaultSource, StringComparison.OrdinalIgnoreCase)
            || name.Equals(CpuTempTctlTdieSource, StringComparison.OrdinalIgnoreCase))
            return CpuTempDefaultSource;
        if (name.Equals(CpuTempDieAverageSource, StringComparison.OrdinalIgnoreCase))
            return CpuTempDieAverageSource;
        if (name.Equals(CpuTempCoreMaxSource, StringComparison.OrdinalIgnoreCase))
            return CpuTempCoreMaxSource;
        return null;
    }

    // Case-sensitive. Legacy string first, then neutral id (S06 sec 1). Unknown or null = null, no throw.
    public static TelemetryRow? Resolve(string? key) => FindByLegacyKey(key) ?? FindByNeutralId(key);

    public static TelemetryRow? FindByLegacyKey(string? key) =>
        key != null && ByLegacy.TryGetValue(key, out var r) ? r : null;

    public static TelemetryRow? FindByNeutralId(string? id) =>
        id != null && ByNeutral.TryGetValue(id, out var r) ? r : null;

    // key = legacy or neutral id. Default 100 (250 when fahrenheit). Unknown key = 100. S06 sec 2.3.
    public static double GetLegacyScaleMax(string key, string? sub, bool fahrenheit)
    {
        var row = Resolve(key);
        if (row == null) return 100;
        switch (row.NeutralId)
        {
            case "cpu.clock":
            case "gpu.clock": return 6000;
            case "gpu.mem.clock": return 15000;
            case "disk.read":
            case "disk.write": return 7000;
            case "cpu.fan":
            case "gpu.fan":
            case "fan.case1":
            case "fan.case2":
            case "fan.case3":
            case "fan.case4":
            case "fan.case5":
            case "fan.case6":
            case "fan.case7":
            case "fan.case8":
            case "fan.cpuopt":
            case "fan.pump": return 8000;
            case "cpu.power":
            case "gpu.power": return 500;
            case "clock.date":
                if (sub == "M") return 12;
                if (sub == "D") return 31;
                return 100;
            case "clock.time":
                switch (sub)
                {
                    case "s":
                    case "m": return 60;
                    case "h_12": return 12;
                    case "h_24": return 24;
                }
                return 100;
            case "clock.day":
                return sub == "Num" ? 7 : 100;
        }
        return fahrenheit ? 250 : 100;
    }
}
