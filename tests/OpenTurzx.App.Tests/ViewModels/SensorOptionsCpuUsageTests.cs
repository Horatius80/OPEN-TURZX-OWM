// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.ViewModels;

// T405: Set.Sensors.CpuUsage combo entries and the telemetry.cpuUsageSource reader in the production composition.
public sealed class SensorOptionsCpuUsageTests
{
    private const string Row = "Set.Sensors.CpuUsage";
    private const string Key = "telemetry.cpuUsageSource";
    private static readonly string[] Sources = { "auto", "Total CPU Utility", "Total CPU Usage" };

    private static SensorOptionsSource Source() => new(() => Array.Empty<ITelemetryProvider>());

    private static SettingsViewModel Vm(FakeAppSettingsStore s) =>
        new(s, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, null, Source());

    [Fact]
    public void Entries_ThreeSources_InOrder() => Assert.Equal(Sources, Source().Entries(Row));

    [Fact]
    public void Entries_DoNotLeakIntoOtherRows()
    {
        var src = Source();
        Assert.Empty(src.Entries("Set.Sensors.CpuTemp"));
        Assert.Empty(src.Entries("Set.Sensors.CpuVolt"));
        Assert.Empty(src.Entries("Set.Sensors.Netcard"));
        Assert.Empty(src.Entries("Set.Sensors.CpuFan"));
    }

    [Fact]
    public void ViewModelOptions_AutoFirstThenSources()
        => Assert.Equal(new[] { "auto", "Total CPU Utility", "Total CPU Usage" }, Vm(new FakeAppSettingsStore()).SensorOptions(Row));

    [Fact]
    public async Task ChoosingUsage_Persists_ToCpuUsageSource()
    {
        var s = new FakeAppSettingsStore();
        var vm = Vm(s);
        Assert.True(vm.TrySet(Row, "Total CPU Usage").Accepted);
        await vm.FlushAsync();
        Assert.Equal("Total CPU Usage", s.Read(Key));
    }

    [Fact]
    public void ChoosingBlank_Rejected() => Assert.False(Vm(new FakeAppSettingsStore()).TrySet(Row, "").Accepted);

    [Fact]
    public void SavedGoneValue_KeptLikeNetcard()
    {
        var s = new FakeAppSettingsStore();
        s.Write(Key, "Gone");
        var vm = Vm(s);
        Assert.Equal("Gone", vm.GetValue(Row));
        Assert.DoesNotContain("Gone", vm.SensorOptions(Row));
        Assert.Equal("Gone", s.Read(Key));
    }

    [Fact]
    public void ProductionComposer_CpuCoreProvider_ReadsCpuUsageSource()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ot-cpuusage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "settings.json"),
                JsonSerializer.Serialize(new { telemetry = new { cpuUsageSource = "Total CPU Usage" } }));
            using ComposedDevices devices = DeviceRuntimeComposer.Create(dir, o => DeviceRuntimeComposer.Compose(ComposeTestSeams.WithoutHelper(o) with
            {
                Scheduler = new IdleScheduler(),
                AppBuild = null,
                FpsSessionFactory = null,
                FpsLaunchRunner = ComposeTestSeams.InlineRunner,
                GpuVendorDevices = ComposeTestSeams.Gpu(),
                PawnIoProbe = () => true,
            }));

            var provider = Assert.Single(devices.Engine!.AvailableProviders.OfType<CpuCoreProvider>());
            var reader = (Func<string, string?>?)typeof(CpuCoreProvider)
                .GetField("_readSetting", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(provider);
            Assert.NotNull(reader);
            Assert.Equal("Total CPU Usage", reader(Key));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class IdleScheduler : IDeviceScheduler
    {
        private sealed class Job : IDisposable
        {
            public void Dispose() { }
        }

        public IDisposable Every(TimeSpan period, Action tick) => new Job();
    }
}
