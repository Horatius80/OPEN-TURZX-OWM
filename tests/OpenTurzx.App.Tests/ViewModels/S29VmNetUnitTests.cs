// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.App.Tests;

// S29: one net unit formatter (NetRate.Scale) drives Info and SysInfo net texts; NIC link speed stays bits.
// RED: InfoViewModel.NetUnitMode and SysInfoViewModel.NetUnitMode do not exist yet (compile error expected).
// Culture pinned to invariant like the existing Info/SysInfo VM tests (decimal point). NBSP before SysInfo units.
public class S29VmNetUnitTests
{
    private const string Nbsp = " ";

    // ---- 1. Info net text follows NetUnitMode ----

    [Fact]
    public void S29Vm_Info_NetUnitMode_DefaultsToBytes()
    {
        var (vm, _) = CreateInfo(new FakeSource());

        Assert.Equal(NetUnitMode.Bytes, vm.NetUnitMode);
    }

    [Fact]
    public void S29Vm_Info_BytesMode_1536KiB_ShowsMiBs()
    {
        using var _ = new S29CultureScope();
        var src = new FakeSource();
        src.Set("net.down", 1536.0);
        var (vm, tick) = CreateInfo(src);

        tick.Fire();

        Assert.Equal("1.5MiB/s", vm.NetDownText);
    }

    [Fact]
    public void S29Vm_Info_BitsMode_1536KiB_ShowsMbs_12Point6()
    {
        using var _ = new S29CultureScope();
        var src = new FakeSource();
        src.Set("net.down", 1536.0);
        var (vm, tick) = CreateInfo(src);
        tick.Fire();

        vm.NetUnitMode = NetUnitMode.Bits;

        Assert.Equal("12.6Mb/s", vm.NetDownText);
    }

    [Fact]
    public void S29Vm_Info_BytesMode_512KiB_ShowsKiBs()
    {
        using var _ = new S29CultureScope();
        var src = new FakeSource();
        src.Set("net.up", 512.0);
        var (vm, tick) = CreateInfo(src);

        tick.Fire();

        Assert.Equal("512KiB/s", vm.NetUpText);
    }

    // ---- 2. SysInfo adapter down/up rows follow NetUnitMode; link speed does not ----

    [Fact]
    public void S29Vm_SysInfo_NetUnitMode_DefaultsToBytes()
    {
        var vm = LoadSysInfo(AdapterSet());

        Assert.Equal(NetUnitMode.Bytes, vm.NetUnitMode);
    }

    [Fact]
    public void S29Vm_SysInfo_BytesMode_AdapterDown1536KiB_ShowsMiBs()
    {
        using var _ = new S29CultureScope();
        var vm = LoadSysInfo(AdapterSet());

        var down = NetworkRows(vm)[1];

        Assert.Equal("sysinfo.net.down", down.LabelKey);
        Assert.Equal("1.5", down.Number);
        Assert.Equal("MiB/s", down.Unit);
    }

    [Fact]
    public void S29Vm_SysInfo_BitsMode_AdapterDown1536KiB_ShowsMbs()
    {
        using var _ = new S29CultureScope();
        var vm = LoadSysInfo(AdapterSet());

        vm.NetUnitMode = NetUnitMode.Bits;
        var down = NetworkRows(vm)[1];

        Assert.Equal("12.6", down.Number);
        Assert.Equal("Mb/s", down.Unit);
    }

    [Fact]
    public void S29Vm_SysInfo_LinkSpeed_StaysGbs_InBothModes()
    {
        using var _ = new S29CultureScope();
        var vm = LoadSysInfo(AdapterSet());

        var bytesLine = NetworkRows(vm)[0].Number;
        vm.NetUnitMode = NetUnitMode.Bits;
        var bitsLine = NetworkRows(vm)[0].Number;

        Assert.Contains("2.5" + Nbsp + "Gb/s", bytesLine);
        Assert.Contains("2.5" + Nbsp + "Gb/s", bitsLine);
    }

    // ---- 3. Switching mode after data arrived updates existing text without a new tick ----

    [Fact]
    public void S29Vm_Info_SwitchingMode_AfterData_UpdatesTextWithoutTick()
    {
        using var _ = new S29CultureScope();
        var src = new FakeSource();
        src.Set("net.down", 1536.0);
        var (vm, tick) = CreateInfo(src);
        tick.Fire();
        Assert.Equal("1.5MiB/s", vm.NetDownText);

        vm.NetUnitMode = NetUnitMode.Bits;
        Assert.Equal("12.6Mb/s", vm.NetDownText);

        vm.NetUnitMode = NetUnitMode.Bytes;
        Assert.Equal("1.5MiB/s", vm.NetDownText);
    }

    [Fact]
    public void S29Vm_SysInfo_SwitchingMode_AfterData_UpdatesRowWithoutTick()
    {
        using var _ = new S29CultureScope();
        var tick = new FakeTick();
        var vm = new SysInfoViewModel(AdapterSet(), tick, k => k);
        tick.Fire();
        Assert.Equal("MiB/s", NetworkRows(vm)[1].Unit);

        vm.NetUnitMode = NetUnitMode.Bits;

        Assert.Equal("Mb/s", NetworkRows(vm)[1].Unit);
        Assert.Equal("12.6", NetworkRows(vm)[1].Number);
    }

    // ---- helpers ----

    private static (InfoViewModel vm, FakeTick tick) CreateInfo(FakeSource src)
    {
        var tick = new FakeTick();
        return (new InfoViewModel(src, tick), tick);
    }

    private static SysInfoViewModel LoadSysInfo(FakeSource src)
    {
        var tick = new FakeTick();
        var vm = new SysInfoViewModel(src, tick, k => k);
        tick.Fire();
        return vm;
    }

    // One adapter "Ethernet" at 2.5 Gb/s link, 1536 KiB/s down, 512 KiB/s up.
    private static FakeSource AdapterSet()
    {
        var src = new FakeSource();
        src.Set("net.adapters", "Ethernet|Intel(R) Ethernet Controller I225-V|2500000000");
        src.Set("net.down", 1536.0, "Ethernet");
        src.Set("net.up", 512.0, "Ethernet");
        return src;
    }

    // Network group rows: [0] adapter line, [1] down, [2] up.
    private static IReadOnlyList<SysInfoRow> NetworkRows(SysInfoViewModel vm) =>
        vm.Groups.Single(g => g.TitleKey == "sysinfo.group.network").Rows;

    private sealed class S29CultureScope : IDisposable
    {
        private readonly CultureInfo _previous = CultureInfo.CurrentCulture;

        public S29CultureScope()
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _previous;
        }
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public IReadOnlyList<string> FixedDrives { get; } = Array.Empty<string>();
        public bool SafeMode => false;
        public bool Fahrenheit => false;

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }
}
