// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace OpenTurzx.Core.Telemetry.Providers.Windows;

// S06 sec 2.2, 3.1 GPU seams: P-PDH GPU Engine / GPU Adapter Memory and P-DXGI adapter enumeration.

// Pure PDH aggregation for \GPU Engine(*)\Utilization Percentage (S06 sec 4 gpu.load).
// Per LUID: sum values per engtype, take max over engtypes, clamp 0..100. Instances without a LUID are ignored.
public static class GpuEngineAggregator
{
    private static readonly Regex EngType = new(@"engtype_(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IReadOnlyDictionary<string, double> LoadByLuid(IEnumerable<(string Instance, double Value)> samples)
    {
        var sums = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (inst, value) in samples)
        {
            var luid = GpuLuid.FromInstanceName(inst);
            if (luid is null) continue;
            var m = EngType.Match(inst);
            string type = m.Success ? m.Groups[1].Value : string.Empty;
            if (!sums.TryGetValue(luid, out var perType)) sums[luid] = perType = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            perType.TryGetValue(type, out var cur);
            perType[type] = cur + (double.IsNaN(value) ? 0 : value);
        }
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (luid, perType) in sums)
            result[luid] = Math.Clamp(perType.Values.Max(), 0.0, 100.0);
        return result;
    }
}

// LUID matching between PDH instance names and DXGI adapter LUIDs. Canonical form: 0x%08X_0x%08X (high_low), upper-case hex.
public static class GpuLuid
{
    private static readonly Regex Token = new(@"luid_0x([0-9A-Fa-f]{1,8})_0x([0-9A-Fa-f]{1,8})", RegexOptions.Compiled);

    public static string? FromInstanceName(string instanceName)
    {
        if (instanceName is null) return null;
        var m = Token.Match(instanceName);
        if (!m.Success) return null;
        return Format(unchecked((int)Convert.ToUInt32(m.Groups[1].Value, 16)), Convert.ToUInt32(m.Groups[2].Value, 16));
    }

    public static string Format(int highPart, uint lowPart) => $"0x{unchecked((uint)highPart):X8}_0x{lowPart:X8}";
}

// gpu.model normalisation (CEO ruling): keep vendor brand words, trim, collapse spaces.
public static class GpuModelName
{
    private static readonly Regex Brand = new(@"\bGeForce\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = Spaces.Replace(raw, " ").Trim();
        return s.Length == 0 ? null : s;
    }
}

// Integrated-GPU decision: D3D12 UMA flag when available, else the old dedicated-VRAM heuristic (<= 512 MB).
public static class GpuIntegratedClassifier
{
    public static bool Resolve(bool? uma, long dedicatedTotalMb) => uma ?? dedicatedTotalMb <= 512;
}

// D3D12CreateDevice(adapter, FL 11_0) + CheckFeatureSupport(D3D12_FEATURE_ARCHITECTURE).UMA. Null on any failure.
internal static unsafe class UmaProbe
{
    [DllImport("d3d12.dll")]
    private static extern int D3D12CreateDevice(IntPtr adapter, int minFeatureLevel, ref Guid riid, out IntPtr device);

    private static Guid IidDevice = new("189819f1-1db6-4b57-be54-1821339b85f7");

    public static bool? Query(IntPtr dxgiAdapter)
    {
        IntPtr dev = IntPtr.Zero;
        try
        {
            var iid = IidDevice;
            if (D3D12CreateDevice(dxgiAdapter, 0xb000, ref iid, out dev) < 0 || dev == IntPtr.Zero) return null;
            // ID3D12Device vtable: IUnknown 0-2, ID3D12Object 3-6, GetNodeCount 7 ... CheckFeatureSupport = 13.
            var check = (delegate* unmanaged[Stdcall]<IntPtr, int, void*, uint, int>)(*(IntPtr**)dev)[13];
            int* arch = stackalloc int[4]; // NodeIndex, TileBasedRenderer, UMA, CacheCoherentUMA
            arch[0] = 0; arch[1] = 0; arch[2] = 0; arch[3] = 0;
            if (check(dev, 2, arch, 16) < 0) return null;
            return arch[2] != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException or BadImageFormatException)
        { return null; }
        finally { if (dev != IntPtr.Zero) Marshal.Release(dev); }
    }
}

// Real P-DXGI + P-PDH adapter list. Software and Microsoft Basic Render adapters excluded (S06 sec 2.2).
public sealed unsafe class DxgiPdhGpuAdapters : IGpuAdapters, IReadyGate, IDisposable
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    private static Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private const uint FlagSoftware = 2;

    private sealed class Adapter : IGpuAdapter
    {
        private readonly DxgiPdhGpuAdapters _owner;
        public Adapter(DxgiPdhGpuAdapters o, string id, string desc, long total, string luid, bool integrated)
        { _owner = o; HardwareId = id; Description = desc; DedicatedTotalMb = total; Luid = luid; IsIntegrated = integrated; }
        // Resolved once at enumeration: D3D12 UMA flag, heuristic fallback (GpuIntegratedClassifier).
        public bool IsIntegrated { get; }
        public string Luid { get; }
        public string HardwareId { get; }
        public string Description { get; }
        public long DedicatedTotalMb { get; }
        public long DedicatedUsedMb => Math.Clamp(_owner._usedMb.TryGetValue(Luid, out var v) ? v : 0, 0, DedicatedTotalMb);
        public double? LoadPercent => _owner._load.TryGetValue(Luid, out var v) ? Math.Clamp(v, 0.0, 100.0) : null;
    }

    private readonly object _lock = new();
    private List<IGpuAdapter>? _list;
    private PdhQuery? _pdh;
    private Dictionary<string, long> _usedMb = new();
    private IReadOnlyDictionary<string, double> _load = new Dictionary<string, double>();
    private volatile bool _warmDone;
    private bool _disposed;

    public DxgiPdhGpuAdapters()
    {
        // Pre-warm DXGI + D3D12 UMA probe + PDH wildcard query off the 500 ms TelemetryEngine read thread
        // so cold OS boot never trips the 30 s circuit breaker.
        _ = System.Threading.Tasks.Task.Run(WarmUp);
    }

    public bool IsReady { get { lock (_lock) return _warmDone && (_pdh?.IsReady ?? false); } }

    public IReadOnlyList<IGpuAdapter> Adapters
    {
        get
        {
            if (!_warmDone)
            {
                lock (_lock) return _list?.ToList() ?? new List<IGpuAdapter>();
            }
            lock (_lock)
            {
                if (_disposed) return Array.Empty<IGpuAdapter>();
                try
                {
                    _list ??= Enumerate();
                    Refresh();
                    return _list.ToList();
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidOperationException or ArgumentException)
                {
                    return _list?.ToList() ?? new List<IGpuAdapter>();
                }
            }
        }
    }

    private void WarmUp()
    {
        List<IGpuAdapter>? enumerated = null;
        PdhQuery? pdh = null;
        try
        {
            enumerated = Enumerate();
            pdh = new PdhQuery(500, @"\GPU Adapter Memory(*)\Dedicated Usage", @"\GPU Engine(*)\Utilization Percentage");
            pdh.Sample();
            if (!pdh.IsReady)
            {
                System.Threading.Thread.Sleep(120);
                pdh.Sample();
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidOperationException or ArgumentException)
        {
            // Keep partial results; Refresh() will retry on subsequent ticks.
        }

        lock (_lock)
        {
            if (_disposed)
            {
                pdh?.Dispose();
                return;
            }
            _list = enumerated ?? _list ?? new List<IGpuAdapter>();
            if (pdh is not null)
            {
                _pdh?.Dispose();
                _pdh = pdh;
                try { Refresh(); } catch { }
            }
            _warmDone = true;
        }
    }

    private void Refresh()
    {
        _pdh ??= new PdhQuery(500, @"\GPU Adapter Memory(*)\Dedicated Usage", @"\GPU Engine(*)\Utilization Percentage");
        var s = _pdh.Sample();
        var used = new Dictionary<string, long>();
        if (s.Length > 0 && s[0] is { } mem)
            foreach (var (name, v) in mem)
            {
                var l = GpuLuid.FromInstanceName(name);
                if (l is not null) used[l] = (long)(v / (1024.0 * 1024.0));
            }
        _usedMb = used;
        _load = s.Length > 1 && s[1] is { } eng
            ? GpuEngineAggregator.LoadByLuid(eng.Select(kv => (kv.Key, kv.Value)))
            : new Dictionary<string, double>();
    }

    private List<IGpuAdapter> Enumerate()
    {
        var list = new List<IGpuAdapter>();
        var iid = IidFactory1;
        if (CreateDXGIFactory1(ref iid, out var factory) < 0 || factory == IntPtr.Zero) return list;
        try
        {
            // IDXGIFactory1 vtable: IUnknown 0-2, IDXGIObject 3-6, IDXGIFactory 7-11, EnumAdapters1 = 12.
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)factory)[12];
            for (uint i = 0; i < 64; i++)
            {
                IntPtr ad;
                if (enumAdapters1(factory, i, &ad) < 0) break;
                try
                {
                    AdapterDesc1 d = default;
                    // IDXGIAdapter1 vtable: IDXGIAdapter 7-9, GetDesc1 = 10.
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)(*(IntPtr**)ad)[10];
                    if (getDesc1(ad, &d) < 0) continue;
                    if ((d.Flags & FlagSoftware) != 0) continue;
                    if (d.VendorId == 0x1414 && d.DeviceId == 0x8C) continue;
                    string desc = new string(d.Description).TrimEnd((char)0);
                    if (string.IsNullOrWhiteSpace(desc) || desc.Contains("Microsoft Basic Render", StringComparison.OrdinalIgnoreCase)) continue;
                    string luid = GpuLuid.Format(d.LuidHigh, d.LuidLow);
                    string id = $"PCI\\VEN_{d.VendorId:X4}&DEV_{d.DeviceId:X4}&LUID_{luid}";
                    long totalMb = (long)((ulong)d.DedicatedVideoMemory / (1024UL * 1024UL));
                    bool integrated = GpuIntegratedClassifier.Resolve(UmaProbe.Query(ad), totalMb);
                    list.Add(new Adapter(this, id, desc, totalMb, luid, integrated));
                }
                finally { Marshal.Release(ad); }
            }
        }
        finally { Marshal.Release(factory); }
        return list;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _pdh?.Dispose();
        }
    }
}
