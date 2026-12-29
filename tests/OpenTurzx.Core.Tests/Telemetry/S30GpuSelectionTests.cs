// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S30 GPU selection (USER DECISION 2026-11-19, docs/specs/S30-gpu-selection.md): an empty sub resolves to the
// selected adapter, or to Automatic = first PCIe (discrete) adapter, else the integrated one. A saved card that
// disappears falls back to Automatic.
// Seam not yet in Core (reflection + existence asserts, so Core.Tests still compiles):
//   - OpenTurzx.Core.Telemetry.IGpuSelection with int? SelectedIndex (null = Automatic)
//   - IGpuAdapter.IsIntegrated (bool) so Automatic can prefer PCIe over the built-in GPU
// Fakes here set IsIntegrated as a plain property; production does not read it yet. RED. Fake OS and vendor data, headless.
public sealed class S30GpuSelectionTests
{
    private const string SelectionTypeName = "OpenTurzx.Core.Telemetry.IGpuSelection";

    private const string IntegratedHwId = "PCI\\VEN_8086&DEV_3E92&LUID_0x00000000_0x00000001";
    private const string PcieHwId = "PCI\\VEN_10DE&DEV_2702&LUID_0x00000000_0x00000002";

    private sealed class S30Gpu : IGpuAdapter
    {
        public S30Gpu(string hardwareId, bool integrated, double? load)
        {
            HardwareId = hardwareId;
            IsIntegrated = integrated;
            LoadPercent = load;
        }

        public string HardwareId { get; }
        public bool IsIntegrated { get; }
        public long DedicatedTotalMb => 8192;
        public long DedicatedUsedMb => 1024;
        public string Description => "Test GPU";
        public double? LoadPercent { get; }
    }

    private sealed class S30Selection : IGpuSelection
    {
        public S30Selection(int? i) { SelectedIndex = i; }
        public int? SelectedIndex { get; }
    }

    private sealed class S30Gpus : IGpuAdapters
    {
        public List<IGpuAdapter> Items { get; } = new();
        public IReadOnlyList<IGpuAdapter> Adapters => Items;
    }

    private sealed class S30Device : IGpuVendorDevice
    {
        public S30Device(int vendor, int device, double? temp, double? fan)
        {
            VendorId = vendor;
            DeviceId = device;
            TempC = temp;
            FanRpm = fan;
        }

        public int VendorId { get; }
        public int DeviceId { get; }
        public double? TempC { get; }
        public double? CoreClockMhz => null;
        public double? PowerMw => null;
        public double? FanRpm { get; }
    }

    private sealed class S30Vendor : IGpuVendorDevices
    {
        public string VendorLib => "nvidia";
        public bool IsLoaded => true;
        public List<IGpuVendorDevice> Items { get; } = new();
        public IReadOnlyList<IGpuVendorDevice> Devices => Items;
    }

    // Adapter #0 integrated (Intel 8086): temp 40 C, fan 0 rpm. Adapter #1 PCIe discrete (NVIDIA 10DE): temp 65 C, fan 1500 rpm, load 47 %.
    private static S30Vendor BothVendorDevices()
    {
        var v = new S30Vendor();
        v.Items.Add(new S30Device(0x8086, 0x3E92, 40.0, 0.0));
        v.Items.Add(new S30Device(0x10DE, 0x2702, 65.0, 1500.0));
        return v;
    }

    private static S30Gpus BothAdapters()
    {
        var g = new S30Gpus();
        g.Items.Add(new S30Gpu(IntegratedHwId, integrated: true, load: 3.0));
        g.Items.Add(new S30Gpu(PcieHwId, integrated: false, load: 47.0));
        return g;
    }

    // One engine read cycle: BeginTick (snapshot hook) then Read.
    private static object? ReadVendor(GpuVendorProvider provider, string key, string sub)
    {
        provider.BeginTick();
        return provider.Read(key, sub);
    }

    // Fails with a named seam when the selection contract is not in Core yet.
    private static void RequireSelectionSeam()
    {
        var t = typeof(GpuVendorProvider).Assembly.GetType(SelectionTypeName);
        Assert.True(t != null, "S30 seam missing: " + SelectionTypeName + " (SelectedIndex int?, null = Automatic)");
    }

    [Fact]
    public void Seam_IGpuSelection_and_IGpuAdapter_IsIntegrated_are_declared()
    {
        var t = typeof(GpuVendorProvider).Assembly.GetType(SelectionTypeName);
        Assert.True(t != null, "S30 seam missing: " + SelectionTypeName);
        Assert.NotNull(t!.GetProperty("SelectedIndex"));
        Assert.True(typeof(IGpuAdapter).GetProperty("IsIntegrated") != null, "S30 seam missing: IGpuAdapter.IsIntegrated");
    }

    [Fact]
    public void Automatic_EmptySub_PcieAdapter_GivesTempAndFan()
    {
        // Both adapters present, no selection (Automatic): "" must read adapter #1 (PCIe), not #0 or null.
        var adapters = BothAdapters();
        var provider = new GpuVendorProvider(adapters, BothVendorDevices());

        var temp = Assert.IsType<double>(ReadVendor(provider, "gpu.temp", ""));
        var fan = Assert.IsType<double>(ReadVendor(provider, "gpu.fan", ""));

        Assert.Equal(65.0, temp);
        Assert.Equal(1500.0, fan);
    }

    [Fact]
    public void Automatic_EmptySub_PcieAdapter_GivesGpuLoadViaGpuProvider()
    {
        // GpuProvider "" must resolve the same Automatic adapter (#1, load 47), not index 0 (load 3).
        var provider = new GpuProvider(BothAdapters());

        var load = Assert.IsType<double>(provider.Read("gpu.load", ""));

        Assert.Equal(47.0, load);
    }

    [Fact]
    public void Automatic_OnlyIntegrated_EmptySub_GivesAdapter0Temp()
    {
        // Only the built-in GPU present: Automatic falls back to adapter #0 (temp 40).
        var adapters = new S30Gpus();
        adapters.Items.Add(new S30Gpu(IntegratedHwId, integrated: true, load: 3.0));
        var vendor = new S30Vendor();
        vendor.Items.Add(new S30Device(0x8086, 0x3E92, 40.0, 0.0));
        var provider = new GpuVendorProvider(adapters, vendor);

        var temp = Assert.IsType<double>(ReadVendor(provider, "gpu.temp", ""));

        Assert.Equal(40.0, temp);
    }

    [Fact]
    public void Selected_Adapter0_EmptySub_ReadsAdapter0_TempFanLoad()
    {
        var sel = new S30Selection(0);
        var vendor = new GpuVendorProvider(BothAdapters(), BothVendorDevices(), sel);
        Assert.Equal(40.0, Assert.IsType<double>(ReadVendor(vendor, "gpu.temp", "")));
        Assert.Equal(0.0, Assert.IsType<double>(ReadVendor(vendor, "gpu.fan", "")));
        Assert.Equal(3.0, Assert.IsType<double>(new GpuProvider(BothAdapters(), sel).Read("gpu.load", "")));
    }

    [Fact]
    public void Selected_MissingAdapter_EmptySub_BehavesAsAutomatic()
    {
        var sel = new S30Selection(5);
        var vendor = new GpuVendorProvider(BothAdapters(), BothVendorDevices(), sel);
        Assert.Equal(65.0, Assert.IsType<double>(ReadVendor(vendor, "gpu.temp", "")));
        Assert.Equal(1500.0, Assert.IsType<double>(ReadVendor(vendor, "gpu.fan", "")));
        Assert.Equal(47.0, Assert.IsType<double>(new GpuProvider(BothAdapters(), sel).Read("gpu.load", "")));
    }
}
