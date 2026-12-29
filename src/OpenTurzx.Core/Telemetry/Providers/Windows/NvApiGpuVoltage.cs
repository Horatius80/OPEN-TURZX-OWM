// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

internal interface INvApiCalls : IDisposable
{
    IReadOnlyList<nint> EnumGpus();
    uint? BusId(nint gpu);
    ulong? CoreMicrovolts(nint gpu);
}

// NVAPI core voltage, read-only (NVML has no voltage query). Loads only the full System32 nvapi64.dll path.
// Every failure yields null; nothing throws.
internal sealed class NvApiGpuVoltage : IDisposable
{
    private const string LibName = "nvapi64.dll";
    private const double MaxVolts = 3.0;

    private INvApiCalls? _calls;

    public NvApiGpuVoltage(INvApiCalls? calls) => _calls = calls;

    public static NvApiGpuVoltage Open(string libraryPath)
    {
        try { return new NvApiGpuVoltage(NativeCalls.TryCreate(libraryPath)); }
        catch { return new NvApiGpuVoltage(null); }
    }

    public static string BuildLibraryPath(string systemDirectory) => Path.Combine(systemDirectory, LibName);

    // Accepts only <systemDirectory>\nvapi64.dll, fully qualified, no dot segments, no UNC.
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

    public static double? ToVolts(ulong microvolts)
    {
        if (microvolts == 0) return null;
        var volts = microvolts / 1e6;
        return volts > MaxVolts ? null : volts;
    }

    // The GPU is matched by PCI bus id; no match or an ambiguous match yields null.
    public double? ReadVoltageV(uint pciBus)
    {
        var calls = _calls;
        if (calls == null) return null;
        try
        {
            nint match = 0;
            var matches = 0;
            foreach (var gpu in calls.EnumGpus())
            {
                if (calls.BusId(gpu) != pciBus) continue;
                match = gpu;
                matches++;
            }
            if (matches != 1) return null;
            return calls.CoreMicrovolts(match) is { } microvolts ? ToVolts(microvolts) : null;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        var calls = _calls;
        _calls = null;
        calls?.Dispose();
    }

    private sealed unsafe class NativeCalls : INvApiCalls
    {
        private const int NvApiOk = 0;
        private const int MaxPhysicalGpus = 64;
        private const uint IdInitialize = 22079528;
        private const uint IdEnumPhysicalGpus = 3853292063;
        private const uint IdGetBusId = 467712229;
        private const uint IdClientVoltRailsGetStatus = 1180670927;

        // Volt rails status: 76 bytes, version word at 0, core microvolts low at 40 and high at 44.
        private const int StatusSize = 76;
        private const uint StatusVersion = StatusSize | (1 << 16);
        private const int LowOffset = 40;
        private const int HighOffset = 44;

        private nint _lib;
        private delegate* unmanaged[Cdecl]<nint*, int*, int> _enumGpus;
        private delegate* unmanaged[Cdecl]<nint, uint*, int> _getBusId;
        private delegate* unmanaged[Cdecl]<nint, void*, int> _getVoltStatus;

        public static NativeCalls? TryCreate(string path)
        {
            if (!IsAllowedLibraryPath(path, Environment.SystemDirectory) || !File.Exists(path)) return null;
            if (!NativeLibrary.TryLoad(path, out var lib)) return null;
            var calls = new NativeCalls { _lib = lib };
            if (calls.Bind()) return calls;
            calls.Dispose();
            return null;
        }

        private bool Bind()
        {
            if (!NativeLibrary.TryGetExport(_lib, "nvapi_QueryInterface", out var export)) return false;
            var query = (delegate* unmanaged[Cdecl]<uint, nint>)export;
            var initialize = (delegate* unmanaged[Cdecl]<int>)query(IdInitialize);
            _enumGpus = (delegate* unmanaged[Cdecl]<nint*, int*, int>)query(IdEnumPhysicalGpus);
            _getBusId = (delegate* unmanaged[Cdecl]<nint, uint*, int>)query(IdGetBusId);
            _getVoltStatus = (delegate* unmanaged[Cdecl]<nint, void*, int>)query(IdClientVoltRailsGetStatus);
            if (initialize == null || _enumGpus == null || _getBusId == null || _getVoltStatus == null) return false;
            return initialize() == NvApiOk;
        }

        public IReadOnlyList<nint> EnumGpus()
        {
            if (_lib == 0) return Array.Empty<nint>();
            var handles = stackalloc nint[MaxPhysicalGpus];
            var count = 0;
            if (_enumGpus(handles, &count) != NvApiOk || count <= 0 || count > MaxPhysicalGpus) return Array.Empty<nint>();
            return new ReadOnlySpan<nint>(handles, count).ToArray();
        }

        public uint? BusId(nint gpu)
        {
            if (_lib == 0) return null;
            uint busId = 0;
            return _getBusId(gpu, &busId) == NvApiOk ? busId : null;
        }

        public ulong? CoreMicrovolts(nint gpu)
        {
            if (_lib == 0) return null;
            var status = stackalloc byte[StatusSize];
            new Span<byte>(status, StatusSize).Clear();
            *(uint*)status = StatusVersion;
            if (_getVoltStatus(gpu, status) != NvApiOk) return null;
            return ((ulong)*(uint*)(status + HighOffset) << 32) | *(uint*)(status + LowOffset);
        }

        public void Dispose()
        {
            if (_lib == 0) return;
            var lib = _lib;
            _lib = 0;
            _enumGpus = null; _getBusId = null; _getVoltStatus = null;
            NativeLibrary.Free(lib);
        }
    }
}
