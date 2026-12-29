// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Telemetry.Providers;

// S26 B3: fan sensors seam and role provider (settings telemetry.sensor.* = sensor id | "none" | null -> fan.* keys).
public enum FanStatus { Ok, Missing, Error, Declined, Off, Unavailable }

public sealed record FanSensor(string Id, string Name, int? Rpm);

public sealed record VoltSensor(string Id, string Name, double? Volts);

public sealed record FanSnapshot(FanStatus Status, IReadOnlyList<FanSensor> Fans, IReadOnlyList<VoltSensor>? Volts = null)
{
    public IReadOnlyList<VoltSensor> Volts { get; init; } = Volts ?? Array.Empty<VoltSensor>();
}

public interface IFanSensors
{
    FanSnapshot Current { get; }
}

public sealed class FanRoleProvider : DerivedTelemetryProvider
{
    private const int MaxCaseFans = 8;
    private const string CpuVoltRole = "cpuVolt";
    private const string AutoValue = "auto";
    private readonly IFanSensors _sensors;
    private readonly Func<string, string?> _readSetting;

    public FanRoleProvider(IFanSensors sensors, Func<string, string?> readSetting)
        : base("fan-role", Roles().Select(r => r.Key).Append("cpu.voltage").ToArray())
    {
        _sensors = sensors;
        _readSetting = readSetting;
    }

    private static IEnumerable<(string Key, string Role)> Roles()
    {
        yield return ("cpu.fan", "cpuFan");
        yield return ("fan.pump", "pump");
        yield return ("fan.cpuopt", "cpuOpt");
        for (var i = 1; i <= MaxCaseFans; i++) yield return ("fan.case" + i, "caseFan" + i);
    }

    // Role looked up per read: runtime role changes apply on the next read.
    public override object? Read(string key, string sub)
    {
        if (key == "cpu.voltage") return ReadCpuVoltage();
        var role = Roles().FirstOrDefault(r => r.Key == key).Role;
        if (role == null) return null;
        var snap = _sensors.Current;
        if (snap.Status != FanStatus.Ok) return null;
        var id = _readSetting("telemetry.sensor." + role);
        if (string.IsNullOrEmpty(id) || id == "none") return null;
        var fan = id == AutoValue ? ResolveAuto(snap, role, _readSetting) : snap.Fans.FirstOrDefault(f => f.Id == id);
        var rpm = fan?.Rpm;
        return rpm.HasValue ? (double)rpm.Value : null;
    }

    // "auto": cpuFan = first "CPU" fan (not opt/pump), else first non-opt/pump fan, else first fan; pump/cpuOpt = name match; caseFanN = N-th fan not claimed by other roles.
    private static FanSensor? ResolveAuto(FanSnapshot snap, string role, Func<string, string?> readSetting)
    {
        static bool Has(FanSensor f, string part) => f.Name.Contains(part, StringComparison.OrdinalIgnoreCase);
        FanSensor? Pick(string r) => r switch
        {
            "cpuFan" => snap.Fans.FirstOrDefault(f => Has(f, "CPU") && !Has(f, "opt") && !Has(f, "pump"))
                ?? snap.Fans.FirstOrDefault(f => !Has(f, "opt") && !Has(f, "pump")) ?? snap.Fans.FirstOrDefault(),
            "pump" => snap.Fans.FirstOrDefault(f => Has(f, "pump")),
            "cpuOpt" => snap.Fans.FirstOrDefault(f => Has(f, "opt")),
            _ => null,
        };
        if (!role.StartsWith("caseFan", StringComparison.Ordinal)) return Pick(role);
        var claimed = new HashSet<string>();
        foreach (var other in Roles().Select(r => r.Role))
        {
            var setting = readSetting("telemetry.sensor." + other);
            if (string.IsNullOrEmpty(setting) || setting == "none") continue;
            if (setting != AutoValue) claimed.Add(setting);
            else if (Pick(other) is { } picked) claimed.Add(picked.Id);
        }
        var pool = snap.Fans.Where(f => !claimed.Contains(f.Id)).ToList();
        var index = int.Parse(role["caseFan".Length..], System.Globalization.CultureInfo.InvariantCulture) - 1;
        return index < pool.Count ? pool[index] : null;
    }

    // Setting stores the sensor NAME; null/""/"auto"/unknown name -> "Vcore", else first sensor with a value.
    private object? ReadCpuVoltage()
    {
        var snap = _sensors.Current;
        if (snap.Status != FanStatus.Ok) return null;
        var name = _readSetting("telemetry.sensor." + CpuVoltRole);
        if (name == "none") return null;
        static bool HasValue(VoltSensor v) => v.Volts is { } x && !double.IsNaN(x);
        VoltSensor? pick = string.IsNullOrEmpty(name) || name == "auto" ? null : snap.Volts.FirstOrDefault(v => v.Name == name);
        if (pick == null)
        {
            pick = snap.Volts.FirstOrDefault(v => HasValue(v) && string.Equals(v.Name, "Vcore", StringComparison.OrdinalIgnoreCase))
                ?? snap.Volts.FirstOrDefault(HasValue);
        }
        return pick != null && HasValue(pick) ? pick.Volts : null;
    }
}
