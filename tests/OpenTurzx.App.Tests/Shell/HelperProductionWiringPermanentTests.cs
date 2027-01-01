// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S34 wiring: production compose (all permanent seams supplied) uses PermanentTaskElevatedLauncher + VerifiedHelperPipeConnector;
// expected hash = SHA-256 of the local helper exe, computed lazily; missing file = runas, never throws. Fakes only.
public sealed class HelperProductionWiringPermanentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-permwire-" + Guid.NewGuid().ToString("N"));

    public HelperProductionWiringPermanentTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private ComposedDevices Compose(WireLauncher runas, List<string> hashes, List<string> tasks) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            ElevatedLauncher = runas,
            HelperPipeConnector = new WirePipe(7777),
            HelperAppDirectory = _dir,
            AppBuild = "test",
            PermanentTargetDir = @"C:\Fake\Helper",
            PermanentProbe = h => { hashes.Add(h); return new PermanentHelperProbe(true); },
            PermanentTaskRunner = (t, a) => { tasks.Add(t); return new ElevatedLaunchResult(new WireProcess(7777), 0); },
            ServerIdentity = (_, _) => true,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
        }));

    private static object Field(object o, string name) =>
        o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;

    [Fact]
    public async Task ProductionCompose_PicksPermanentTaskLauncherAndVerifiedConnector_HashIsLocalHelper()
    {
        byte[] bytes = { 1, 2, 3, 4 };
        File.WriteAllBytes(Path.Combine(_dir, "OpenTURZX.Helper.exe"), bytes);
        var hashes = new List<string>();
        var tasks = new List<string>();
        var runas = new WireLauncher(new ElevatedLaunchResult(new WireProcess(7777), 0));
        using ComposedDevices devices = Compose(runas, hashes, tasks);

        object launcher = devices.HelperLauncher!;
        Assert.IsType<PermanentTaskElevatedLauncher>(Field(launcher, "_launcher"));
        Assert.IsType<VerifiedHelperPipeConnector>(Field(launcher, "_connector"));
        Assert.Equal("test", Field(launcher, "_appBuild"));

        await devices.HelperLauncher!.RequestElevationAsync();
        Assert.Equal(new[] { Convert.ToHexString(SHA256.HashData(bytes)) }, hashes);
        Assert.Single(tasks);
        Assert.Empty(runas.Requests);
    }

    [Fact]
    public async Task ProductionCompose_LocalHelperMissing_NoTaskPath_FallsBackToRunas_NoThrow()
    {
        var hashes = new List<string>();
        var tasks = new List<string>();
        var runas = new WireLauncher(new ElevatedLaunchResult(new WireProcess(7777), 0));
        using ComposedDevices devices = Compose(runas, hashes, tasks);

        await devices.HelperLauncher!.RequestElevationAsync();
        Assert.Empty(hashes);
        Assert.Empty(tasks);
        Assert.Single(runas.Requests);
    }

    // T283: cpu.temp / cpu.power bindings alone switch the fan poll on. The helper itself starts once with the app, whatever the key.
    [Theory]
    [InlineData("cpu.power", true)]
    [InlineData("cpu.temp", true)]
    [InlineData("cpu.load", false)]
    public void HelperDemandKeyBinding_RequestsElevationOnce_OnlyCpuSensorKeysDemandFans(string key, bool fans)
    {
        var runas = new WireLauncher(new ElevatedLaunchResult(new WireProcess(7777), 0));
        var hashes = new List<string>();
        var tasks = new List<string>();
        using ComposedDevices devices = DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            ElevatedLauncher = runas,
            HelperPipeConnector = new WirePipe(7777),
            HelperAppDirectory = _dir,
            PawnIoProbe = () => true,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
        }));

        Assert.NotNull(devices.DemandSink);
        devices.DemandSink?.Invoke(new[] { new TelemetryBinding(key) });
        devices.DemandSink?.Invoke(new[] { new TelemetryBinding(key) });

        Assert.Single(runas.Requests);
        Assert.Equal(fans, ((HelperFpsClient)devices.FanSensors!).FanDemand);
    }

    // T977: a theme that binds only extra.* sensors must demand the fan poll (extras arrive only in it).
    [Fact]
    public void ExtraSensor_ExtraOnlyThemeBinding_TurnsFanDemandOn_OneElevation()
    {
        var runas = new WireLauncher(new ElevatedLaunchResult(new WireProcess(7777), 0));
        using ComposedDevices devices = ComposeExtra(runas, new WirePipe(7777));

        devices.DemandSink?.Invoke(new[] { new TelemetryBinding("extra.t1") });
        devices.DemandSink?.Invoke(new[] { new TelemetryBinding("extra.t1") });

        Assert.True(((HelperFpsClient)devices.FanSensors!).FanDemand, "extra.t1 binding did not turn fan demand on");
        Assert.Single(runas.Requests);
    }

    private ComposedDevices ComposeExtra(WireLauncher runas, IHelperPipeConnector pipe, IDeviceScheduler? scheduler = null) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            ElevatedLauncher = runas,
            HelperPipeConnector = pipe,
            HelperAppDirectory = _dir,
            PawnIoProbe = () => true,
            PermanentTargetDir = @"C:\Fake\Helper",
            PermanentProbe = _ => new PermanentHelperProbe(false),
            PermanentTaskRunner = (_, _) => new ElevatedLaunchResult(new WireProcess(7777), 0),
            ServerIdentity = (_, _) => true,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
            Scheduler = scheduler ?? o.Scheduler,
        }));

    // T977: a real fan poll (fake pipe) delivers the value through provider and engine; ids are mapped with BuildKey.
    [Fact]
    public async Task ExtraSensor_DemandedKey_ValueArrivesFromFanPoll_MissingSensorIsNull_NoExtraRequests()
    {
        const string id = "/amdcpu/0/temp/1";
        string key = ExtraSensorProvider.BuildKey(id);
        var pipe = new SensorPipe(7777)
        {
            SensorsJson = "[{\"id\":\"" + id + "\",\"name\":\"Package\",\"unit\":\"W\",\"v\":54.5}]",
        };
        var scheduler = new ManualScheduler();
        using ComposedDevices devices = ComposeExtra(new WireLauncher(new ElevatedLaunchResult(new WireProcess(7777), 0)), pipe, scheduler);
        var engine = (TelemetryEngine)Field(devices, "_extra");

        devices.DemandSink?.Invoke(new[] { new TelemetryBinding(key) });
        await devices.HelperLauncher!.RequestElevationAsync();
        TelemetryReading reading = default!;
        for (int i = 0; i < 100 && reading?.Status != TelemetryStatus.Ok; i++)
        {
            scheduler.TickSeconds();
            await Task.Delay(50);
            reading = engine.Get(key);
        }

        Assert.Equal(TelemetryStatus.Ok, reading!.Status);
        Assert.Equal(54.5, Assert.IsType<double>(reading.Value));
        Assert.Equal(key, Assert.Single(devices.ExtraSensors!.Sensors).Key);

        pipe.SensorsJson = "[]";
        object? gone = reading.Value;
        for (int i = 0; i < 100 && gone is not null; i++) // the helper heartbeat sends at most one request per second
        {
            scheduler.TickSeconds();
            await Task.Delay(50);
            devices.ExtraSensors.BeginTick();
            gone = devices.ExtraSensors.Read(key, string.Empty);
        }

        Assert.Null(gone);
        Assert.Contains("fans", pipe.Types);
        Assert.All(pipe.Types, t => Assert.Contains(t, new[] { "hello", "fps", "fans", "heartbeat" }));
    }

    [Fact]
    public void ExtraSensor_WithoutHelper_RegisteredEmpty_BindingDoesNotThrowOrLaunch()
    {
        using ComposedDevices devices = DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            ElevatedLauncher = null,
            HelperPipeConnector = null,
            PawnIoProbe = () => true,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
        }));

        devices.DemandSink?.Invoke(new[] { new TelemetryBinding("extra.t1") });

        Assert.NotNull(devices.ExtraSensors);
        Assert.Empty(devices.ExtraSensors!.Sensors);
        Assert.Null(devices.ExtraSensors.Read("extra.t1", string.Empty));
        Assert.Null(devices.HelperLauncher);
        Assert.IsNotType<HelperFpsClient>(devices.FanSensors);
    }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<(TimeSpan Period, Action Tick)> _ticks = new();
        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add((period, tick));
            return new Nop();
        }

        public void TickSeconds()
        {
            // One second of time: every job runs as often as its period fits (helper and engine ticks are 250 ms).
            foreach (var t in _ticks.ToArray())
                for (var at = t.Period; at <= TimeSpan.FromSeconds(1); at += t.Period) t.Tick();
        }

        private sealed class Nop : IDisposable { public void Dispose() { } }
    }

    // Like WirePipe, but "fans" answers with sensors.
    private sealed class SensorPipe : IHelperPipeConnector, IHelperChannel
    {
        private readonly int _serverPid;
        public SensorPipe(int serverPid) => _serverPid = serverPid;
        public string SensorsJson { get; set; } = "[]";
        public List<string> Types { get; } = new();

        public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout) => new(this, _serverPid);

        public string? Exchange(string requestJson, TimeSpan timeout)
        {
            using JsonDocument doc = JsonDocument.Parse(requestJson);
            JsonElement root = doc.RootElement;
            string type = root.GetProperty("type").GetString() ?? string.Empty;
            string head = "{\"v\":1,\"id\":" + root.GetProperty("id").GetInt32() + ",\"ok\":true,\"code\":\"ok\"";
            Types.Add(type);
            return type switch
            {
                "hello" => head + ",\"helperPid\":" + _serverPid + ",\"nonce\":\"" + root.GetProperty("nonce").GetString() + "\",\"protocol\":1,\"build\":\"test\"}",
                "fps" => head + ",\"pid\":" + _serverPid + ",\"fps\":60,\"state\":\"ok\",\"seq\":1}",
                "fans" => head + ",\"driver\":\"ok\",\"fans\":[],\"sensors\":" + SensorsJson + "}",
                _ => head + "}",
            };
        }

        public void Dispose() { }
    }
}
