// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using OpenTurzx.Core.Helper;

namespace OpenTurzx.Helper;

public enum LhmSensorType
{
    Fan,
    Temperature,
    Control,
    Other,
    Voltage,
    Power,
    Clock,
    Load,
    Current,
    Level,
    Throughput,
    Data,
    Flow,
    TimeSpan,
}

public sealed record LhmSensorReading(string Id, string Name, LhmSensorType Type, float? Value);

public interface IPawnIoProbe
{
    bool IsInstalled();
}

public interface ILhmHardwareFactory
{
    IReadOnlyList<LhmSensorReading> ReadSensors();
}

// S26 + extended HW telemetry: reads Motherboard/SuperIO, CPU (including per-core), GPU, Memory (DDR5),
// Storage (SMART/NVMe), Cooler/Controller, PSU, Battery and PowerMonitor via LibreHardwareMonitor + PawnIO.
public sealed class LhmFanReader : IFanReader, IDisposable
{
    public const int MaxMappedSensors = 450;
    private const int MaxSensorsJsonBudgetBytes = 52000; // leaves >12 KB headroom in FrameCodec.MaxFrameBytes (65536)

    private readonly IPawnIoProbe _probe;
    private readonly ILhmHardwareFactory _hardware;

    public LhmFanReader(IPawnIoProbe probe, ILhmHardwareFactory hardware)
    {
        _probe = probe;
        _hardware = hardware;
    }

    public static LhmFanReader CreateDefault() => new(new RegistryPawnIoProbe(), new LhmComputerFactory());

    public FanResponse Read()
    {
        if (!_probe.IsInstalled()) return new FanResponse { Driver = "missing" };
        try
        {
            var sensors = _hardware.ReadSensors();
            return new FanResponse
            {
                Driver = "ok",
                Fans = MapFans(sensors),
                Volts = MapVolts(sensors),
                CpuTemp = MapCpuTemp(sensors),
                CpuPower = MapCpuPower(sensors),
                Sensors = MapSensors(sensors),
            };
        }
        catch (Exception)
        {
            return new FanResponse { Driver = "error" };
        }
    }

    public static IReadOnlyList<HelperFan> MapFans(IEnumerable<LhmSensorReading> sensors)
    {
        var fans = new List<HelperFan>();
        foreach (var s in sensors)
        {
            if (s.Type != LhmSensorType.Fan) continue;
            if (s.Id.StartsWith("/gpu", StringComparison.OrdinalIgnoreCase)) continue;
            int? rpm = s.Value is { } v && float.IsFinite(v) ? (int)Math.Round(v) : null;
            fans.Add(new HelperFan { Id = s.Id, Name = s.Name, Rpm = rpm });
        }
        return fans;
    }

    public static IReadOnlyList<HelperVolt> MapVolts(IEnumerable<LhmSensorReading> sensors)
    {
        var volts = new List<HelperVolt>();
        foreach (var s in sensors)
        {
            if (s.Type != LhmSensorType.Voltage) continue;
            double? v = s.Value is { } f && float.IsFinite(f) ? f : null;
            volts.Add(new HelperVolt { Id = s.Id, Name = s.Name, Volts = v });
        }
        return volts;
    }

    public static double? MapCpuTemp(IEnumerable<LhmSensorReading> sensors)
    {
        foreach (var s in sensors)
        {
            if (s.Type == LhmSensorType.Temperature && IsCpu(s) && s.Value is { } f && float.IsFinite(f))
            {
                if (s.Name == "Core (Tctl/Tdie)" || s.Name == "CPU Package") return f;
            }
        }
        return null;
    }

    public static double? MapCpuPower(IEnumerable<LhmSensorReading> sensors)
    {
        double? max = null;
        foreach (var s in sensors)
        {
            if (s.Type != LhmSensorType.Power || !IsCpu(s) || s.Name != "Package" || s.Value is not { } f || !float.IsFinite(f)) continue;
            if (max is null || f > max) max = f;
        }
        return max;
    }

    // Bounded by count and UTF-8 JSON budget so the response always stays within FrameCodec.MaxFrameBytes.
    public static IReadOnlyList<HelperSensor> MapSensors(IEnumerable<LhmSensorReading> sensors)
    {
        var mapped = new List<HelperSensor>();
        int budget = 0;
        foreach (var s in sensors)
        {
            var unit = s.Type switch
            {
                LhmSensorType.Temperature => "°C",
                LhmSensorType.Control => "%",
                LhmSensorType.Power => "W",
                LhmSensorType.Voltage => "V",
                LhmSensorType.Clock => "MHz",
                LhmSensorType.Load => "%",
                LhmSensorType.Current => "A",
                LhmSensorType.Level => "%",
                LhmSensorType.Throughput => "MB/s",
                LhmSensorType.Data => "GB",
                LhmSensorType.Flow => "L/h",
                LhmSensorType.TimeSpan => "s",
                _ => null,
            };
            if (unit is null || s.Id.Length > 128) continue;
            if (s.Id.Any(c => c > 127)) continue;
            double? v = s.Value is { } f && float.IsFinite(f)
                ? (s.Type == LhmSensorType.Throughput ? Math.Round(f / 1_048_576.0, 2) : Math.Round(f, 3))
                : null;
            var name = s.Name.Length > 64 ? s.Name[..64] : s.Name;
            name = new string(name.Select(c => c <= 127 ? c : '?').ToArray());
            // Conservative per-entry JSON byte estimate: {"id":"...","name":"...","unit":"...","value":...},
            int entryBytes = 46 + s.Id.Length + name.Length + unit.Length + 16;
            if (budget + entryBytes > MaxSensorsJsonBudgetBytes) break;
            mapped.Add(new HelperSensor { Id = s.Id, Name = name, Unit = unit, Value = v });
            budget += entryBytes;
            if (mapped.Count == MaxMappedSensors) break;
        }
        return mapped;
    }

    private static bool IsCpu(LhmSensorReading s) =>
        s.Id.StartsWith("/amdcpu/", StringComparison.Ordinal) || s.Id.StartsWith("/intelcpu/", StringComparison.Ordinal);

    public void Dispose() => (_hardware as IDisposable)?.Dispose();

    private sealed class RegistryPawnIoProbe : IPawnIoProbe
    {
        public bool IsInstalled()
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            return key?.GetValue("DisplayVersion") is not null;
        }
    }

    private sealed class LhmComputerFactory : ILhmHardwareFactory, IDisposable
    {
        private static readonly TimeSpan MediumRefreshInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan SlowRefreshInterval = TimeSpan.FromSeconds(5);
        private readonly object _gate = new();
        private Computer? _computer;
        private bool _disposed;
        private readonly System.Threading.Tasks.Task _warmup;
        private readonly Dictionary<string, DateTime> _lastTierUpdate = new(StringComparer.Ordinal);

        public LhmComputerFactory()
        {
            // Pre-warm LHM in background immediately at Helper launch (overlaps with pipe handshake & Splash).
            _warmup = System.Threading.Tasks.Task.Run(() => { try { EnsureOpen(); } catch { } });
        }

        private Computer? EnsureOpen()
        {
            lock (_gate)
            {
                if (_disposed) return null;
                if (_computer is not null) return _computer;
                var c = new Computer
                {
                    IsMotherboardEnabled = true,
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = true,
                    IsStorageEnabled = true,
                    IsControllerEnabled = true,
                    IsPsuEnabled = true,
                    IsBatteryEnabled = true,
                    IsPowerMonitorEnabled = true,
                    IsNetworkEnabled = false, // handled by native NetProvider (avoids 30+ virtual WFP filters)
                };
                c.Open();
                _computer = c;
                return c;
            }
        }

        public IReadOnlyList<LhmSensorReading> ReadSensors()
        {
            var c = EnsureOpen();
            if (c is null) return Array.Empty<LhmSensorReading>();
            var now = DateTime.UtcNow;
            var list = new List<LhmSensorReading>();
            lock (_gate)
            {
                if (_disposed || _computer is null) return list;
                foreach (var hw in _computer.Hardware) Collect(hw, list, now);
            }
            return list;
        }

        private void Collect(IHardware hw, List<LhmSensorReading> list, DateTime now)
        {
            // Global vendor-agnostic tiers: CPU/GPU every cycle (500ms), Storage/Memory 5s, Motherboard/SuperIO/Fans/etc. 1s.
            TimeSpan? minInterval = hw.HardwareType switch
            {
                HardwareType.Cpu or HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => null,
                HardwareType.Storage or HardwareType.Memory => SlowRefreshInterval,
                _ => MediumRefreshInterval,
            };
            string key = hw.Identifier.ToString();
            if (minInterval is null || !_lastTierUpdate.TryGetValue(key, out DateTime prev) || (now - prev) >= minInterval.Value)
            {
                hw.Update();
                if (minInterval is not null) _lastTierUpdate[key] = now;
            }

            foreach (var s in hw.Sensors)
            {
                if (IsNoisyD3dSensor(s.Name)) continue;
                var type = s.SensorType switch
                {
                    SensorType.Fan => LhmSensorType.Fan,
                    SensorType.Temperature => LhmSensorType.Temperature,
                    SensorType.Control => LhmSensorType.Control,
                    SensorType.Voltage => LhmSensorType.Voltage,
                    SensorType.Power => LhmSensorType.Power,
                    SensorType.Clock => LhmSensorType.Clock,
                    SensorType.Load => LhmSensorType.Load,
                    SensorType.Current => LhmSensorType.Current,
                    SensorType.Level => LhmSensorType.Level,
                    SensorType.Throughput => LhmSensorType.Throughput,
                    SensorType.Data => LhmSensorType.Data,
                    SensorType.Flow => LhmSensorType.Flow,
                    SensorType.TimeSpan => LhmSensorType.TimeSpan,
                    _ => LhmSensorType.Other,
                };
                if (type == LhmSensorType.Other) continue;
                list.Add(new LhmSensorReading(s.Identifier.ToString(), s.Name, type, s.Value));
            }
            foreach (var sub in hw.SubHardware) Collect(sub, list, now);
        }

        private static bool IsNoisyD3dSensor(string name) =>
            name.StartsWith("D3D Copy", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("D3D Security", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("D3D Overlay", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("D3D Optical Flow", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("D3D VR", StringComparison.OrdinalIgnoreCase);

        public void Dispose() { lock (_gate) { _disposed = true; _computer?.Close(); _computer = null; } }
    }
}
