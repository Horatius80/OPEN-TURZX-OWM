// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.App.Tests.ViewModels;

// S30 RED (plan sec 1, brief 3): the Set.Sensors.Gpu combo must list every detected card as the exact
// AppGpuSelection.EntryText output ("GPU #N: <model>"); the VM adds "auto" (Automatické) on top.
// Uses the SensorOptionsSource(Func<IReadOnlyList<IGpuAdapter>>) ctor directly. No product edits here.
// Headless: no window, no input, no capture.
public class SensorOptionsGpuComboRedTests
{
    private static readonly FakeGpuAdapter Intel = new("PCI\\VEN_8086&DEV_A780", "Intel(R) UHD Graphics 770", true, null);
    private static readonly FakeGpuAdapter Nvidia = new("PCI\\VEN_10DE&DEV_2704", "NVIDIA GeForce RTX 4080 SUPER", false, null);

    private sealed class GpuEntries : ISensorOptionsSource
    {
        private readonly IReadOnlyList<string> _gpu;
        public GpuEntries(params string[] gpu) => _gpu = gpu;
        public IReadOnlyList<string> Entries(string controlId) => controlId == "Set.Sensors.Gpu" ? _gpu : Array.Empty<string>();
    }

    private sealed class CountingRestarter : IAppRestarter
    {
        public int Calls;
        public Task RestartAsync() { Calls++; return Task.CompletedTask; }
    }

    [Fact]
    public void GpuRow_TwoDetectedCards_ListsEachCardAsEntryText()
    {
        var src = new SensorOptionsSource(() => new List<IGpuAdapter> { Intel, Nvidia });
        Assert.Equal(
            new[] { "GPU #0: Intel(R) UHD Graphics 770", "GPU #1: NVIDIA GeForce RTX 4080 SUPER" },
            src.Entries("Set.Sensors.Gpu"));
    }

    [Fact]
    public void GpuRow_NoAdapters_ListsNothing()
    {
        var src = new SensorOptionsSource(() => new List<IGpuAdapter>());
        Assert.Empty(src.Entries("Set.Sensors.Gpu"));
    }

    [Fact]
    public async Task GpuRow_ChoosingCard0_PersistsEntryText_AndSelectsIndex0()
    {
        var entries = new[] { AppGpuSelection.EntryText(0, Intel), AppGpuSelection.EntryText(1, Nvidia) };
        var s = new FakeAppSettingsStore();
        var dlg = new FakeDialogService { Answer = true };
        var restarter = new CountingRestarter();
        var vm = new SettingsViewModel(s, new FakeFpsStatusSource(FpsState.Off), dlg, null, null, null, new GpuEntries(entries), null, restarter);

        Assert.Contains("GPU #0: Intel(R) UHD Graphics 770", vm.SensorOptions("Set.Sensors.Gpu"));
        var result = vm.TrySet("Set.Sensors.Gpu", entries[0]);
        Assert.True(result.Accepted);
        await vm.FlushAsync();
        Assert.NotEqual(entries[0], s.Read("telemetry.sensor.gpu")); // restart key: staged until Save

        vm.SaveCommand.Execute(null);
        for (var i = 0; i < 200 && restarter.Calls == 0; i++) await Task.Delay(10);
        await vm.FlushAsync();

        Assert.Equal(1, restarter.Calls);
        Assert.Equal(entries[0], s.Read("telemetry.sensor.gpu"));
        var selection = new AppGpuSelection(new FakeGpuAdapters(Intel, Nvidia), () => s.Read("telemetry.sensor.gpu"));
        Assert.Equal<int?>(0, selection.SelectedIndex);
    }
}
