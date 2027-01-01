// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T340: telemetry.cpuTempSensor gates cpu.temp in the production composition. Fakes only: no process, pipe or driver.
[Collection("Views")]
public sealed class CpuTempSourceWiringTests : IDisposable
{
    private const int HelperPid = 7777;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-cputemp-" + Guid.NewGuid().ToString("N"));

    public CpuTempSourceWiringTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // T656: the composed combo offers only servable sources (never ACPI zone ids).
    [Fact]
    public void ComposedApp_CpuTempCombo_OffersOnlyAutoAndDefaultSource()
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"schemaVersion":1}""");
        using UiSession ui = UiSession.OnApplicationThread();
        var host = MainWindowHost.Compose(_dir, "en", noActivate: true, autostart: null, devices: null, useRealLibrary: false);

        IReadOnlyList<string> offered = ui.Invoke(() =>
        {
            host.Show();
            var vm = (SettingsViewModel)typeof(MainWindowHost)
                .GetField("_settingsVm", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            IReadOnlyList<string> entries = vm.SensorOptions("Set.Sensors.CpuTemp").ToArray();
            host.Hide();
            return entries;
        });

        Assert.Equal(new[]
        {
            "auto",
            TelemetryCatalogue.CpuTempTctlTdieSource,
            TelemetryCatalogue.CpuTempDieAverageSource,
            TelemetryCatalogue.CpuTempCoreMaxSource,
        }, offered);
    }

    [Theory]
    [InlineData("auto", 55.0)]
    [InlineData("Other Sensor", null)]
    public void CpuTempSetting_GatesHelperTemperature_PowerUnaffected(string setting, double? expectedTemp)
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"),
            JsonSerializer.Serialize(new { telemetry = new { cpuTempSensor = setting } }));
        var scheduler = new ManualScheduler();
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            Scheduler = scheduler,
            ElevatedLauncher = launcher,
            HelperPipeConnector = new CpuPipe(),
            HelperAppDirectory = _dir,
            AppBuild = null,
            FpsSessionFactory = null,
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            PawnIoProbe = () => true,
        }));

        devices.DemandSink!(new[] { new TelemetryBinding("cpu.temp"), new TelemetryBinding("cpu.power") });
        Assert.Single(launcher.Requests);

        // Power arriving proves the helper poll happened, so an absent temperature is the setting's doing.
        bool served = SpinWait.SpinUntil(() =>
        {
            scheduler.Advance(TimeSpan.FromMilliseconds(1000));
            return devices.Engine!.Get("cpu.power").Value is not null
                && (expectedTemp is null || devices.Engine.Get("cpu.temp").Value is not null);
        }, TimeSpan.FromSeconds(10));
        Assert.True(served, "helper CPU values were not served within 10 s");
        for (int i = 0; i < 5; i++) scheduler.Advance(TimeSpan.FromMilliseconds(1000));

        Assert.Equal(54.0, Convert.ToDouble(devices.Engine!.Get("cpu.power").Value));
        object? temp = devices.Engine.Get("cpu.temp").Value;
        if (expectedTemp is null) Assert.Null(temp);
        else Assert.Equal(expectedTemp.Value, Convert.ToDouble(temp));
    }

    private sealed class CpuPipe : IHelperPipeConnector
    {
        public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout) =>
            new HelperPipeConnection(new Channel(), HelperPid);

        private sealed class Channel : IHelperChannel
        {
            public string? Exchange(string requestJson, TimeSpan timeout)
            {
                using JsonDocument doc = JsonDocument.Parse(requestJson);
                JsonElement root = doc.RootElement;
                int id = root.GetProperty("id").GetInt32();
                if (root.GetProperty("type").GetString() == "hello")
                    return "{\"v\":1,\"id\":" + id + ",\"ok\":true,\"code\":\"ok\",\"helperPid\":" + HelperPid
                        + ",\"nonce\":\"" + root.GetProperty("nonce").GetString() + "\",\"protocol\":1,\"build\":\"test\"}";
                return "{\"v\":1,\"id\":" + id + ",\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\",\"fans\":[],\"volts\":[],\"cpuTemp\":55.0,\"cpuPower\":54.0}";
            }

            public void Dispose() { }
        }
    }

    // Manual scheduler: Advance runs due ticks in due-time order; nothing runs on wall-clock time.
    private sealed class ManualScheduler : IDeviceScheduler
    {
        private sealed class Job : IDisposable
        {
            public TimeSpan Period;
            public TimeSpan Due;
            public Action Tick = () => { };
            public bool Cancelled;
            public void Dispose() => Cancelled = true;
        }

        private readonly List<Job> _jobs = new();
        private TimeSpan _now = TimeSpan.Zero;

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var job = new Job { Period = period, Due = _now + period, Tick = tick };
            _jobs.Add(job);
            return job;
        }

        public void Advance(TimeSpan by)
        {
            TimeSpan end = _now + by;
            while (_jobs.Where(j => !j.Cancelled && j.Due <= end).OrderBy(j => j.Due).FirstOrDefault() is { } next)
            {
                _now = next.Due;
                next.Due += next.Period;
                next.Tick();
            }
            _now = end;
        }
    }
}
