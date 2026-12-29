// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OpenTurzx.Core.Telemetry.Providers;

// T945 A-171 slice 1 (user decision 2026-12-12): the extra LHM sensors the existing telemetry path
// already reads, which are NOT part of the fixed S06 catalogue. Listed with a stable key so the editor
// can bind them; values are delivered only for demanded keys (no extra hardware polling otherwise).

// One extra sensor. Id = the LHM sensor id, Key = the stable binding key ("extra.<sanitised id>"),
// Extra = true marks the row as an extra (non-catalogue) sensor.
public sealed record ExtraSensor(string Id, string Name, string Key, string Unit, bool Extra);

// Seam over the existing snapshot path (IFanSensors.Current in production). Fakeable for tests.
public interface IExtraSensorSource
{
    IReadOnlyList<ExtraSensor> Sensors { get; }
}

public sealed class ExtraSensorProvider : DerivedTelemetryProvider
{
    public const string ProviderId = "extra-sensor";
    private const string Prefix = "extra.";
    private const int MaxKeyLength = 64;

    private readonly IExtraSensorSource _source;
    private readonly IFanSensors? _fans;
    private volatile HashSet<string> _demanded; // replaced as a whole; reads run on other threads
    private readonly Dictionary<string, double?> _values = new(StringComparer.Ordinal);
    private IReadOnlyList<ExtraSensor>? _tick;

    public ExtraSensorProvider(IExtraSensorSource source, IEnumerable<string>? demandedKeys = null)
        : this(source, demandedKeys, null) { }

    public ExtraSensorProvider(IExtraSensorSource source, IEnumerable<string>? demandedKeys, IFanSensors? fans)
        : base(ProviderId)
    {
        _source = source;
        _fans = fans;
        _demanded = new HashSet<string>(demandedKeys ?? Array.Empty<string>(), StringComparer.Ordinal);
    }

    // Optional value source keyed by sensor id; when set it replaces the SetValues map.
    public Func<IReadOnlyDictionary<string, double?>>? ValuesById { get; init; }

    public void SetDemandedKeys(IEnumerable<string> keys) => _demanded = new HashSet<string>(keys, StringComparer.Ordinal);

    // Demanded extra keys are listed even before the sensor shows up: the engine picks candidates at demand time.
    public override IReadOnlyList<ProviderKey> Keys => Sensors.Select(s => s.Key)
        .Union(_demanded.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)), StringComparer.Ordinal)
        .Select(k => new ProviderKey(k, 0)).ToList();

    // Stable binding key: "extra." + sanitised LHM id (lowercase; every run of characters outside [a-z0-9.]
    // becomes one '_', none at either end), capped at 64 chars. Never derived from the name.
    public static string BuildKey(string sensorId)
    {
        var sb = new StringBuilder(Prefix);
        bool gap = false;
        foreach (char c in sensorId ?? string.Empty)
        {
            char lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9' or '.')
            {
                if (gap && sb.Length > Prefix.Length) sb.Append('_');
                sb.Append(lower);
                gap = false;
            }
            else gap = true;
        }
        if (sb.Length > MaxKeyLength) sb.Length = MaxKeyLength;
        return sb.ToString();
    }

    // Categorizes an LHM sensor ID into a human-friendly hardware group for the editor BindingPicker.
    public static string HardwareGroupOf(string sensorId)
    {
        if (string.IsNullOrEmpty(sensorId)) return "extra.other";
        bool Starts(string prefix) => sensorId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        if (Starts("/amdcpu/") || Starts("/intelcpu/"))
        {
            if (sensorId.Contains("/load/", StringComparison.OrdinalIgnoreCase)) return "extra.cpu.load";
            if (sensorId.Contains("/clock/", StringComparison.OrdinalIgnoreCase)) return "extra.cpu.clock";
            if (sensorId.Contains("/power/", StringComparison.OrdinalIgnoreCase)) return "extra.cpu.power";
            if (sensorId.Contains("/voltage/", StringComparison.OrdinalIgnoreCase)) return "extra.cpu.voltage";
            return "extra.cpu";
        }
        if (Starts("/lpc/") || Starts("/motherboard") || Starts("/ec/")) return "extra.mb";
        if (Starts("/gpu")) return "extra.gpu";
        if (Starts("/ram") || Starts("/vram") || Starts("/memory")) return "extra.ram";
        if (Starts("/nvme/") || Starts("/hdd/") || Starts("/ssd/") || Starts("/ata/") || Starts("/scsi/") || Starts("/storage/")) return "extra.storage";
        if (Starts("/cooler/") || Starts("/nzxt/") || Starts("/corsair/") || Starts("/aquacomputer/") || Starts("/lianli/") || Starts("/controller/")) return "extra.cooler";
        if (Starts("/psu/")) return "extra.psu";
        if (Starts("/battery/")) return "extra.battery";
        return "extra.other";
    }

    // Exclusion rule: skip sensors already directly served by TelemetryCatalogue / FanRoleProvider,
    // while allowing per-core CPU sensors, board voltages/temps/PWM, DDR5, AIO, PSU, Battery, etc.
    private static bool IsExtraSensor(ExtraSensor s, FanSnapshot? snap)
    {
        string id = s.Id;
        string name = s.Name ?? "";
        if (snap != null && snap.Fans.Any(f => f.Id == id)) return false;
        bool Has(string part) => id.Contains(part, StringComparison.OrdinalIgnoreCase);
        bool Starts(string part) => id.StartsWith(part, StringComparison.OrdinalIgnoreCase);
        if (Starts("/amdcpu/") || Starts("/intelcpu/"))
        {
            if (Has("/fan/")) return false;
            if (Has("/temperature/") && (name is "Core (Tctl/Tdie)" or "CPU Package" || name.Contains("CCD1", StringComparison.OrdinalIgnoreCase) || name.Contains("CCD2", StringComparison.OrdinalIgnoreCase))) return false;
            if (Has("/power/") && name.Contains("Package", StringComparison.OrdinalIgnoreCase)) return false;
            if (Has("/load/") && (string.Equals(name, "CPU Total", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "CPU Core Max", StringComparison.OrdinalIgnoreCase))) return false;
            return true; // per-core Load, Clock, Power (SMU), VID, Core Temp all pass through!
        }
        if (Starts("/gpu"))
        {
            if (Has("/fan/")) return false;
            if (Has("/temperature/") && (string.Equals(name, "GPU Core", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Memory Junction", StringComparison.OrdinalIgnoreCase))) return false;
            if (Has("/clock/") && (string.Equals(name, "GPU Core", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "GPU Memory", StringComparison.OrdinalIgnoreCase))) return false;
            if (Has("/power/") && string.Equals(name, "GPU Package", StringComparison.OrdinalIgnoreCase)) return false;
            if (Has("/load/") && (string.Equals(name, "GPU Core", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "GPU Memory", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Video Engine", StringComparison.OrdinalIgnoreCase))) return false;
            return true;
        }
        return true;
    }

    // Enumerates the source on every call; an unavailable or failing source gives no rows.
    public IReadOnlyList<ExtraSensor> Sensors
    {
        get
        {
            try
            {
                var snap = _fans?.Current;
                if (snap != null && snap.Status != FanStatus.Ok) return Array.Empty<ExtraSensor>();
                var list = new List<ExtraSensor>();
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var s in _source.Sensors)
                {
                    if (string.IsNullOrEmpty(s.Id) || !ids.Add(s.Id) || !IsExtraSensor(s, snap)) continue;
                    string baseKey = BuildKey(s.Id);
                    string key = baseKey;
                    for (int n = 2; !keys.Add(key); n++)
                    {
                        string suffix = "_" + n.ToString(CultureInfo.InvariantCulture);
                        key = baseKey[..Math.Min(baseKey.Length, MaxKeyLength - suffix.Length)] + suffix;
                    }
                    list.Add(s with { Key = key, Extra = true });
                }
                return list;
            }
            catch { return Array.Empty<ExtraSensor>(); }
        }
    }

    // Values of the current tick, by binding key.
    public void SetValues(IReadOnlyDictionary<string, double?> values)
    {
        _values.Clear();
        foreach (var pair in values) _values[pair.Key] = pair.Value;
    }

    // Drops the previous tick. The source is read lazily, only when a demanded key is read.
    public override void BeginTick()
    {
        _tick = null;
        _values.Clear();
    }

    public override object? Read(string key, string sub)
    {
        if (!_demanded.Contains(key)) return null;
        _tick ??= Sensors;
        ExtraSensor? row = _tick.FirstOrDefault(s => s.Key == key);
        if (row is null) return null; // disappeared sensor -> no value (UI "--")
        var values = ValuesById?.Invoke();
        double? v = null;
        bool found = values is null ? _values.TryGetValue(key, out v) : values.TryGetValue(row.Id, out v);
        return found && v is { } x && !double.IsNaN(x) ? x : null;
    }
}
