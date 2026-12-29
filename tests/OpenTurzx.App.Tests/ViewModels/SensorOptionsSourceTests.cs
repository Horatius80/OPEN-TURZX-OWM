// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.App.Tests.ViewModels;

public class SensorOptionsSourceTests
{
    private sealed class P : ITelemetryProvider
    {
        public P(params string[] keys) { Keys = Array.ConvertAll(keys, k => new ProviderKey(k, 0)); }
        public string Id => "fake";
        public IReadOnlyList<ProviderKey> Keys { get; }
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public ProbeResult Probe() => new(true, "");
        public void Init() { }
        public object? Read(string key, string sub) => null;
        public void Dispose() { }
    }

    [Fact]
    public void Entries_ListOnlyKeysOfRowFromProviders()
    {
        var src = new SensorOptionsSource(() => new[] { new P("cpu.fan", "fan.case1", "ram.used"), new P("cpu.fan") });
        Assert.Equal(new[] { "cpu.fan" }, src.Entries("Set.Sensors.CpuFan"));
        Assert.Equal(new[] { "fan.case1" }, src.Entries("Set.Sensors.CaseFan1"));
        Assert.Empty(src.Entries("Set.Sensors.Pump"));
    }

    // T11e RED: netNames ctor resolved at runtime (3rd param Func<IReadOnlyList<string>>), no compile-RED.
    private static SensorOptionsSource WithNics(params string[] names)
    {
        var ctor = typeof(SensorOptionsSource).GetConstructor(new[]
        {
            typeof(Func<IEnumerable<ITelemetryProvider>>), typeof(Func<IReadOnlyList<IGpuAdapter>>), typeof(Func<IReadOnlyList<string>>),
        });
        Assert.NotNull(ctor);
        Func<IEnumerable<ITelemetryProvider>> prov = () => new[] { new P("cpu.fan") };
        Func<IReadOnlyList<IGpuAdapter>> gpu = () => new List<IGpuAdapter>();
        Func<IReadOnlyList<string>> nics = () => names;
        return (SensorOptionsSource)ctor!.Invoke(new object[] { prov, gpu, nics });
    }

    [Fact]
    public void Netcard_ListsAdapterNames_InOrder()
        => Assert.Equal(new[] { "Ethernet", "Wi-Fi" }, WithNics("Ethernet", "Wi-Fi").Entries("Set.Sensors.Netcard"));

    [Fact]
    public void Netcard_NoAdapters_Empty()
        => Assert.Empty(WithNics().Entries("Set.Sensors.Netcard"));

    [Fact]
    public void Netcard_DuplicatesAndBlanksFiltered()
        => Assert.Equal(new[] { "Ethernet", "Wi-Fi" }, WithNics("Ethernet", "", "ethernet", "  ", "Wi-Fi").Entries("Set.Sensors.Netcard"));

    [Fact]
    public void NicNames_DoNotLeakIntoOtherRows()
    {
        var src = WithNics("Ethernet");
        Assert.Empty(src.Entries("Set.Sensors.CpuTemp"));
        Assert.Equal(new[] { "auto", "Total CPU Utility", "Total CPU Usage" }, src.Entries("Set.Sensors.CpuUsage"));
        Assert.Empty(src.Entries("Set.Sensors.CpuVolt"));
        Assert.Equal(new[] { "cpu.fan" }, src.Entries("Set.Sensors.CpuFan"));
    }

    [Fact]
    public void Netcard_ViewModelOptions_AutoThenNames_AndEmptyIsAutoOnly()
    {
        var s = new FakeAppSettingsStore();
        var vm = new SettingsViewModel(s, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, null, WithNics("Ethernet", "Wi-Fi"));
        Assert.Equal(new[] { "auto", "Ethernet", "Wi-Fi" }, vm.SensorOptions("Set.Sensors.Netcard"));
        var none = new SettingsViewModel(s, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, null, WithNics());
        Assert.Equal(new[] { "auto" }, none.SensorOptions("Set.Sensors.Netcard"));
        Assert.Equal(new[] { "auto" }, vm.SensorOptions("Set.Sensors.CpuTemp"));
    }

    [Fact]
    public async Task Netcard_ChoosingName_Persists_AndSavedGoneNameKept()
    {
        var s = new FakeAppSettingsStore();
        var vm = new SettingsViewModel(s, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, null, WithNics("Ethernet", "Wi-Fi"));
        Assert.True(vm.TrySet("Set.Sensors.Netcard", "Wi-Fi").Accepted);
        await vm.FlushAsync();
        Assert.Equal("Wi-Fi", s.Read("telemetry.netcard"));

        var s2 = new FakeAppSettingsStore();
        s2.Write("telemetry.netcard", "Gone");
        var vm2 = new SettingsViewModel(s2, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, null, WithNics("Ethernet"));
        Assert.Equal("Gone", vm2.GetValue("Set.Sensors.Netcard"));
        Assert.DoesNotContain("Gone", vm2.SensorOptions("Set.Sensors.Netcard"));
        Assert.Equal("Gone", s2.Read("telemetry.netcard"));
    }

    // T30d RED: voltNames ctor (4th param Func<IReadOnlyList<string>>) resolved at runtime, no compile-RED.
    private static SensorOptionsSource WithVolts(Func<IReadOnlyList<string>> volts, Func<IEnumerable<ITelemetryProvider>>? providers = null)
    {
        var ctor = typeof(SensorOptionsSource).GetConstructor(new[]
        {
            typeof(Func<IEnumerable<ITelemetryProvider>>), typeof(Func<IReadOnlyList<IGpuAdapter>>), typeof(Func<IReadOnlyList<string>>), typeof(Func<IReadOnlyList<string>>),
        });
        Assert.NotNull(ctor);
        Func<IEnumerable<ITelemetryProvider>> prov = providers ?? (() => new[] { new P("cpu.fan") });
        Func<IReadOnlyList<IGpuAdapter>> gpu = () => new List<IGpuAdapter>();
        Func<IReadOnlyList<string>> nics = () => new[] { "Ethernet" };
        return (SensorOptionsSource)ctor!.Invoke(new object[] { prov, gpu, nics, volts });
    }

    [Fact]
    public void VoltNames_ListedInSourceOrder()
        => Assert.Equal(new[] { "Vcore", "+12V" }, WithVolts(() => new[] { "Vcore", "+12V" }).Entries("Set.Sensors.CpuVolt"));

    [Fact]
    public void VoltNames_NoHelper_Empty()
        => Assert.Empty(WithVolts(() => Array.Empty<string>()).Entries("Set.Sensors.CpuVolt"));

    [Fact]
    public void VoltNames_DuplicatesAndBlanksFiltered()
        => Assert.Equal(new[] { "Vcore", "+12V" }, WithVolts(() => new[] { "Vcore", "", "vcore", "  ", "+12V" }).Entries("Set.Sensors.CpuVolt"));

    [Fact]
    public void VoltNames_EvaluatedPerCall_HelperConnectsLater()
    {
        var names = new List<string>();
        var src = WithVolts(() => names);
        Assert.Empty(src.Entries("Set.Sensors.CpuVolt"));
        names.Add("Vcore");
        Assert.Equal(new[] { "Vcore" }, src.Entries("Set.Sensors.CpuVolt"));
    }

    [Fact]
    public void VoltNames_DoNotLeakIntoFanOrNetcardRows()
    {
        var src = WithVolts(() => new[] { "Vcore" }, () => new[] { new P("cpu.fan", "fan.case1") });
        Assert.Equal(new[] { "cpu.fan" }, src.Entries("Set.Sensors.CpuFan"));
        Assert.Equal(new[] { "fan.case1" }, src.Entries("Set.Sensors.CaseFan1"));
        Assert.Equal(new[] { "Ethernet" }, src.Entries("Set.Sensors.Netcard"));
        Assert.Empty(src.Entries("Set.Sensors.CpuTemp"));
    }

    [Fact]
    public void CpuVolt_NoLongerListsProviderKeys()
    {
        var src = new SensorOptionsSource(() => new[] { new P("cpu.voltage") }, () => new List<IGpuAdapter>(), () => Array.Empty<string>());
        Assert.Empty(src.Entries("Set.Sensors.CpuVolt"));
    }

    [Fact]
    public void Volt_ViewModelOptions_AutoThenNames_AndEmptyIsAutoOnly()
    {
        var s = new FakeAppSettingsStore();
        var vm = new SettingsViewModel(s, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, null, WithVolts(() => new[] { "Vcore", "+12V" }));
        Assert.Equal(new[] { "auto", "Vcore", "+12V" }, vm.SensorOptions("Set.Sensors.CpuVolt"));
        var none = new SettingsViewModel(s, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, null, WithVolts(() => Array.Empty<string>()));
        Assert.Equal(new[] { "auto" }, none.SensorOptions("Set.Sensors.CpuVolt"));
    }
}
