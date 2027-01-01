// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers.Windows;

namespace OpenTurzx.Core.Telemetry.Providers;

// S06 sec 2.2-2.5, 3.2 derived providers over OS-data seams.

public abstract class DerivedTelemetryProvider : ITelemetryProvider, ITickAwareProvider
{
    private readonly string _id;
    private readonly string[] _keys;

    protected DerivedTelemetryProvider(string id, params string[] keys)
    {
        _id = id;
        _keys = keys;
    }

    public virtual string Id => _id;
    public virtual IReadOnlyList<ProviderKey> Keys => _keys.Select(k => new ProviderKey(k, 0)).ToList();
    public virtual bool NeedsAdmin => false;
    public virtual bool IsRing0 => false;
    public virtual ProbeResult Probe() => new(true, "");
    public virtual void Init() { }
    public virtual object? Read(string key, string sub) => null;
    public virtual void BeginTick() { }
    public virtual void Dispose() { }

    protected static bool TryIndex(string sub, out int index)
        => int.TryParse(sub, NumberStyles.None, CultureInfo.InvariantCulture, out index);
}

// ram.used, ram.used.gb, ram.load, ram.free, ram.free.gb (S06 2.4, 3.2).
public sealed class RamProvider : DerivedTelemetryProvider
{
    private readonly IRamInfo _ram;

    public RamProvider(IRamInfo ram)
        : base("ram", "ram.total", "ram.total.gb", "ram.used", "ram.used.gb", "ram.load", "ram.free", "ram.free.gb") => _ram = ram;

    public override object? Read(string key, string sub)
    {
        double total = _ram.TotalMb;
        double free = _ram.AvailableMb;
        double used = total - free;
        switch (key)
        {
            case "ram.total": return InstalledOrTotal();
            case "ram.total.gb": return InstalledOrTotal() / 1024.0;
            case "ram.used": return used;
            case "ram.used.gb": return used / 1024.0;
            case "ram.free": return free;
            case "ram.free.gb": return free / 1024.0;
            case "ram.load": return total > 0 ? used / total * 100.0 : null;
            default: return null;
        }
    }

    private double InstalledOrTotal() => _ram.InstalledMb > 0 ? _ram.InstalledMb : _ram.TotalMb;

    // Dynamic max (S06 2.4): total RAM in the key's unit; null for other keys.
    public double? GetMax(string key, string sub) => key switch
    {
        "ram.used" or "ram.free" => _ram.TotalMb,
        "ram.used.gb" or "ram.free.gb" => _ram.TotalMb / 1024.0,
        _ => null,
    };
}

// disk.volume.used (S06 2.2, 3.2): trunc((1 - free/total) x 100). T949 (user 2026-12-25): a cached
// (non-null) letter refreshes at most once per 30 min; a missing/not-ready letter keeps the 5 s re-read.
public sealed class DriveProvider : DerivedTelemetryProvider
{
    private const long RefreshMs = 1800000;
    private const long ProbeMs = 5000;
    private readonly ITimeSource _time;
    private readonly IDriveSource _drives;
    private readonly Func<string, string?>? _readSetting;
    private Dictionary<string, (double? Value, long At)>? _cache;
    private long _lastReadMs = long.MinValue;

    public DriveProvider(ITimeSource time, IDriveSource drives, Func<string, string?>? readSetting = null)
        : base("drive", "disk.volume.used")
    {
        _time = time;
        _drives = drives;
        _readSetting = readSetting;
    }

    public override object? Read(string key, string sub)
    {
        if (string.Equals(_readSetting?.Invoke("telemetry.hideDisks"), "true", StringComparison.OrdinalIgnoreCase)) return null;
        if (key != "disk.volume.used") return null;
        string letter = sub.Trim().TrimEnd(':').ToUpperInvariant();
        if (letter.Length == 0) return null;
        long now = _time.MonotonicMs;
        long limit;
        long since;
        if (_cache != null && _cache.TryGetValue(letter, out var cachedEntry) && cachedEntry.Value != null)
        {
            limit = RefreshMs;
            since = now - cachedEntry.At;
        }
        else
        {
            limit = ProbeMs;
            since = now - _lastReadMs;
        }
        if (_cache == null || since >= limit)
        {
            var map = new Dictionary<string, (double? Value, long At)>();
            foreach (var d in _drives.GetDrives())
            {
                double? v = null;
                if (d.IsReady && d.TotalBytes > 0)
                    v = Math.Truncate((1.0 - d.FreeBytes / d.TotalBytes) * 100.0);
                map[d.Letter.Trim().TrimEnd(':').ToUpperInvariant()] = (v, now);
            }
            _cache = map;
            _lastReadMs = now;
        }
        return _cache.TryGetValue(letter, out var r) ? r.Value : null;
    }
}

// gpu.mem.used, gpu.mem.free, gpu.mem.load per adapter sub (S06 2.2). Per-adapter state keyed by hardware id.
public sealed class GpuProvider : DerivedTelemetryProvider
{
    private readonly IGpuAdapters _adapters;
    private readonly IGpuSelection _selection;
    private readonly List<string> _tracked = new();

    public GpuProvider(IGpuAdapters adapters, IGpuSelection? selection = null)
        : base("gpu-mem", "gpu.mem.used", "gpu.mem.free", "gpu.mem.load", "gpu.load", "gpu.model", "gpu.model.full")
    {
        _adapters = adapters;
        _selection = selection ?? AutomaticGpuSelection.Instance;
    }

    // Hardware ids currently holding provider state (history freed when an adapter is removed).
    public IReadOnlyList<string> TrackedHardwareIds
    {
        get { lock (_tracked) return _tracked.ToList(); }
    }

    public override object? Read(string key, string sub)
    {
        // Adapters first: its getter creates and samples the PDH query that the ready gate waits on.
        var list = _adapters.Adapters;
        if ((key == "gpu.load" || key == "gpu.model" || key == "gpu.model.full") && _adapters is IReadyGate gate && !gate.IsReady)
            return TelemetryReadSignal.NotReady;
        lock (_tracked)
        {
            _tracked.Clear();
            foreach (var a in list) _tracked.Add(a.HardwareId);
        }
        if (GpuIndexResolver.Resolve(sub, list, _selection) is not int index) return null;
        if (index >= list.Count) return null;
        var g = list[index];
        double total = g.DedicatedTotalMb;
        double used = g.DedicatedUsedMb;
        switch (key)
        {
            case "gpu.load": return g.LoadPercent is double lp ? Math.Clamp(lp, 0.0, 100.0) : null;
            case "gpu.model":
            case "gpu.model.full": return GpuModelName.Normalize(g.Description);
            case "gpu.mem.used": return used;
            case "gpu.mem.free": return total - used;
            case "gpu.mem.load": return total > 0 ? used / total * 100.0 : null;
            default: return null;
        }
    }
}

// net.up, net.down (S06 2.2, 3.2): byte-counter delta / elapsed s / 1024. Sub empty = sum over up, non-loopback, non-tunnel.
public sealed class NetProvider : DerivedTelemetryProvider
{
    private readonly object _gate = new();
    private readonly ITimeSource _time;
    private readonly INetInterfaces _interfaces;
    private readonly Func<string, string?>? _readSetting;
    private readonly Dictionary<(string, string), (Dictionary<string, long> Bytes, long Ms)> _last = new();
    private readonly Dictionary<string, string> _lastId = new();

    public NetProvider(ITimeSource time, INetInterfaces interfaces, Func<string, string?>? readSetting = null) : base("net", "net.up", "net.down")
    {
        _time = time;
        _interfaces = interfaces;
        _readSetting = readSetting;
    }

    public override object? Read(string key, string sub)
    {
        bool down = key == "net.down";
        if (!down && key != "net.up") return null;
        var all = _interfaces.Interfaces;
        IEnumerable<INetInterface> sel = sub.Length == 0
            ? all.Where(i => i.IsUp && !i.IsLoopback && !i.IsTunnel)
            : all.Where(i => string.Equals(i.Name, sub, StringComparison.OrdinalIgnoreCase));
        var items = sel.ToList();
        var id = (key, sub);
        lock (_gate)
        {
            if (sub.Length == 0)
            {
                string? name = _readSetting?.Invoke("telemetry.netcard");
                if (!string.IsNullOrWhiteSpace(name) && !name.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    var named = items.Where(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (named.Count > 0) { items = named; id = (key, "\u0001" + name.ToLowerInvariant()); }
                }
                // A changed baseline id invalidates the old one: a stale baseline would give a gap-averaged rate.
                if (_lastId.TryGetValue(key, out var lastId) && lastId != id.Item2)
                {
                    _last.Remove((key, lastId));
                    _last.Remove(id);
                }
                _lastId[key] = id.Item2;
            }
            if (sub.Length > 0 && items.Count == 0) return null;
            // Kept per adapter: one that comes, goes or resets its counter must not change the speed of the others.
            var bytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in items)
                bytes[i.Name] = bytes.GetValueOrDefault(i.Name) + (down ? i.BytesReceived : i.BytesSent);
            long now = _time.MonotonicMs;
            bool had = _last.TryGetValue(id, out var prev);
            _last[id] = (bytes, now);
            if (!had || now <= prev.Ms) return TelemetryReadSignal.NotReady;
            long moved = bytes.Sum(b => prev.Bytes.TryGetValue(b.Key, out long before) ? Math.Max(0, b.Value - before) : 0);
            return moved / ((now - prev.Ms) / 1000.0) / 1024.0;
        }
    }
}

// telemetry.cpuUsageSource values: Utility (default) = mean of per-core Processor Utility, Usage = Processor Time _Total.
public static class CpuUsageSources
{
    public const string Auto = "auto";
    public const string Utility = "Total CPU Utility";
    public const string Usage = "Total CPU Usage";
}

// Optional seam of ICpuCores: total % Processor Time 0..100, null = counter absent.
public interface ICpuUsageTotal
{
    double? TotalProcessorTimePercent { get; }
    bool IsUsageReady => true;
}

// cpu.load with sub core:N (S06 2.2).
public sealed class CpuCoreProvider : DerivedTelemetryProvider
{
    private readonly ICpuCores _cores;
    private readonly Func<string, string?>? _readSetting;

    public CpuCoreProvider(ICpuCores cores, Func<string, string?>? readSetting = null) : base("cpu-core", "cpu.load")
    {
        _cores = cores;
        _readSetting = readSetting;
    }

    public override void Dispose() => (_cores as IDisposable)?.Dispose();

    public override object? Read(string key, string sub)
    {
        const string prefix = "core:";
        if (key == "cpu.load" && sub.Length == 0)
        {
            string? id = _readSetting?.Invoke("telemetry.cpuUsageSource");
            if (string.Equals(id, CpuUsageSources.Usage, StringComparison.OrdinalIgnoreCase))
            {
                if (_cores is not ICpuUsageTotal u) return null;
                var pct = u.TotalProcessorTimePercent;
                if (!u.IsUsageReady) return TelemetryReadSignal.NotReady;
                return pct;
            }
            var all = _cores.LoadPercent;
            if (!_cores.IsReady) return TelemetryReadSignal.NotReady;
            return all.Count == 0 ? null : all.Average();
        }
        if (key != "cpu.load" || !sub.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        if (!TryIndex(sub.Substring(prefix.Length), out int n)) return null;
        var load = _cores.LoadPercent;
        if (!_cores.IsReady) return TelemetryReadSignal.NotReady;
        return n < load.Count ? load[n] : null;
    }
}

// clock.date, clock.time, clock.day, clock.ampm (S06 2.5). One local now per tick.
public sealed class ClockProvider : DerivedTelemetryProvider
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] CnDays = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
    private readonly ILocalClock _clock;
    private readonly object _lock = new();
    private DateTime? _snapshot;

    public ClockProvider(ILocalClock clock) : base("clock", "clock.date", "clock.time", "clock.day", "clock.ampm") => _clock = clock;

    public override void BeginTick()
    {
        var now = _clock.Now;
        lock (_lock) _snapshot = now;
    }

    public override object? Read(string key, string sub)
    {
        DateTime now;
        lock (_lock) now = _snapshot ?? _clock.Now;
        switch (key)
        {
            case "clock.date":
                return sub switch
                {
                    "Y" => now.ToString("yyyy", Inv),
                    "M" => now.ToString("MM", Inv),
                    "D" => now.ToString("dd", Inv),
                    "M_en" => now.ToString("MMM", Inv),
                    "M_cn" => now.ToString("MMM", CultureInfo.GetCultureInfo("zh-CN")),
                    "D.M.Y" => now.ToString("dd.MM.yyyy", Inv),
                    "D. M. Y" => now.ToString("d. M. yyyy", Inv),
                    "D/M/Y" => now.ToString("dd'/'MM'/'yyyy", Inv),
                    "Y.M.D" => now.ToString("yyyy.MM.dd", Inv),
                    "D.M." => now.ToString("dd.MM.", Inv),
                    "M_loc" => now.ToString("MMMM", CultureInfo.CurrentCulture),
                    _ => now.ToString("yyyy-MM-dd", Inv),
                };
            case "clock.time":
                return sub switch
                {
                    "h:m" => now.ToString("HH':'mm", Inv),
                    "h:m_ap" => now.ToString("hh':'mm tt", Inv),
                    "h:m:s_ap" => now.ToString("hh':'mm':'ss tt", Inv),
                    "h_12" => now.ToString("hh", Inv),
                    "h_24" => now.ToString("HH", Inv),
                    "m" => now.ToString("mm", Inv),
                    "s" => now.ToString("ss", Inv),
                    _ => now.ToString("HH':'mm':'ss", Inv),
                };
            case "clock.day":
                return sub switch
                {
                    "Day_en" => now.ToString("ddd", Inv),
                    "Day_loc" => now.ToString("dddd", CultureInfo.CurrentCulture),
                    "Num_cn" => CnDays[(int)now.DayOfWeek].Substring(1),
                    "Num" => ((int)now.DayOfWeek).ToString(Inv),
                    _ => CnDays[(int)now.DayOfWeek],
                };
            case "clock.ampm":
                return now.Hour < 12 ? "AM" : "PM";
            default:
                return null;
        }
    }
}

// disk.temp, disk.activity (S06 2.2): sub = 1-based position in the settings disk list (S08).
public sealed class PhysicalDiskProvider : DerivedTelemetryProvider
{
    private readonly IReadOnlyList<IPhysicalDisk> _disks;

    private readonly Func<string, string?>? _readSetting;

    public PhysicalDiskProvider(IReadOnlyList<IPhysicalDisk> settingsDisks, Func<string, string?>? readSetting = null) : base("disk-physical", "disk.temp", "disk.activity")
    {
        _disks = settingsDisks;
        _readSetting = readSetting;
    }

    public override void Dispose() => (_disks as IDisposable)?.Dispose();

    public override object? Read(string key, string sub)
    {
        if (string.Equals(_readSetting?.Invoke("telemetry.hideDisks"), "true", StringComparison.OrdinalIgnoreCase)) return null;
        if (!TryIndex(sub, out int n)) return null;
        int count = _disks.Count;
        if (_disks is IReadyGate g && !g.IsReady) return TelemetryReadSignal.NotReady;
        if (n < 1 || n > count) return null;
        var d = _disks[n - 1];
        if (!d.IsReady) return TelemetryReadSignal.NotReady;
        return key switch
        {
            "disk.temp" => d.TemperatureC,
            "disk.activity" => d.ActivityPercent,
            _ => null,
        };
    }
}

// cpu.clock (S06 2.2, 3.2): OS-reported mean frequency in MHz from the PDH seam. Not ring-0, safe-mode OK.
public sealed class CpuClockProvider : DerivedTelemetryProvider
{
    private readonly OpenTurzx.Core.Telemetry.Providers.Windows.IPdhCpuClock _clock;

    public CpuClockProvider(OpenTurzx.Core.Telemetry.Providers.Windows.IPdhCpuClock clock) : base("cpu-clock", "cpu.clock", "cpu.clock.ghz")
        => _clock = clock;

    public override object? Read(string key, string sub) => key switch
    {
        "cpu.clock" => _clock.MeanMhz,
        "cpu.clock.ghz" => _clock.MeanMhz is { } mhz ? mhz / 1000.0 : null,
        _ => null,
    };

    public override void Dispose() => (_clock as IDisposable)?.Dispose();
}

// cpu.temp (+ cpu.temp.avg / cpu.temp.max) + cpu.power from the elevated helper snapshot (T282); Order -1.
public sealed class HelperCpuSensorProvider : DerivedTelemetryProvider
{
    private readonly Func<double?> _temp;
    private readonly Func<double?> _power;
    private readonly Func<double?>? _tempAvg;
    private readonly Func<double?>? _tempMax;

    public HelperCpuSensorProvider(Func<double?> temp, Func<double?> power, Func<double?>? tempAvg = null, Func<double?>? tempMax = null)
        : base("helper-cpu-sensors")
    {
        _temp = temp;
        _power = power;
        _tempAvg = tempAvg;
        _tempMax = tempMax;
    }

    public override IReadOnlyList<ProviderKey> Keys { get; } = new[]
    {
        new ProviderKey("cpu.temp", -1),
        new ProviderKey("cpu.temp.avg", -1),
        new ProviderKey("cpu.temp.max", -1),
        new ProviderKey("cpu.power", -1),
    };

    public override object? Read(string key, string sub) => key switch
    {
        "cpu.temp" => _temp(),
        "cpu.temp.avg" => _tempAvg is not null ? _tempAvg() : _temp(),
        "cpu.temp.max" => _tempMax is not null ? _tempMax() : _temp(),
        "cpu.power" => _power(),
        _ => null,
    };
}

// Package A hardware catalogue provider: maps live LHM helper sensors onto high-value catalogue keys
// (GPU Hot Spot/VRAM/Fan%/Video Engine, CPU Max Load/CCD1/CCD2, MB VRM/Chipset, Disk Health/Read/Write).
public sealed class HelperHardwareSensorProvider : DerivedTelemetryProvider
{
    public static readonly string[] SupportedCatalogueKeys =
    {
        "gpu.hotspot", "gpu.mem.temp", "gpu.mem.clock", "gpu.fan.pct", "gpu.video.load",
        "cpu.max.load", "cpu.ccd1.temp", "cpu.ccd2.temp",
        "mb.vrm.temp", "mb.chipset.temp",
        "disk.health", "disk.read", "disk.write",
    };

    private readonly IExtraSensorSource _source;
    private readonly Func<IReadOnlyDictionary<string, double?>> _valuesById;

    public HelperHardwareSensorProvider(IExtraSensorSource source, Func<IReadOnlyDictionary<string, double?>> valuesById)
        : base("helper-hw-sensors")
    {
        _source = source;
        _valuesById = valuesById;
    }

    public override IReadOnlyList<ProviderKey> Keys { get; } =
        SupportedCatalogueKeys.Select(k => new ProviderKey(k, -1)).ToArray();

    public IReadOnlySet<string> GetPresentKeys()
    {
        var present = new HashSet<string>(StringComparer.Ordinal);
        var sensors = _source.Sensors;
        if (sensors.Count == 0) return present;
        var vals = _valuesById();
        foreach (string key in SupportedCatalogueKeys)
        {
            if (ResolveSensor(sensors, vals, key) is not null) present.Add(key);
        }
        return present;
    }

    public override object? Read(string key, string sub)
    {
        var sensors = _source.Sensors;
        if (sensors.Count == 0) return null;
        var vals = _valuesById();
        return ResolveSensor(sensors, vals, key);
    }

    private static double? ResolveSensor(IReadOnlyList<ExtraSensor> sensors, IReadOnlyDictionary<string, double?> vals, string key)
    {
        double? ValOf(ExtraSensor s) => vals.TryGetValue(s.Id, out var v) && v is { } x && !double.IsNaN(x) ? x : null;
        static bool Starts(ExtraSensor s, string p) => s.Id.StartsWith(p, StringComparison.OrdinalIgnoreCase);
        static bool Has(ExtraSensor s, string p) => s.Id.Contains(p, StringComparison.OrdinalIgnoreCase);
        static bool NameHas(ExtraSensor s, string p) => s.Name.Contains(p, StringComparison.OrdinalIgnoreCase);

        double? First(Func<ExtraSensor, bool> pred)
        {
            foreach (var s in sensors)
            {
                if (pred(s) && ValOf(s) is { } v) return v;
            }
            return null;
        }

        return key switch
        {
            "gpu.hotspot" => First(s => Starts(s, "/gpu") && Has(s, "/temperature/") && NameHas(s, "Hot Spot")),
            "gpu.mem.temp" => First(s => Starts(s, "/gpu") && Has(s, "/temperature/") && (NameHas(s, "Memory Junction") || NameHas(s, "Memory"))),
            "gpu.mem.clock" => First(s => Starts(s, "/gpu") && Has(s, "/clock/") && NameHas(s, "Memory")),
            "gpu.fan.pct" => First(s => Starts(s, "/gpu") && Has(s, "/control/") && NameHas(s, "Fan")),
            "gpu.video.load" => First(s => Starts(s, "/gpu") && Has(s, "/load/") && (NameHas(s, "Video Engine") || NameHas(s, "Video Decode"))),
            "cpu.max.load" => First(s => (Starts(s, "/amdcpu/") || Starts(s, "/intelcpu/")) && Has(s, "/load/") && string.Equals(s.Name, "CPU Core Max", StringComparison.OrdinalIgnoreCase)),
            "cpu.ccd1.temp" => First(s => Starts(s, "/amdcpu/") && Has(s, "/temperature/") && NameHas(s, "CCD1")),
            "cpu.ccd2.temp" => First(s => Starts(s, "/amdcpu/") && Has(s, "/temperature/") && NameHas(s, "CCD2")),
            "mb.vrm.temp" => First(s => (Starts(s, "/lpc/") || Starts(s, "/motherboard")) && Has(s, "/temperature/") && (NameHas(s, "VRM") || NameHas(s, "VR MOS") || NameHas(s, "MOS"))),
            "mb.chipset.temp" => First(s => (Starts(s, "/lpc/") || Starts(s, "/motherboard")) && Has(s, "/temperature/") && (NameHas(s, "Chipset") || NameHas(s, "PCH"))),
            "disk.health" => First(s => ExtraSensorProvider.HardwareGroupOf(s.Id) == "extra.storage" && s.Unit == "%" && (NameHas(s, "Remaining Life") || NameHas(s, "Available Spare") || NameHas(s, "Health"))),
            "disk.read" => First(s => ExtraSensorProvider.HardwareGroupOf(s.Id) == "extra.storage" && s.Unit == "MB/s" && NameHas(s, "Read")),
            "disk.write" => First(s => ExtraSensorProvider.HardwareGroupOf(s.Id) == "extra.storage" && s.Unit == "MB/s" && NameHas(s, "Write")),
            _ => null,
        };
    }
}
