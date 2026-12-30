// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S06 GV1 NVML binding (public NVML C API, bound via function pointers). Loads only the full System32 nvml.dll
// path (no search-path lookup). Every failing call yields null for that value; nothing throws.
public sealed unsafe class NvmlGpuDevices : IGpuVendorDevices, IDisposable
{
    private const string LibName = "nvml.dll";
    private const int NvmlSuccess = 0;
    private const long BootRetryIntervalMs = 2_000;
    private const long BootRetryWindowMs = 30_000;

    private readonly object _gate = new();
    private readonly string _libraryPath;
    private readonly long _bootDeadlineMs;
    private nint _lib;
    private bool _inited;
    private bool _pendingInit;
    private long _nextRetryMs;
    private bool _disposed;
    private NvApiGpuVoltage? _volt;
    private delegate* unmanaged<int> _shutdown;
    private delegate* unmanaged<uint*, int> _getCount;
    private delegate* unmanaged<uint, nint*, int> _getHandle;
    private delegate* unmanaged<nint, byte*, int> _getPci;
    private delegate* unmanaged<nint, int, uint*, int> _getTemp;
    private delegate* unmanaged<nint, int, uint*, int> _getClock;
    private delegate* unmanaged<nint, uint*, int> _getPower;
    private delegate* unmanaged<nint, uint*, int> _getFanRpm;

    public NvmlGpuDevices() : this(BuildLibraryPath(Environment.SystemDirectory)) { }

    public NvmlGpuDevices(string libraryPath)
    {
        _libraryPath = libraryPath;
        _bootDeadlineMs = Environment.TickCount64 + BootRetryWindowMs;
        try { Load(libraryPath); }
        catch { Cleanup(); }
        if (!_inited && IsAllowedLibraryPath(libraryPath, Environment.SystemDirectory) && File.Exists(libraryPath))
        {
            _pendingInit = true;
            _nextRetryMs = Environment.TickCount64 + BootRetryIntervalMs;
        }
    }

    public static string BuildLibraryPath(string systemDirectory) => Path.Combine(systemDirectory, LibName);

    // Accepts only <systemDirectory>\nvml.dll, fully qualified, no dot segments, no UNC.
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

    private void Load(string path)
    {
        if (!IsAllowedLibraryPath(path, Environment.SystemDirectory) || !File.Exists(path)) return;
        if (!NativeLibrary.TryLoad(path, out _lib)) { _lib = 0; return; }
        var init = (delegate* unmanaged<int>)Export("nvmlInit_v2");
        _shutdown = (delegate* unmanaged<int>)Export("nvmlShutdown");
        _getCount = (delegate* unmanaged<uint*, int>)Export("nvmlDeviceGetCount_v2");
        _getHandle = (delegate* unmanaged<uint, nint*, int>)Export("nvmlDeviceGetHandleByIndex_v2");
        _getPci = (delegate* unmanaged<nint, byte*, int>)Export("nvmlDeviceGetPciInfo_v3");
        if (_getPci == null) _getPci = (delegate* unmanaged<nint, byte*, int>)Export("nvmlDeviceGetPciInfo_v2");
        _getTemp = (delegate* unmanaged<nint, int, uint*, int>)Export("nvmlDeviceGetTemperature");
        _getClock = (delegate* unmanaged<nint, int, uint*, int>)Export("nvmlDeviceGetClockInfo");
        _getPower = (delegate* unmanaged<nint, uint*, int>)Export("nvmlDeviceGetPowerUsage");
        _getFanRpm = (delegate* unmanaged<nint, uint*, int>)Export("nvmlDeviceGetFanSpeedRPM");
        if (init == null || _shutdown == null || _getCount == null || _getHandle == null || _getPci == null) { Cleanup(); return; }
        if (init() != NvmlSuccess) { Cleanup(); return; }
        _inited = true;
        _volt = NvApiGpuVoltage.Open(NvApiGpuVoltage.BuildLibraryPath(Environment.SystemDirectory));
    }

    private void* Export(string name) =>
        NativeLibrary.TryGetExport(_lib, name, out var p) ? (void*)p : null;

    public string VendorLib => "nvidia";

    public bool IsLoaded { get { lock (_gate) return _inited && !_disposed; } }

    public bool IsPendingInit
    {
        get
        {
            lock (_gate)
            {
                if (_disposed || _inited || !_pendingInit) return false;
                if (Environment.TickCount64 >= _bootDeadlineMs) { _pendingInit = false; return false; }
                return true;
            }
        }
    }

    public IReadOnlyList<IGpuVendorDevice> Devices
    {
        get
        {
            lock (_gate)
            {
                if (_disposed) return Array.Empty<IGpuVendorDevice>();
                if (!_inited && _pendingInit)
                {
                    long now = Environment.TickCount64;
                    if (now >= _bootDeadlineMs)
                    {
                        _pendingInit = false;
                    }
                    else if (now >= _nextRetryMs)
                    {
                        _nextRetryMs = now + BootRetryIntervalMs;
                        try { Load(_libraryPath); }
                        catch { Cleanup(); }
                        if (_inited) _pendingInit = false;
                    }
                }
                if (!_inited) return Array.Empty<IGpuVendorDevice>();
                try { return Read(); }
                catch { return Array.Empty<IGpuVendorDevice>(); }
            }
        }
    }

    private IReadOnlyList<IGpuVendorDevice> Read()
    {
        uint count = 0;
        if (_getCount(&count) != NvmlSuccess || count == 0 || count > 64) return Array.Empty<IGpuVendorDevice>();
        var list = new List<IGpuVendorDevice>((int)count);
        byte* pci = stackalloc byte[128];
        for (uint i = 0; i < count; i++)
        {
            nint h = 0;
            if (_getHandle(i, &h) != NvmlSuccess || h == 0) continue;
            // nvmlPciInfo_t: busIdLegacy[16], domain, bus, device, pciDeviceId (offset 28), pciSubSystemId, busId[32].
            for (var k = 0; k < 128; k++) pci[k] = 0;
            if (_getPci(h, pci) != NvmlSuccess) continue;
            var pciId = *(uint*)(pci + 28);
            var bus = *(uint*)(pci + 20);
            list.Add(new Dev((int)(pciId & 0xFFFF), (int)(pciId >> 16),
                Query(_getTemp, h, 0), Query(_getClock, h, 0), QueryPower(h), QueryFan(h), _volt?.ReadVoltageV(bus)));
        }
        return list;
    }

    private static double? Query(delegate* unmanaged<nint, int, uint*, int> fn, nint h, int kind)
    {
        if (fn == null) return null;
        try { uint v = 0; return fn(h, kind, &v) == NvmlSuccess ? v : null; }
        catch { return null; }
    }

    private double? QueryPower(nint h)
    {
        if (_getPower == null) return null;
        try { uint v = 0; return _getPower(h, &v) == NvmlSuccess ? v : null; }
        catch { return null; }
    }

    // nvmlFanSpeedInfo_t { uint version; uint fan; uint speed; }, version = sizeof | (1 << 24).
    private double? QueryFan(nint h)
    {
        if (_getFanRpm == null) return null;
        try
        {
            uint* info = stackalloc uint[3];
            info[0] = 12u | (1u << 24); info[1] = 0; info[2] = 0;
            return _getFanRpm(h, info) == NvmlSuccess ? info[2] : null;
        }
        catch { return null; }
    }

    private void Cleanup()
    {
        if (_inited && _shutdown != null) { try { _shutdown(); } catch { } }
        _inited = false;
        _volt?.Dispose();
        _volt = null;
        if (_lib != 0) { try { NativeLibrary.Free(_lib); } catch { } _lib = 0; }
        _shutdown = null; _getCount = null; _getHandle = null; _getPci = null;
        _getTemp = null; _getClock = null; _getPower = null; _getFanRpm = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Cleanup();
        }
    }

    private sealed record Dev(int VendorId, int DeviceId, double? TempC, double? CoreClockMhz, double? PowerMw, double? FanRpm, double? VoltageV) : IGpuVendorDevice;
}
