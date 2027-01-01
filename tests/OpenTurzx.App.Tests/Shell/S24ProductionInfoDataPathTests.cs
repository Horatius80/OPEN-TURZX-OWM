// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S24 data path (hardware smoke): production DeviceRuntimeComposer.Create -> engine -> EngineInfoSource -> InfoViewModel.
// Reads this machine's real WMI/CPU/RAM seams. Never opens a device: StartDiscovery is not called, only the telemetry engine is used.
// Category Hardware lets CI without hardware filter it out (Category!=Hardware).
[Collection("Views")]
[Trait("Category", "Hardware")]
public sealed class S24ProductionInfoDataPathTests
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void Production_info_source_serves_ram_cpu_and_modules_and_info_vm_shows_them()
    {
        string root = Path.Combine(Path.GetTempPath(), "s24-info-" + Guid.NewGuid().ToString("N"));
        string settingsDir = Directory.CreateDirectory(Path.Combine(root, "settings")).FullName;
        ComposedDevices? devices = null;
        try
        {
            // Explicit production composer: keeps the real composition but skips the live BootService claim/handoff (compose == null would take display ownership).
            devices = DeviceRuntimeComposer.Create(settingsDir, o => DeviceRuntimeComposer.Compose(ComposeTestSeams.WithoutHelper(o)));
            Assert.False(devices.EnableBootServiceHandoff);
            Assert.NotNull(devices.Engine);
            TelemetryEngineHolder.Demand(devices.Engine!);

            var source = new EngineInfoSource(devices.Engine);
            bool ready = WaitUntil(() =>
            {
                devices.Engine!.Tick();
                return source.Get("ram.model") is string
                    && source.Get("cpu.model.full") is string
                    && source.Get("ram.modules") is string;
            }, ReadyTimeout);
            string statuses = string.Join(", ", new[] { "ram.model", "cpu.model.full", "ram.modules" }
                .Select(k => k + "=" + devices.Engine!.Get(k).Status));
            Assert.True(ready, "production engine did not serve ram.model, cpu.model.full and ram.modules within 10 s; " + statuses);

            string ramModel = Assert.IsType<string>(source.Get("ram.model"));
            string cpuFull = Assert.IsType<string>(source.Get("cpu.model.full"));
            string ramModules = Assert.IsType<string>(source.Get("ram.modules"));

            Assert.Matches(@"^\d+G DDR", ramModel);
            Assert.False(string.IsNullOrWhiteSpace(cpuFull));
            Assert.NotEmpty(ramModules);
            Assert.Contains("×", ramModules);

            var vm = new InfoViewModel(source, new FakeUiTick());
            vm.Refresh();

            Assert.Equal(ramModel, vm.RamTotalText);
            Assert.NotNull(vm.RamTipText);
            Assert.EndsWith("GiB", vm.RamTipText!);
        }
        finally
        {
            try { devices?.Dispose(); }
            catch (Exception) { }
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool WaitUntil(Func<bool> probe, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (probe()) return true;
            if (clock.Elapsed >= timeout) return false;
            Thread.Sleep(200);
        }
    }

    // Demand the same bindings the production demand sink sends (Adapters.cs demandSink adds EngineInfoSource.Bindings).
    private static class TelemetryEngineHolder
    {
        public static void Demand(OpenTurzx.Core.Telemetry.TelemetryEngine engine) =>
            engine.SetDemand(EngineInfoSource.Bindings);
    }

    private sealed class FakeUiTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }
}
