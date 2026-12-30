// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S06 sec 3.1 P-PDH (batch 2) seams. English counter names via PdhAddEnglishCounter, no admin, no driver.
// Errors never throw: a missing counter or failed call yields empty / null.

internal sealed class SafePdhQuery : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafePdhQuery() : base(true) { }

    protected override bool ReleaseHandle() => PdhNative.PdhCloseQuery(handle) == 0;
}

internal static partial class PdhNative
{
    public const uint PdhMoreData = 0x800007D2;
    public const uint FmtDouble = 0x00000200;

    [StructLayout(LayoutKind.Sequential)]
    public struct FmtItemDouble
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW")]
    public static partial uint PdhOpenQuery(IntPtr dataSource, nuint userData, out IntPtr query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint PdhAddEnglishCounter(SafePdhQuery query, string path, nuint userData, out IntPtr counter);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCollectQueryData(SafePdhQuery query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    public static partial uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr buffer);

    [LibraryImport("pdh.dll")]
    public static partial uint PdhCloseQuery(IntPtr query);
}

// One PDH query over wildcard counter paths. Sample() returns, per counter, instance name -> double (null if unavailable).
internal sealed class PdhQuery : IDisposable
{
    private const int DefaultMinIntervalMs = 250;
    private const int PrimeGapMs = 100;
    private readonly int _minIntervalMs;
    private readonly object _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly SafePdhQuery? _query;
    private readonly IntPtr[] _counters;
    private Dictionary<string, double>?[] _cache;
    private long _lastCollectMs = -1;
    private int _collects;
    private bool _disposed;

    public PdhQuery(params string[] paths) : this(DefaultMinIntervalMs, paths) { }

    public PdhQuery(int minIntervalMs, params string[] paths)
    {
        _minIntervalMs = Math.Max(100, minIntervalMs);
        _counters = new IntPtr[paths.Length];
        _cache = new Dictionary<string, double>?[paths.Length];
        try
        {
            if (PdhNative.PdhOpenQuery(IntPtr.Zero, 0, out var h) != 0 || h == IntPtr.Zero) return;
            var q = new SafePdhQuery();
            Marshal.InitHandle(q, h);
            _query = q;
            for (int i = 0; i < paths.Length; i++)
            {
                if (PdhNative.PdhAddEnglishCounter(q, paths[i], 0, out var c) == 0) _counters[i] = c;
            }
            if (_counters.Any(c => c != IntPtr.Zero)) Collect();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            _query?.Dispose();
            _query = null;
        }
    }

    private void Collect()
    {
        if (_query is null || _query.IsClosed) return;
        if (PdhNative.PdhCollectQueryData(_query) == 0) _collects++;
        _lastCollectMs = _clock.ElapsedMilliseconds;
    }

    public bool IsReady { get { lock (_lock) return _collects >= 2; } }

    public Dictionary<string, double>?[] Sample()
    {
        lock (_lock)
        {
            if (_disposed || _query is null || _query.IsClosed) return new Dictionary<string, double>?[_counters.Length];
            try
            {
                long since = _clock.ElapsedMilliseconds - _lastCollectMs;
                if (_collects < 2 && since < PrimeGapMs)
                {
                    Thread.Sleep((int)(PrimeGapMs - since));
                    since = PrimeGapMs;
                }
                if (_collects < 2 || since >= _minIntervalMs)
                {
                    Collect();
                    for (int i = 0; i < _counters.Length; i++) _cache[i] = _counters[i] == IntPtr.Zero ? null : ReadArray(_counters[i]);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
            {
                _cache = new Dictionary<string, double>?[_counters.Length];
            }
            return (Dictionary<string, double>?[])_cache.Clone();
        }
    }

    private static Dictionary<string, double>? ReadArray(IntPtr counter)
    {
        uint size = 0, count = 0;
        uint rc = PdhNative.PdhGetFormattedCounterArray(counter, PdhNative.FmtDouble, ref size, ref count, IntPtr.Zero);
        if (rc != PdhNative.PdhMoreData || size == 0) return null;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            rc = PdhNative.PdhGetFormattedCounterArray(counter, PdhNative.FmtDouble, ref size, ref count, buf);
            if (rc != 0) return null;
            var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            int stride = Marshal.SizeOf<PdhNative.FmtItemDouble>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PdhNative.FmtItemDouble>(buf + i * stride);
                if (item.Status != 0 && item.Status != 1) continue; // VALID_DATA / NEW_DATA
                string? name = Marshal.PtrToStringUni(item.Name);
                if (name is null || double.IsNaN(item.Value) || double.IsInfinity(item.Value)) continue;
                result[name] = item.Value;
            }
            return result;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _query?.Dispose();
        }
    }

    // "0,12" (group,index) ordering; non-numeric names last.
    public static int InstanceOrder(string name)
    {
        var parts = name.Split(',');
        if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int g)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int i)) return g * 1000 + i;
        return int.MaxValue;
    }

    public static bool IsTotal(string name) => name.EndsWith("_Total", StringComparison.OrdinalIgnoreCase);

    public static double Clamp(double v) => v < 0 ? 0 : v > 100 ? 100 : v;
}

// cpu.load per logical processor: \Processor Information(*)\% Processor Utility, clamp 0..100, excludes _Total.
public sealed class PdhCpuCores : ICpuCores, ICpuUsageTotal, IDisposable
{
    private readonly PdhQuery _q = new(@"\Processor Information(*)\% Processor Utility");
    private readonly PdhQuery _t = new(@"\Processor Information(*)\% Processor Time");

    public bool IsReady => _q.IsReady;

    public bool IsUsageReady => _t.IsReady;

    public double? TotalProcessorTimePercent
    {
        get
        {
            var d = _t.Sample()[0];
            if (d is null) return null;
            foreach (var kv in d)
                if (PdhQuery.IsTotal(kv.Key)) return PdhQuery.Clamp(kv.Value);
            return null;
        }
    }

    public IReadOnlyList<double> LoadPercent
    {
        get
        {
            var d = _q.Sample()[0];
            var list = new List<double>();
            if (d is not null)
            {
                foreach (var kv in d.Where(k => !PdhQuery.IsTotal(k.Key)).OrderBy(k => PdhQuery.InstanceOrder(k.Key)))
                    list.Add(PdhQuery.Clamp(kv.Value));
            }
            // Not ready or counter absent: report zeros so core:N stays addressable.
            while (list.Count < Environment.ProcessorCount) list.Add(0.0);
            return list;
        }
    }

    public void Dispose()
    {
        _q.Dispose();
        _t.Dispose();
    }
}

// disk.activity source: \PhysicalDisk(*)\% Disk Time, clamp 0..100, excludes _Total. Temperature via StorageTemperature (DT1).
public sealed class PdhPhysicalDisk : IDisposable
{
    private sealed class Disk : IPhysicalDisk
    {
        public Disk(string id, double? activity) { HardwareId = id; ActivityPercent = activity; }
        public string HardwareId { get; }
        public double? TemperatureC => StorageTemperature.DiskNumberFromInstance(HardwareId) is int n ? TempCache.Get(n) : null;
        public double? ActivityPercent { get; }
    }

    private static readonly StorageTemperatureCache TempCache = new(StorageTemperature.Query, () => Environment.TickCount64);

    private readonly PdhQuery _q = new(@"\PhysicalDisk(*)\% Disk Time");

    public bool IsReady => _q.IsReady;

    public IReadOnlyList<IPhysicalDisk> Disks
    {
        get
        {
            var d = _q.Sample()[0];
            if (d is null) return Array.Empty<IPhysicalDisk>();
            return d.Where(k => !PdhQuery.IsTotal(k.Key)).OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                .Select(k => (IPhysicalDisk)new Disk(k.Key, PdhQuery.Clamp(k.Value))).ToList();
        }
    }

    public void Dispose() => _q.Dispose();
}

// Live IReadOnlyList view over PdhPhysicalDisk for PhysicalDiskProvider (position n = 1-based disk list).
public sealed class PdhPhysicalDiskList : IReadOnlyList<IPhysicalDisk>, IReadyGate, IDisposable
{
    private readonly PdhPhysicalDisk _disks;

    public PdhPhysicalDiskList(PdhPhysicalDisk disks) => _disks = disks;

    public bool IsReady => _disks.IsReady;
    public int Count => _disks.Disks.Count;
    public IPhysicalDisk this[int index] => _disks.Disks[index];
    public IEnumerator<IPhysicalDisk> GetEnumerator() => _disks.Disks.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    public void Dispose() => _disks.Dispose();
}

// cpu.clock primary-fallback seam: % Processor Performance x base Processor Frequency, mean over logical processors, MHz.
public interface IPdhCpuClock
{
    double? MeanMhz { get; }
}

public sealed class PdhCpuClock : IPdhCpuClock, IDisposable
{
    private readonly PdhQuery _q = new(
        @"\Processor Information(*)\% Processor Performance",
        @"\Processor Information(*)\Processor Frequency");

    public double? MeanMhz
    {
        get
        {
            var s = _q.Sample();
            var perf = s[0];
            var freq = s[1];
            if (perf is null || freq is null) return null;
            var values = new List<double>();
            foreach (var kv in perf)
            {
                if (PdhQuery.IsTotal(kv.Key) || !freq.TryGetValue(kv.Key, out double mhz)) continue;
                double v = kv.Value / 100.0 * mhz;
                if (v > 0) values.Add(v);
            }
            return values.Count == 0 ? null : values.Average();
        }
    }

    public void Dispose() => _q.Dispose();
}

// cpu.temp fallback seam (ACPI zone): \Thermal Zone Information(*)\Temperature (Kelvin) -> Celsius, highest zone.
public sealed record ThermalZoneReading(string Id, double? Celsius);

public interface IThermalZone
{
    double? HighestCelsius { get; }
    IReadOnlyList<ThermalZoneReading> Zones { get; }
}

public sealed class PdhThermalZone : IThermalZone, IDisposable
{
    private readonly PdhQuery _q = new(@"\Thermal Zone Information(*)\Temperature");

    public double? HighestCelsius
    {
        get
        {
            var d = _q.Sample()[0];
            if (d is null) return null;
            double? best = null;
            foreach (var kv in d)
            {
                if (kv.Value <= 0) continue;
                double c = kv.Value - 273.15;
                if (best is null || c > best) best = c;
            }
            return best;
        }
    }

    public IReadOnlyList<ThermalZoneReading> Zones
    {
        get
        {
            var d = _q.Sample()[0];
            if (d is null) return Array.Empty<ThermalZoneReading>();
            var list = new List<ThermalZoneReading>();
            foreach (var kv in d)
            {
                if (double.IsNaN(kv.Value) || kv.Value <= 0) continue;
                list.Add(new ThermalZoneReading(kv.Key, kv.Value - 273.15));
            }
            return list;
        }
    }

    public void Dispose() => _q.Dispose();
}
