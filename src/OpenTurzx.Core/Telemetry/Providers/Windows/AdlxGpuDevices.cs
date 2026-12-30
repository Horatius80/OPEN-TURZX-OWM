// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S06 GV2 ADLX binding. Interface layouts (vtable slot order, counting IADLXInterface Acquire/Release/QueryInterface
// first, except IADLXSystem which has no Acquire/Release) were derived from the ADLX SDK public headers, MIT.
// Only own declarations (function-pointer slot indices) are used. Loads only the full System32 amdadlx64.dll path.
// Every failing call yields null for that value; nothing throws. All acquired interfaces are released and
// ADLXTerminate is called on dispose. See docs\work-notes\s06-adlx.md.
internal record struct AdlxEntryPoints(nint Library, nint QueryFullVersion, nint Initialize, nint Terminate, Action<nint>? FreeLibrary);

public sealed unsafe class AdlxGpuDevices : IGpuVendorDevices, IDisposable
{
    private const string LibName = "amdadlx64.dll";
    private const int AdlxOk = 0;
    // IADLXSystem (no IADLXInterface base): 0 GetHybridGraphicsType, 1 GetGPUs, 9 GetPerformanceMonitoringServices.
    private const int SysGetGpus = 1, SysGetPerfServices = 9;
    // IADLXInterface: 0 Acquire, 1 Release, 2 QueryInterface.
    private const int SlotRelease = 1;
    // IADLXGPUList: 3 Size, 7 At(location, IADLXInterface**).
    private const int ListSize = 3, ListAt = 7;
    // IADLXGPU: 3 VendorId, 14 DeviceId (both const char** hex strings).
    private const int GpuVendorId = 3, GpuDeviceId = 14;
    // IADLXPerformanceMonitoringServices: 18 GetCurrentGPUMetrics, 21 GetSupportedGPUMetrics.
    private const int PerfGetMetrics = 18, PerfGetSupported = 21;
    // IADLXGPUMetricsSupport: 4 Clock, 6 Temperature, 8 Power, 9 TotalBoardPower, 10 FanSpeed.
    private const int SupClock = 4, SupTemp = 6, SupPower = 8, SupTbp = 9, SupFan = 10;
    // IADLXGPUMetrics: 5 GPUClockSpeed(int MHz), 7 GPUTemperature(double C), 9 GPUPower(double W),
    // 10 GPUTotalBoardPower(double W), 11 GPUFanSpeed(int RPM).
    private const int MClock = 5, MTemp = 7, MPower = 9, MTbp = 10, MFan = 11;

    private const long BootRetryIntervalMs = 2_000;
    private const long BootRetryWindowMs = 30_000;

    private readonly AdlxRuntime _rt = AdlxRuntime.Shared;
    private readonly string? _libraryPath;
    private readonly long _bootDeadlineMs;
    private bool _acquired;
    private bool _pendingInit;
    private long _nextRetryMs;
    private bool _disposed;

    public AdlxGpuDevices() : this(BuildLibraryPath(Environment.SystemDirectory)) { }

    internal AdlxGpuDevices(AdlxEntryPoints entry) => Acquire(() => entry);

    public AdlxGpuDevices(string libraryPath)
    {
        _libraryPath = libraryPath;
        _bootDeadlineMs = Environment.TickCount64 + BootRetryWindowMs;
        Acquire(() => LoadEntry(libraryPath));
        if (!_acquired && IsAllowedLibraryPath(libraryPath, Environment.SystemDirectory) && File.Exists(libraryPath))
        {
            _pendingInit = true;
            _nextRetryMs = Environment.TickCount64 + BootRetryIntervalMs;
        }
    }

    private void Acquire(Func<AdlxEntryPoints?> factory)
    {
        try { _acquired = _rt.Acquire(factory); }
        catch { _acquired = false; }
    }

    public static string BuildLibraryPath(string systemDirectory) => Path.Combine(systemDirectory, LibName);

    // Accepts only <systemDirectory>\amdadlx64.dll, fully qualified, no dot segments, no UNC.
    public static bool IsAllowedLibraryPath(string path, string systemDirectory)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(systemDirectory)) return false;
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            if (path.Contains(@"\..\", StringComparison.Ordinal) || path.Contains(@"\.\", StringComparison.Ordinal)) return false;
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            if (dir == null) return false;
            var sys = Path.TrimEndingDirectorySeparator(Path.GetFullPath(systemDirectory));
            return string.Equals(dir, sys, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetFileName(full), LibName, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // Parses an ADLX hex id string ("1002", "0x13C0"); -1 when invalid.
    public static int ParseHexId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1;
        var t = text.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t.Substring(2);
        if (t.Length == 0 || t.Length > 8) return -1;
        return int.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : -1;
    }

    public static double? WattsToMilliwatts(double watts) =>
        double.IsNaN(watts) || double.IsInfinity(watts) || watts < 0 ? null : watts * 1000.0;

    internal static void** Vt(nint o) => *(void***)o;

    // Returns the slot function pointer, or null when the object, its vtable or the slot is null.
    internal static void* Slot(nint o, int slot)
    {
        if (o == 0) return null;
        var vt = Vt(o);
        return vt == null ? null : vt[slot];
    }

    internal static void ReleaseObj(nint o)
    {
        var f = Slot(o, SlotRelease);
        if (f == null) return;
        try { ((delegate* unmanaged[Stdcall]<nint, int>)f)(o); } catch { }
    }

    private static int Call(nint o, int slot, nint a)
    {
        var f = Slot(o, slot);
        return f == null ? -1 : ((delegate* unmanaged[Stdcall]<nint, nint, int>)f)(o, a);
    }

    private static int Call(nint o, int slot, nint a, nint b)
    {
        var f = Slot(o, slot);
        return f == null ? -1 : ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)f)(o, a, b);
    }

    private static AdlxEntryPoints? LoadEntry(string path)
    {
        if (!IsAllowedLibraryPath(path, Environment.SystemDirectory) || !File.Exists(path)) return null;
        if (!NativeLibrary.TryLoad(path, out var lib) || lib == 0) return null;
        nint Exp(string n) => NativeLibrary.TryGetExport(lib, n, out var p) ? p : 0;
        var e = new AdlxEntryPoints(lib, Exp("ADLXQueryFullVersion"), Exp("ADLXInitialize"), Exp("ADLXTerminate"), null);
        if (e.QueryFullVersion == 0 || e.Initialize == 0 || e.Terminate == 0)
        {
            try { NativeLibrary.Free(lib); } catch { }
            return null;
        }
        return e;
    }

    // Process-wide ADLX runtime: initialized once, torn down when the last instance disposes.
    internal sealed class AdlxRuntime
    {
        internal static readonly AdlxRuntime Shared = new();
        private const long RetryDelayMs = 30_000;
        private readonly object _gate = new();
        private int _refs;
        private bool _hasEntry;
        private AdlxEntryPoints _entry;
        private nint _system, _perf;
        private bool _alive;
        private bool _stale;
        private long _retryAt;

        internal bool Acquire(Func<AdlxEntryPoints?> factory)
        {
            lock (_gate)
            {
                if (_refs == 0)
                {
                    var e = factory();
                    if (e is not AdlxEntryPoints entry) return false;
                    _entry = entry; _hasEntry = true;
                    if (!Init()) { CloseAll(); return false; }
                }
                else if (!_alive && !_stale) return false;
                _refs++;
                return true;
            }
        }

        internal bool IsAlive(bool acquired)
        {
            lock (_gate) return acquired && _refs > 0 && _alive;
        }

        internal void Release()
        {
            lock (_gate)
            {
                if (_refs == 0) return;
                if (--_refs == 0) CloseAll();
            }
        }

        // Reads under the lock while the runtime is alive; re-initializes lazily after a failed metrics read.
        internal IReadOnlyList<IGpuVendorDevice> Run(AdlxGpuDevices owner)
        {
            lock (_gate)
            {
                if (_refs == 0 || !_hasEntry) return Array.Empty<IGpuVendorDevice>();
                if (_stale && Environment.TickCount64 >= _retryAt)
                {
                    _stale = false;
                    Teardown();
                    if (!Init()) MarkStale();
                }
                if (!_alive || _system == 0 || _perf == 0) return Array.Empty<IGpuVendorDevice>();
                try
                {
                    var res = owner.Read(_system, _perf, out var failed);
                    if (failed) MarkStale();
                    return res;
                }
                catch { return Array.Empty<IGpuVendorDevice>(); }
            }
        }

        private void MarkStale() { _stale = true; _retryAt = Environment.TickCount64 + RetryDelayMs; }

        private bool Init()
        {
            var e = _entry;
            if (e.QueryFullVersion == 0 || e.Initialize == 0 || e.Terminate == 0) return false;
            ulong ver = 0;
            if (((delegate* unmanaged<ulong*, int>)e.QueryFullVersion)(&ver) != AdlxOk) return false;
            nint sys = 0;
            if (((delegate* unmanaged<ulong, nint*, int>)e.Initialize)(ver, &sys) != AdlxOk || sys == 0) return false;
            _system = sys;
            _alive = true;
            nint perf = 0;
            if (Call(sys, SysGetPerfServices, (nint)(&perf)) != AdlxOk || perf == 0) { Teardown(); return false; }
            _perf = perf;
            return true;
        }

        // Releases perf services and terminates ADLX; the library stays loaded.
        private void Teardown()
        {
            if (_perf != 0) ReleaseObj(_perf);
            _perf = 0;
            _system = 0; // IADLXSystem has no Release; ADLXTerminate tears the runtime down.
            if (_alive && _entry.Terminate != 0) { try { ((delegate* unmanaged<int>)_entry.Terminate)(); } catch { } }
            _alive = false;
        }

        private void CloseAll()
        {
            Teardown();
            _stale = false;
            if (_hasEntry && _entry.Library != 0)
            {
                try { if (_entry.FreeLibrary != null) _entry.FreeLibrary(_entry.Library); else NativeLibrary.Free(_entry.Library); } catch { }
            }
            _entry = default; _hasEntry = false;
        }
    }

    public string VendorLib => "amd";

    public bool IsLoaded { get { lock (this) return !_disposed && _rt.IsAlive(_acquired); } }

    public bool IsPendingInit
    {
        get
        {
            lock (this)
            {
                if (_disposed || _acquired || !_pendingInit) return false;
                if (Environment.TickCount64 >= _bootDeadlineMs) { _pendingInit = false; return false; }
                return true;
            }
        }
    }

    public IReadOnlyList<IGpuVendorDevice> Devices
    {
        get
        {
            lock (this)
            {
                if (_disposed) return Array.Empty<IGpuVendorDevice>();
                if (!_acquired && _pendingInit && _libraryPath is not null)
                {
                    long now = Environment.TickCount64;
                    if (now >= _bootDeadlineMs)
                    {
                        _pendingInit = false;
                    }
                    else if (now >= _nextRetryMs)
                    {
                        _nextRetryMs = now + BootRetryIntervalMs;
                        Acquire(() => LoadEntry(_libraryPath));
                        if (_acquired) _pendingInit = false;
                    }
                }
                if (!_acquired) return Array.Empty<IGpuVendorDevice>();
                return _rt.Run(this);
            }
        }
    }

    private IReadOnlyList<IGpuVendorDevice> Read(nint system, nint perf, out bool failed)
    {
        failed = false;
        nint list = 0;
        if (Call(system, SysGetGpus, (nint)(&list)) != AdlxOk || list == 0) return Array.Empty<IGpuVendorDevice>();
        try
        {
            var sizeFn = Slot(list, ListSize);
            var atFn = Slot(list, ListAt);
            if (sizeFn == null || atFn == null) return Array.Empty<IGpuVendorDevice>();
            var count = ((delegate* unmanaged[Stdcall]<nint, uint>)sizeFn)(list);
            if (count == 0 || count > 64) return Array.Empty<IGpuVendorDevice>();
            var res = new List<IGpuVendorDevice>((int)count);
            for (uint i = 0; i < count; i++)
            {
                nint g = 0;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)atFn)(list, i, &g) != AdlxOk || g == 0) continue;
                try
                {
                    var ven = ReadId(g, GpuVendorId);
                    var dev = ReadId(g, GpuDeviceId);
                    if (ven < 0 || dev < 0) continue;
                    res.Add(ReadMetrics(perf, g, ven, dev, ref failed));
                }
                finally { ReleaseObj(g); }
            }
            return res;
        }
        finally { ReleaseObj(list); }
    }

    private static int ReadId(nint gpu, int slot)
    {
        nint p = 0;
        if (Call(gpu, slot, (nint)(&p)) != AdlxOk || p == 0) return -1;
        return ParseHexId(Marshal.PtrToStringAnsi(p));
    }

    private static IGpuVendorDevice ReadMetrics(nint perf, nint gpu, int ven, int dev, ref bool failed)
    {
        nint sup = 0, m = 0;
        try
        {
            if (Call(perf, PerfGetSupported, gpu, (nint)(&sup)) != AdlxOk) { sup = 0; failed = true; }
            if (Call(perf, PerfGetMetrics, gpu, (nint)(&m)) != AdlxOk) { m = 0; failed = true; }
            if (m == 0) return new Dev(ven, dev, null, null, null, null);
            double? temp = Supported(sup, SupTemp) ? Dbl(m, MTemp) : null;
            double? clock = Supported(sup, SupClock) ? Int(m, MClock) : null;
            double? fan = Supported(sup, SupFan) ? Int(m, MFan) : null;
            double? watts = Supported(sup, SupPower) ? Dbl(m, MPower) : null;
            if (watts == null && Supported(sup, SupTbp)) watts = Dbl(m, MTbp);
            return new Dev(ven, dev, temp, clock, watts is double w ? WattsToMilliwatts(w) : null, fan);
        }
        catch { return new Dev(ven, dev, null, null, null, null); }
        finally { ReleaseObj(m); ReleaseObj(sup); }
    }

    private static bool Supported(nint sup, int slot)
    {
        if (sup == 0) return false;
        try { byte b = 0; return Call(sup, slot, (nint)(&b)) == AdlxOk && b != 0; }
        catch { return false; }
    }

    private static double? Dbl(nint m, int slot)
    {
        try { double d = 0; return Call(m, slot, (nint)(&d)) == AdlxOk && !double.IsNaN(d) ? d : null; }
        catch { return null; }
    }

    private static double? Int(nint m, int slot)
    {
        try { int v = 0; return Call(m, slot, (nint)(&v)) == AdlxOk ? v : null; }
        catch { return null; }
    }

    public void Dispose()
    {
        lock (this)
        {
            if (_disposed) return;
            _disposed = true;
            if (_acquired) { _acquired = false; _rt.Release(); }
        }
    }

    private sealed record Dev(int VendorId, int DeviceId, double? TempC, double? CoreClockMhz, double? PowerMw, double? FanRpm) : IGpuVendorDevice;
}
