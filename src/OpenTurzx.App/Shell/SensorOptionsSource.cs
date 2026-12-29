// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;

namespace OpenTurzx.App.Shell;

/// <summary>S21 sec 1: lists the telemetry keys served by available providers for each sensor row.</summary>
internal sealed class SensorOptionsSource : ISensorOptionsSource
{
    private static readonly Dictionary<string, string[]> RowKeys = new()
    {
        ["Set.Sensors.CpuFan"] = new[] { "cpu.fan" },
        ["Set.Sensors.Pump"] = new[] { "fan.pump" },
        ["Set.Sensors.CaseFan1"] = new[] { "fan.case1" },
        ["Set.Sensors.CaseFan2"] = new[] { "fan.case2" },
    };

    private readonly Func<IEnumerable<ITelemetryProvider>> _providers;
    private readonly Func<IReadOnlyList<IGpuAdapter>> _adapters = () => Array.Empty<IGpuAdapter>();
    private readonly Func<IReadOnlyList<string>> _netNames = () => Array.Empty<string>();
    private readonly Func<IReadOnlyList<string>> _voltNames = () => Array.Empty<string>();
    private readonly Func<IReadOnlyList<string>>? _zoneNames;
    private readonly Func<IReadOnlyList<FanSensor>>? _fans;

    public SensorOptionsSource(Func<IEnumerable<ITelemetryProvider>> availableProviders) => _providers = availableProviders;

    public SensorOptionsSource(Func<IReadOnlyList<IGpuAdapter>> adapters) : this(() => Array.Empty<ITelemetryProvider>()) => _adapters = adapters;

    public SensorOptionsSource(Func<IEnumerable<ITelemetryProvider>> availableProviders, Func<IReadOnlyList<IGpuAdapter>> adapters) : this(availableProviders) => _adapters = adapters;

    public SensorOptionsSource(Func<IEnumerable<ITelemetryProvider>> availableProviders, Func<IReadOnlyList<IGpuAdapter>> adapters, Func<IReadOnlyList<string>> netNames) : this(availableProviders, adapters) => _netNames = netNames;

    public SensorOptionsSource(Func<IEnumerable<ITelemetryProvider>> availableProviders, Func<IReadOnlyList<IGpuAdapter>> adapters, Func<IReadOnlyList<string>> netNames, Func<IReadOnlyList<string>> voltNames) : this(availableProviders, adapters, netNames) => _voltNames = voltNames;

    public SensorOptionsSource(Func<IEnumerable<ITelemetryProvider>> availableProviders, Func<IReadOnlyList<IGpuAdapter>> adapters, Func<IReadOnlyList<string>> netNames, Func<IReadOnlyList<string>> voltNames, Func<IReadOnlyList<string>>? zoneNames) : this(availableProviders, adapters, netNames, voltNames) => _zoneNames = zoneNames;

    public SensorOptionsSource(Func<IEnumerable<ITelemetryProvider>> availableProviders, Func<IReadOnlyList<IGpuAdapter>> adapters, Func<IReadOnlyList<string>> netNames, Func<IReadOnlyList<string>> voltNames, Func<IReadOnlyList<string>>? zoneNames, Func<IReadOnlyList<FanSensor>>? fans) : this(availableProviders, adapters, netNames, voltNames, zoneNames) => _fans = fans;

    public IReadOnlyList<string> Entries(string controlId) =>
        controlId == "Set.Sensors.Gpu"
            ? _adapters().Select((a, i) => AppGpuSelection.EntryText(i, a)).ToArray()
            : controlId == "Set.Sensors.Netcard"
            ? _netNames().Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : controlId == "Set.Sensors.CpuVolt"
            ? _voltNames().Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : controlId == "Set.Sensors.CpuUsage"
            ? new[] { OpenTurzx.Core.Telemetry.Providers.CpuUsageSources.Auto, OpenTurzx.Core.Telemetry.Providers.CpuUsageSources.Utility, OpenTurzx.Core.Telemetry.Providers.CpuUsageSources.Usage }
            : controlId == "Set.Sensors.CpuTemp"
            ? (_zoneNames is null ? Array.Empty<string>() : new[] { "auto" }.Concat(_zoneNames().Where(n => !string.IsNullOrWhiteSpace(n))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
            : controlId == "Set.Fans"
            ? DistinctFans().Select(f => f.Id).ToArray()
            : controlId == "Set.Fans.Names"
            ? DistinctFans().Select(f => string.IsNullOrWhiteSpace(f.Name) ? f.Id : f.Name).ToArray()
            : RowKeys.TryGetValue(controlId, out var wanted)
            ? _providers().SelectMany(p => p.Keys).Select(k => k.Key).Where(wanted.Contains).Distinct().ToArray()
            : Array.Empty<string>();

    private IReadOnlyList<FanSensor> DistinctFans() =>
        _fans is null ? Array.Empty<FanSensor>() : _fans().Where(f => !string.IsNullOrWhiteSpace(f.Id)).DistinctBy(f => f.Id, StringComparer.Ordinal).ToArray();
}
