// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.Globalization;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Telemetry.Providers;

// S06 GV1/GV2 (CEO rulings 2026-11-14): P-GPUVENDOR over several vendor library sources (NVML, ADLX); devices
// are merged in source order, adapters map by PCI VEN/DEV + ordinal across the merged list.

// One vendor device as reported by the vendor library seam (NVML in GV1). Units: C, MHz, mW, rpm, V.
public interface IGpuVendorDevice
{
    int VendorId { get; }
    int DeviceId { get; }
    double? TempC { get; }
    double? CoreClockMhz { get; }
    double? PowerMw { get; }
    double? FanRpm { get; }
    // T851: GPU core voltage in volts (0..3 V); null = not reported by the device.
    double? VoltageV => null;
}

// Vendor library seam. IsLoaded = library loaded and initialised (Probe source).
// IsPendingInit = vendor library exists on disk, initialising lazily after cold OS boot.
public interface IGpuVendorDevices
{
    string VendorLib { get; }
    bool IsLoaded { get; }
    bool IsPendingInit => false;
    IReadOnlyList<IGpuVendorDevice> Devices { get; }
}

public sealed class GpuVendorProvider : DerivedTelemetryProvider
{
    private readonly IGpuAdapters _adapters;
    private readonly IReadOnlyList<IGpuVendorDevices> _sources;
    private IReadOnlyList<IGpuVendorDevice>? _snapshot;
    private readonly IGpuSelection _selection;
    private const string Missing = "vendor-lib-missing";

    public GpuVendorProvider(IGpuAdapters adapters, IGpuVendorDevices devices, IGpuSelection? selection = null)
        : this(adapters, new[] { devices }, selection) { }

    public GpuVendorProvider(IGpuAdapters adapters, IReadOnlyList<IGpuVendorDevices> sources, IGpuSelection? selection = null)
        : base("gpu-vendor", "gpu.temp", "gpu.clock", "gpu.clock.ghz", "gpu.power", "gpu.fan", "gpu.voltage")
    {
        _adapters = adapters;
        _sources = sources;
        _selection = selection ?? AutomaticGpuSelection.Instance;
    }

    // Names of the loaded sources, comma separated (all sources when none is loaded).
    public string VendorLib
    {
        get
        {
            var loaded = new List<string>();
            var all = new List<string>();
            foreach (var src in _sources)
            {
                try
                {
                    var n = src.VendorLib;
                    all.Add(n);
                    if (src.IsLoaded) loaded.Add(n);
                }
                catch { }
            }
            return string.Join(",", loaded.Count > 0 ? loaded : all);
        }
    }
    public override bool NeedsAdmin => false;
    public override bool IsRing0 => false;

    public override ProbeResult Probe()
    {
        foreach (var src in _sources)
        {
            try { if (src.IsLoaded || src.IsPendingInit) return new ProbeResult(true, ""); } catch { }
        }
        return new ProbeResult(false, Missing);
    }

    public override void BeginTick()
    {
        var merged = new List<IGpuVendorDevice>();
        foreach (var src in _sources)
        {
            try { merged.AddRange(src.Devices); }
            catch { }
        }
        _snapshot = merged;
    }

    public override object? Read(string key, string sub)
    {
        try
        {
            if (_adapters is IReadyGate gate && !gate.IsReady) return TelemetryReadSignal.NotReady;
            var snap = _snapshot;
            if (snap == null) return null;
            if (snap.Count == 0)
            {
                foreach (var src in _sources)
                {
                    try { if (src.IsPendingInit) return TelemetryReadSignal.NotReady; } catch { }
                }
            }
            var list = _adapters.Adapters;
            if (GpuIndexResolver.Resolve(sub, list, _selection) is not int index) return null;
            if (index >= list.Count) return null;
            if (!TryParseIds(list[index].HardwareId, out var ven, out var dev)) return null;

            var ordinal = 0;
            for (var i = 0; i < index; i++)
                if (TryParseIds(list[i].HardwareId, out var v, out var d) && v == ven && d == dev) ordinal++;

            IGpuVendorDevice? match = null;
            var seen = 0;
            foreach (var vd in snap)
            {
                if (vd.VendorId != ven || vd.DeviceId != dev) continue;
                if (seen++ == ordinal) { match = vd; break; }
            }
            if (match == null) return null;

            return key switch
            {
                "gpu.temp" => match.TempC,
                "gpu.clock" => match.CoreClockMhz,
                "gpu.clock.ghz" => match.CoreClockMhz / 1000.0,
                "gpu.power" => match.PowerMw / 1000.0,
                "gpu.fan" => match.FanRpm,
                "gpu.voltage" => match.VoltageV,
                _ => null,
            };
        }
        catch { return null; }
    }

    private static bool TryParseIds(string? hw, out int ven, out int dev)
    {
        ven = dev = 0;
        if (string.IsNullOrEmpty(hw)) return false;
        return TryHex(hw, "VEN_", out ven) && TryHex(hw, "DEV_", out dev);
    }

    private static bool TryHex(string s, string tag, out int value)
    {
        value = 0;
        var i = s.IndexOf(tag, System.StringComparison.OrdinalIgnoreCase);
        if (i < 0 || i + tag.Length + 4 > s.Length) return false;
        return int.TryParse(s.AsSpan(i + tag.Length, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}
