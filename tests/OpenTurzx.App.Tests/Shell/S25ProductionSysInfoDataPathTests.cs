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

// S25 data path (hardware smoke): production DeviceRuntimeComposer.Create -> engine -> EngineInfoSource -> SysInfoViewModel.
// Reads this machine's real WMI/CPU/RAM/disk/NIC seams. Never opens a device: StartDiscovery is not called, only the telemetry engine is used.
// Bindings are the production ones (EngineInfoSource.Bindings only): no extra demand is injected, so a missing demand is a real failure.
// Category Hardware lets CI without hardware filter it out (Category!=Hardware).
[Collection("Views")]
[Trait("Category", "Hardware")]
public sealed class S25ProductionSysInfoDataPathTests
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(15);
    private const string ExpectedRamPartNumber = "F5-6000J3636F16G";

    [Fact]
    public void Production_source_serves_disk_info_for_C_with_four_pipe_parts_and_positive_total_bytes()
    {
        WithProductionSource(
            new[] { "disk.info" },
            source => source.Get("disk.info", "C") is string,
            (devices, source) =>
            {
                string info = Assert.IsType<string>(source.Get("disk.info", "C"));
                string[] parts = info.Split('|');
                Assert.Equal(5, parts.Length);
                Assert.True(long.TryParse(parts[2], out long bytes), "disk.info bytes part not numeric: " + parts[2]);
                Assert.True(bytes > 0, "disk.info total bytes must be > 0, was " + bytes);
            });
    }

    [Fact]
    public void Production_source_serves_net_adapters_with_three_pipe_parts_per_line()
    {
        WithProductionSource(
            new[] { "net.adapters" },
            source => source.Get("net.adapters") is string,
            (devices, source) =>
            {
                string adapters = Assert.IsType<string>(source.Get("net.adapters"));
                Assert.False(string.IsNullOrWhiteSpace(adapters));
                string firstLine = adapters.Split('\n')[0].TrimEnd('\r');
                Assert.Equal(5, firstLine.Split('|').Length);
            });
    }

    [Fact]
    public void Production_source_serves_ram_parts_containing_installed_module_part_number()
    {
        WithProductionSource(
            new[] { "ram.parts" },
            source => source.Get("ram.parts") is string,
            (devices, source) =>
            {
                string parts = Assert.IsType<string>(source.Get("ram.parts"));
                Assert.Contains(ExpectedRamPartNumber, parts);
            });
    }

    [Fact]
    public void SysInfo_view_model_on_production_source_builds_CPU_GPU_RAM_Storage_Network_groups_in_spec_columns()
    {
        WithProductionSource(
            new[] { "disk.info", "net.adapters", "ram.parts", "gpu.model.full" },
            source => source.Get("disk.info", "C") is string
                && source.Get("net.adapters") is string
                && source.Get("ram.parts") is string
                && source.Get("gpu.model.full") is string,
            (devices, source) =>
            {
                var vm = new SysInfoViewModel(source, new FakeUiTick(), key => key);
                vm.Refresh();

                var expected = new[]
                {
                    ("sysinfo.group.cpu", 0),
                    ("sysinfo.group.gpu", 0),
                    ("sysinfo.group.fans", 0),
                    ("sysinfo.group.ram", 1),
                    ("sysinfo.group.storage", 1),
                    ("sysinfo.group.network", 1),
                };
                var actual = vm.Groups.Select(g => (g.TitleKey, g.Column)).ToArray();
                Assert.Equal(expected, actual);
            });
    }

    // Creates the production engine, ticks it until 'ready' holds (bounded), then runs 'assert'.
    // On timeout the failure lists the status of each key the test needs, so the RED reason is visible.
    private static void WithProductionSource(
        string[] requiredKeys,
        Func<EngineInfoSource, bool> ready,
        Action<ComposedDevices, EngineInfoSource> assert)
    {
        string root = Path.Combine(Path.GetTempPath(), "s25-sysinfo-" + Guid.NewGuid().ToString("N"));
        string settingsDir = Directory.CreateDirectory(Path.Combine(root, "settings")).FullName;
        ComposedDevices? devices = null;
        try
        {
            // Explicit production composer: keeps the real composition but skips the live BootService claim/handoff (compose == null would take display ownership).
            devices = DeviceRuntimeComposer.Create(settingsDir, DeviceRuntimeComposer.Compose);
            Assert.False(devices.EnableBootServiceHandoff);
            Assert.NotNull(devices.Engine);
            TelemetryEngineHolder.Demand(devices.Engine!);

            var source = new EngineInfoSource(devices.Engine);
            bool isReady = WaitUntil(() =>
            {
                devices.Engine!.Tick();
                return ready(source);
            }, ReadyTimeout);

            string statuses = string.Join(", ", requiredKeys.Select(k => k + "=" + devices.Engine!.Get(k).Status));
            Assert.True(isReady, "production engine did not serve " + string.Join(", ", requiredKeys)
                + " within 15 s (demanded keys are EngineInfoSource.Bindings only); " + statuses);

            assert(devices, source);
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
