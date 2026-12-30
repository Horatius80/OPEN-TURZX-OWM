// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 GV1 (CEO ruling 2026-11-14): GpuVendorProvider id gpu-vendor, keys gpu.temp, gpu.clock, gpu.clock.ghz,
// gpu.power, gpu.fan. Sub = adapter index (IGpuAdapters order); adapter maps to vendor device by PCI VEN/DEV, then
// ordinal among equal ids. RED. Fake OS and vendor data, headless.
public sealed class GpuVendorProviderTests
{
    private const int NvidiaVendor = 0x10DE;
    private const int NvidiaDevice = 0x2702;
    private const int AmdVendor = 0x1002;
    private const int AmdDevice = 0x73BF;

    private sealed class FakeGpu : IGpuAdapter
    {
        public FakeGpu(string hardwareId) => HardwareId = hardwareId;
        public string HardwareId { get; }
        public long DedicatedTotalMb => 8192;
        public long DedicatedUsedMb => 1024;
    }

    private sealed class FakeGpus : IGpuAdapters
    {
        public List<IGpuAdapter> Items { get; } = new();
        public IReadOnlyList<IGpuAdapter> Adapters => Items;
    }

    private sealed class FakeDevice : IGpuVendorDevice
    {
        public FakeDevice(int vendor, int device, double? temp = null, double? clock = null, double? power = null, double? fan = null, double? voltage = null)
        {
            VendorId = vendor;
            DeviceId = device;
            TempC = temp;
            CoreClockMhz = clock;
            PowerMw = power;
            FanRpm = fan;
            VoltageV = voltage;
        }

        public int VendorId { get; }
        public int DeviceId { get; }
        public double? TempC { get; }
        public double? CoreClockMhz { get; }
        public double? PowerMw { get; }
        public double? FanRpm { get; }
        public double? VoltageV { get; }
    }

    private sealed class FakeVendor : IGpuVendorDevices
    {
        public string VendorLib { get; set; } = "nvidia";
        public bool IsLoaded { get; set; } = true;
        public List<IGpuVendorDevice> Items { get; } = new();
        public int DevicesReads { get; private set; }

        public IReadOnlyList<IGpuVendorDevice> Devices
        {
            get
            {
                DevicesReads++;
                return Items;
            }
        }
    }

    // Seam whose device read throws while Fail is set (NVML error path).
    private sealed class FlakyVendor : IGpuVendorDevices
    {
        public string VendorLib => "nvidia";
        public bool Fail { get; set; } = true;
        public List<IGpuVendorDevice> Items { get; } = new();
        public bool IsLoaded => true;

        public IReadOnlyList<IGpuVendorDevice> Devices
        {
            get
            {
                if (Fail) throw new InvalidOperationException("NVML error");
                return Items;
            }
        }
    }

    private static GpuVendorProvider Make(IGpuVendorDevices seam, params IGpuAdapter[] gpus)
    {
        var adapters = new FakeGpus();
        adapters.Items.AddRange(gpus);
        return new GpuVendorProvider(adapters, seam);
    }

    // One engine read cycle: BeginTick (snapshot hook) then Read.
    private static object? Read(GpuVendorProvider provider, string key, string sub)
    {
        provider.BeginTick();
        return provider.Read(key, sub);
    }

    private static IGpuAdapter Nvidia(string tag = "0") => new FakeGpu($"PCI\\VEN_10DE&DEV_2702&LUID_0x00000000_0x0000{tag}");
    private static IGpuAdapter Amd() => new FakeGpu("PCI\\VEN_1002&DEV_73BF&LUID_0x00000000_0x0000AA");

    [Fact]
    public void Keys_ServeExactlyTheFiveGpuVendorKeys_UnderIdGpuVendor()
    {
        var provider = Make(new FakeVendor(), Nvidia());

        Assert.Equal("gpu-vendor", provider.Id);
        var keys = new List<string>();
        foreach (var k in provider.Keys) keys.Add(k.Key);
        keys.Sort(StringComparer.Ordinal);
        Assert.Equal(new[] { "gpu.clock", "gpu.clock.ghz", "gpu.fan", "gpu.power", "gpu.temp", "gpu.voltage" }, keys);
    }

    [Fact]
    public void Read_NvidiaDevice_ServesTempClockClockGhzPowerAndFan()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0, clock: 1800.0, power: 150000.0, fan: 1200.0));
        var provider = Make(seam, Nvidia());

        Assert.Equal(61.0, Assert.IsType<double>(Read(provider, "gpu.temp", "0")));
        Assert.Equal(1800.0, Assert.IsType<double>(Read(provider, "gpu.clock", "0")));
        Assert.Equal(1.8, Assert.IsType<double>(Read(provider, "gpu.clock.ghz", "0")));
        Assert.Equal(150.0, Assert.IsType<double>(Read(provider, "gpu.power", "0")));
        Assert.Equal(1200.0, Assert.IsType<double>(Read(provider, "gpu.fan", "0")));
    }

    [Fact]
    public void Read_AmdIgpuAtIndex0AndNvidiaAtIndex1_MapByVendorAndDevice()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0, clock: 1800.0, power: 150000.0, fan: 1200.0));
        var provider = Make(seam, Amd(), Nvidia());

        Assert.Null(Read(provider, "gpu.temp", "0"));
        Assert.Null(Read(provider, "gpu.clock", "0"));
        Assert.Null(Read(provider, "gpu.clock.ghz", "0"));
        Assert.Null(Read(provider, "gpu.power", "0"));
        Assert.Null(Read(provider, "gpu.fan", "0"));

        Assert.Equal(61.0, Assert.IsType<double>(Read(provider, "gpu.temp", "1")));
        Assert.Equal(1800.0, Assert.IsType<double>(Read(provider, "gpu.clock", "1")));
        Assert.Equal(150.0, Assert.IsType<double>(Read(provider, "gpu.power", "1")));
    }

    [Fact]
    public void Read_TwoIdenticalNvidiaDevices_MapByOrdinal()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 50.0));
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 70.0));
        var provider = Make(seam, Nvidia("0"), Nvidia("1"));

        Assert.Equal(50.0, Assert.IsType<double>(Read(provider, "gpu.temp", "0")));
        Assert.Equal(70.0, Assert.IsType<double>(Read(provider, "gpu.temp", "1")));
    }

    [Fact]
    public void Read_FanRpmNull_FanIsNullWhileOtherKeysStillServed()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0, clock: 1800.0, power: 150000.0, fan: null));
        var provider = Make(seam, Nvidia());

        Assert.Equal(61.0, Assert.IsType<double>(Read(provider, "gpu.temp", "0")));
        Assert.Null(Read(provider, "gpu.fan", "0"));
    }

    [Fact]
    public void Read_DeviceMissingTemp_TempNullWhileClockStillServed()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: null, clock: 1800.0, power: 150000.0, fan: 1200.0));
        var provider = Make(seam, Nvidia());

        Assert.Equal(1800.0, Assert.IsType<double>(Read(provider, "gpu.clock", "0")));
        Assert.Null(Read(provider, "gpu.temp", "0"));
    }

    private static GpuVendorProvider MakeMulti(IGpuVendorDevices[] seams, params IGpuAdapter[] gpus)
    {
        var adapters = new FakeGpus();
        adapters.Items.AddRange(gpus);
        return new GpuVendorProvider(adapters, seams);
    }

    [Fact]
    public void MultiSource_AmdIgpuIndex0_NvidiaIndex1_BothServed()
    {
        var nv = new FakeVendor();
        nv.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0, clock: 2000.0, power: 150000.0, fan: 1100.0));
        var amd = new FakeVendor { VendorLib = "amd" };
        amd.Items.Add(new FakeDevice(AmdVendor, AmdDevice, temp: 44.0, clock: 600.0, power: 8000.0));
        var provider = MakeMulti(new IGpuVendorDevices[] { nv, amd }, Amd(), Nvidia());

        Assert.Equal(44.0, Assert.IsType<double>(Read(provider, "gpu.temp", "0")));
        Assert.Equal(8.0, Assert.IsType<double>(Read(provider, "gpu.power", "0")));
        Assert.Null(Read(provider, "gpu.fan", "0"));
        Assert.Equal(61.0, Assert.IsType<double>(Read(provider, "gpu.temp", "1")));
        Assert.Equal(150.0, Assert.IsType<double>(Read(provider, "gpu.power", "1")));
    }

    [Fact]
    public void MultiSource_OneSourceThrows_OtherStillServed()
    {
        var bad = new FlakyVendor();
        var amd = new FakeVendor { VendorLib = "amd" };
        amd.Items.Add(new FakeDevice(AmdVendor, AmdDevice, temp: 44.0));
        var provider = MakeMulti(new IGpuVendorDevices[] { bad, amd }, Amd(), Nvidia());

        Assert.Equal(44.0, Assert.IsType<double>(Read(provider, "gpu.temp", "0")));
        Assert.Null(Read(provider, "gpu.temp", "1"));
    }

    [Fact]
    public void MultiSource_VendorLibPerLoadedSource_ProbeAvailableIfAnyLoaded()
    {
        var nv = new FakeVendor { IsLoaded = false };
        var amd = new FakeVendor { VendorLib = "amd" };
        var provider = MakeMulti(new IGpuVendorDevices[] { nv, amd }, Amd());

        Assert.True(provider.Probe().Available);
        Assert.Equal("amd", provider.VendorLib);

        nv.IsLoaded = true;
        Assert.Equal("nvidia,amd", provider.VendorLib);

        amd.IsLoaded = false; nv.IsLoaded = false;
        var probe = provider.Probe();
        Assert.False(probe.Available);
        Assert.Equal("vendor-lib-missing", probe.Reason);
    }

    [Fact]
    public void Probe_LibraryLoaded_Available_LibraryNotLoaded_UnavailableWithReasonVendorLibMissing()
    {
        var seam = new FakeVendor { IsLoaded = true };
        var provider = Make(seam, Nvidia());
        Assert.True(provider.Probe().Available);

        seam.IsLoaded = false;
        var probe = provider.Probe();
        Assert.False(probe.Available);
        Assert.Equal("vendor-lib-missing", probe.Reason);
    }

    [Fact]
    public void Requires_AdminFalse_Ring0False_VendorLibNvidia()
    {
        var provider = Make(new FakeVendor(), Nvidia());

        Assert.False(provider.NeedsAdmin);
        Assert.False(provider.IsRing0);
        Assert.Equal("nvidia", provider.VendorLib);
    }

    [Fact]
    public void Read_SubOutOfRangeOrNonNumeric_ReturnsNull_ValidSubStillServed()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0));
        var provider = Make(seam, Nvidia());

        Assert.Equal(61.0, Assert.IsType<double>(Read(provider, "gpu.temp", "0")));
        Assert.Null(Read(provider, "gpu.temp", "5"));
        Assert.Null(Read(provider, "gpu.temp", "abc"));
    }

    [Fact]
    public void Read_SeamThrows_NeverThrows_AndRecoversOnNextHealthyRead()
    {
        var seam = new FlakyVendor { Fail = true };
        var provider = Make(seam, Nvidia());

        object? faulted = null;
        var ex = Record.Exception(() => faulted = Read(provider, "gpu.temp", "0"));
        Assert.Null(ex);
        Assert.Null(faulted);

        seam.Fail = false;
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0));
        Assert.Equal(61.0, Assert.IsType<double>(Read(provider, "gpu.temp", "0")));
    }

    [Fact]
    public void Read_VoltageV_ServedForSelectedAdapter_NullStaysNoValue()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0, voltage: 0.91));
        var provider = Make(seam, Nvidia());

        Assert.Equal(0.91, Assert.IsType<double>(Read(provider, "gpu.voltage", "0")));
    }

    [Fact]
    public void Read_VoltageNull_SameAsNullTemp_NoValue()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: null, voltage: null));
        var provider = Make(seam, Nvidia());

        Assert.Equal(Read(provider, "gpu.temp", "0"), Read(provider, "gpu.voltage", "0"));
        Assert.Null(Read(provider, "gpu.voltage", "0"));
    }

    [Fact]
    public void Read_SecondAdapter_ServesItsOwnVoltage()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(AmdVendor, AmdDevice, temp: 44.0, voltage: 0.75));
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0, voltage: 0.91));
        var provider = MakeMulti(new IGpuVendorDevices[] { seam }, Amd(), Nvidia());

        Assert.Equal(0.75, Assert.IsType<double>(Read(provider, "gpu.voltage", "0")));
        Assert.Equal(0.91, Assert.IsType<double>(Read(provider, "gpu.voltage", "1")));
    }

    [Fact]
    public void Read_OneEngineTickWithFiveKeys_ReadsDeviceSeamOnce()
    {
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 61.0, clock: 1800.0, power: 150000.0, fan: 1200.0));
        var provider = Make(seam, Nvidia());

        provider.BeginTick();
        provider.Read("gpu.temp", "0");
        provider.Read("gpu.clock", "0");
        provider.Read("gpu.clock.ghz", "0");
        provider.Read("gpu.power", "0");
        provider.Read("gpu.fan", "0");

        Assert.Equal(1, seam.DevicesReads);
    }

    private sealed class GatedGpus : IGpuAdapters, IReadyGate
    {
        public bool IsReady { get; set; }
        public List<IGpuAdapter> Items { get; } = new();
        public IReadOnlyList<IGpuAdapter> Adapters => Items;
    }

    private sealed class PendingVendor : IGpuVendorDevices
    {
        public string VendorLib => "nvidia";
        public bool IsLoaded { get; set; }
        public bool IsPendingInit { get; set; } = true;
        public List<IGpuVendorDevice> Items { get; } = new();
        public IReadOnlyList<IGpuVendorDevice> Devices => Items;
    }

    [Fact]
    public void ColdBoot_AdaptersNotReady_ReturnsNotReadySignal()
    {
        var adapters = new GatedGpus { IsReady = false };
        adapters.Items.Add(Nvidia());
        var seam = new FakeVendor();
        seam.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 58.0));
        var provider = new GpuVendorProvider(adapters, seam);

        provider.BeginTick();
        Assert.Same(TelemetryReadSignal.NotReady, provider.Read("gpu.temp", "0"));

        adapters.IsReady = true;
        provider.BeginTick();
        Assert.Equal(58.0, Assert.IsType<double>(provider.Read("gpu.temp", "0")));
    }

    [Fact]
    public void ColdBoot_PendingVendorInit_ProbeAvailable_ReturnsNotReadyThenValue()
    {
        var adapters = new FakeGpus();
        adapters.Items.Add(Nvidia());
        var vendor = new PendingVendor { IsLoaded = false, IsPendingInit = true };
        var provider = new GpuVendorProvider(adapters, vendor);

        Assert.True(provider.Probe().Available);
        provider.BeginTick();
        Assert.Same(TelemetryReadSignal.NotReady, provider.Read("gpu.temp", "0"));

        vendor.IsPendingInit = false;
        vendor.IsLoaded = true;
        vendor.Items.Add(new FakeDevice(NvidiaVendor, NvidiaDevice, temp: 62.0));
        provider.BeginTick();
        Assert.Equal(62.0, Assert.IsType<double>(provider.Read("gpu.temp", "0")));
    }
}
