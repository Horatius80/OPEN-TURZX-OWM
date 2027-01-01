// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Linq;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// SysInfo page while adapters come and go: list follows the source, the saved device choice is kept.
public class SysInfoNetAdapterChangeTests
{
    private const string Ethernet = "Ethernet|Intel I226-V|2500000000|{E}|";
    private const string WiFi = "Wi-Fi|Intel AX211|1200000000|{W}|";

    private sealed class Tick : IUiTick
    {
        event EventHandler? IUiTick.Tick { add => _handler += value; remove => _handler -= value; }
        private EventHandler? _handler;
        public void Fire() => _handler?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Source : IInfoTelemetrySource
    {
        public string Adapters { get; set; } = string.Empty;
        public bool SafeMode => false;
        public bool Fahrenheit => false;
        public System.Collections.Generic.IReadOnlyList<string> FixedDrives => Array.Empty<string>();
        public int? TemperatureDiskNumber => null;
        public object? Get(string key, string sub = "") => key == "net.adapters" ? Adapters : null;
        public System.Collections.Generic.IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    [Theory]
    [InlineData(DeviceVisibilityChoice.Shown, true)]
    [InlineData(DeviceVisibilityChoice.Hidden, false)]
    public void Adapter_AppearsLeavesAndReturns_KeepingTheSavedChoice(DeviceVisibilityChoice choice, bool shown)
    {
        var store = new DeviceVisibilityStore(new FakeAppSettingsStore());
        var visibility = new DeviceVisibilityModel(store);
        visibility.SetChoice("net:{W}", choice);
        var source = new Source { Adapters = Ethernet };
        var tick = new Tick();
        var vm = new SysInfoViewModel(source, tick, k => k, visibility);
        var changes = 0;
        vm.PropertyChanged += (_, _) => changes++;

        bool RowShown() => vm.Groups.SelectMany(g => g.Rows).Any(r => r.Value.StartsWith("Wi-Fi", StringComparison.Ordinal));
        string[] Names() => vm.Candidates("network").Select(c => c.Name).ToArray();

        tick.Fire();
        Assert.Equal(new[] { "Ethernet" }, Names());

        source.Adapters = Ethernet + "\n" + WiFi;
        tick.Fire();
        Assert.Equal(new[] { "Ethernet", "Wi-Fi" }, Names());
        Assert.Equal(shown, RowShown());

        var before = changes;
        var groups = vm.Groups;
        tick.Fire();
        Assert.Equal(before, changes);
        Assert.Same(groups, vm.Groups);

        source.Adapters = Ethernet;
        tick.Fire();
        Assert.Equal(new[] { "Ethernet" }, Names());
        Assert.False(RowShown());
        Assert.Equal(choice, store.Get("net:{W}"));

        source.Adapters = Ethernet + "\n" + WiFi;
        tick.Fire();
        Assert.Equal(shown, RowShown());
        Assert.Equal(choice, visibility.GetChoice("net:{W}"));
    }
}
