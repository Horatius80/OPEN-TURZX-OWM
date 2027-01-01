// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Telemetry.Providers;

namespace OpenTurzx.App.Tests.Shell;

// Shared test default for ComposeOptions.GpuVendorDevices: every Compose call in tests gets this instead of the
// real NVML/ADLX vendor libraries (native loads crash the test host). DevicesReads counts telemetry sampling.
// S30: optional device list (default empty, so existing callers are unchanged).
internal sealed class FakeGpuVendor : IGpuVendorDevices
{
    private readonly IReadOnlyList<IGpuVendorDevice> _devices;

    public FakeGpuVendor(IReadOnlyList<IGpuVendorDevice>? devices = null) => _devices = devices ?? Array.Empty<IGpuVendorDevice>();

    public int DevicesReads { get; private set; }
    public string VendorLib => "fake-vendor";
    public bool IsLoaded => true;
    public IReadOnlyList<IGpuVendorDevice> Devices
    {
        get { DevicesReads++; return _devices; }
    }
}

// S30 fake vendor device (units: C, MHz, mW, rpm). Maps to an adapter by VEN/DEV in HardwareId.
internal sealed class FakeGpuVendorDevice : IGpuVendorDevice
{
    public FakeGpuVendorDevice(int vendorId, int deviceId, double? tempC, double? fanRpm, double? coreClockMhz = null, double? powerMw = null)
    {
        VendorId = vendorId;
        DeviceId = deviceId;
        TempC = tempC;
        FanRpm = fanRpm;
        CoreClockMhz = coreClockMhz;
        PowerMw = powerMw;
    }

    public int VendorId { get; }
    public int DeviceId { get; }
    public double? TempC { get; }
    public double? CoreClockMhz { get; }
    public double? PowerMw { get; }
    public double? FanRpm { get; }
}

// S30 fake DXGI adapter. HardwareId carries PCI VEN/DEV like the real enumerator.
internal sealed class FakeGpuAdapter : IGpuAdapter
{
    public FakeGpuAdapter(string hardwareId, string description, bool integrated, double? loadPercent)
    {
        HardwareId = hardwareId;
        Description = description;
        IsIntegrated = integrated;
        LoadPercent = loadPercent;
    }

    public string HardwareId { get; }
    public long DedicatedTotalMb => 8192;
    public long DedicatedUsedMb => 1024;
    public string Description { get; }
    public bool IsIntegrated { get; }
    public double? LoadPercent { get; }
}

internal sealed class FakeGpuAdapters : IGpuAdapters
{
    public FakeGpuAdapters(params IGpuAdapter[] items) => Items = new List<IGpuAdapter>(items);
    public List<IGpuAdapter> Items { get; }
    public IReadOnlyList<IGpuAdapter> Adapters => Items;
}

internal static class ComposeTestSeams
{
    public static IReadOnlyList<IGpuVendorDevices> Gpu() => new IGpuVendorDevices[] { new FakeGpuVendor() };
    public static readonly Func<Func<System.Threading.Tasks.Task>, System.Threading.Tasks.Task> InlineRunner = work => work();

    // Production-composed tests: no launcher and no pipe means no helper, UAC prompt or error box can start.
    public static ComposeOptions WithoutHelper(ComposeOptions o) => o with { ElevatedLauncher = null, HelperPipeConnector = null };

    // S30 two-GPU fixture: #0 integrated Intel UHD 770 (settings order first), #1 PCIe NVIDIA RTX 4080 SUPER.
    public const string IntelModel = "Intel(R) UHD Graphics 770";
    public const string NvidiaModel = "NVIDIA GeForce RTX 4080 SUPER";

    public static FakeGpuAdapters TwoGpuAdapters() => new(
        new FakeGpuAdapter("PCI\\VEN_8086&DEV_4680&LUID_0x00000000_0x0000A1", IntelModel, integrated: true, loadPercent: 12.0),
        new FakeGpuAdapter("PCI\\VEN_10DE&DEV_2702&LUID_0x00000000_0x0000B2", NvidiaModel, integrated: false, loadPercent: 88.0));

    // Distinct values per card: Intel 55 C / 900 rpm, NVIDIA 67 C / 1450 rpm.
    public static IReadOnlyList<IGpuVendorDevice> TwoGpuVendorDevices() => new IGpuVendorDevice[]
    {
        new FakeGpuVendorDevice(0x8086, 0x4680, tempC: 55.0, fanRpm: 900.0),
        new FakeGpuVendorDevice(0x10DE, 0x2702, tempC: 67.0, fanRpm: 1450.0),
    };
}
