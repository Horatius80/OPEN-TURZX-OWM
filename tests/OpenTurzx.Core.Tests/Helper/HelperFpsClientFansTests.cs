// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Telemetry.Providers;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S26 B2 RED: HelperFpsClient fan path. The heartbeat tick sends "fans" only when fan demand is set, and the
// cached reading is exposed through IFanSensors.Current (FanSnapshot: Status + Fans). Fakes only; headless.
// Seams are resolved by reflection so RED fails on the missing seam (message names it), not on compile:
//   HelperFpsClient.FanDemand { get; set; } (bool)   and   HelperFpsClient : IFanSensors.
public sealed class HelperFpsClientFansTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string PipeName = "OpenTURZX.Helper.test.instance";
    private const int HelperPid = 7777;

    [Fact]
    public void Tick_WithFanDemand_SendsFansRequest_AndExposesReadingsAsCurrent()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse
            {
                Ok = true,
                Driver = "ok",
                Fans = new List<HelperFan>
                {
                    new() { Id = "cpu", Name = "CPU Fan", Rpm = 1200 },
                    new() { Id = "case1", Name = "Case 1", Rpm = 900 },
                },
            },
        };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);

        client.Tick(null);

        Assert.Equal(1, channel.CountOf("fans"));
        var snap = CurrentFans(client);
        Assert.Equal("Ok", StatusOf(snap));
        var fans = FansOf(snap);
        Assert.Equal(2, fans.Count);
        Assert.Equal("CPU Fan", Prop(fans[0], "Name"));
        Assert.Equal(1200, Prop(fans[0], "Rpm"));
        Assert.Equal("Case 1", Prop(fans[1], "Name"));
        Assert.Equal(900, Prop(fans[1], "Rpm"));
    }

    [Fact]
    public void Tick_WithoutFanDemand_DoesNotSendFansRequest()
    {
        var channel = new FanScriptedChannel();
        var client = NewClient(channel);
        Assert.True(client.Connect());

        client.Tick(null);

        // Non-vacuous: the heartbeat itself was sent on this tick.
        Assert.Equal(1, channel.CountOf("heartbeat"));
        Assert.Equal(0, channel.CountOf("fans"));
    }

    [Theory]
    [InlineData("missing", "Missing")]
    [InlineData("error", "Error")]
    public void Tick_FanDriverState_MapsToSnapshotStatus(string driver, string expectedStatus)
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse { Ok = true, Driver = driver, Fans = new List<HelperFan>() },
        };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);

        client.Tick(null);

        Assert.Equal(1, channel.CountOf("fans"));
        Assert.Equal(expectedStatus, StatusOf(CurrentFans(client)));
    }

    [Fact]
    public void Tick_OldHelperAnswersFansWithBadRequest_IsUnavailable()
    {
        var channel = new FanScriptedChannel { BadRequestForFans = true };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);

        client.Tick(null);

        Assert.Equal(1, channel.CountOf("fans"));
        Assert.Equal("Unavailable", StatusOf(CurrentFans(client)));
    }

    [Fact]
    public void Current_WithoutConnectedHelper_IsUnavailableWithNoFans()
    {
        var channel = new FanScriptedChannel();
        var client = NewClient(channel);
        SetFanDemand(client, true);

        var snap = CurrentFans(client);

        Assert.Equal("Unavailable", StatusOf(snap));
        Assert.Empty(FansOf(snap));
        Assert.Empty(channel.Requests);
    }

    [Fact]
    public void Connect_FanOnlyDemand_DoesNotStartEtwFpsMode()
    {
        var channel = new FanScriptedChannel();
        var client = NewClient(channel);
        SetFpsDemand(client, false);
        SetFanDemand(client, true);

        Assert.True(client.Connect());

        // Non-vacuous: the hello handshake ran.
        Assert.Equal(1, channel.CountOf("hello"));
        Assert.False(channel.Requests.Any(r => r.Contains("\"fps\"")), "start(mode fps) sent for fan-only demand");
    }

    [Fact]
    public void Connect_FpsAndFanDemand_StartsFpsMode_AndTicksFansAndFps()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse
            {
                Ok = true,
                Driver = "ok",
                Fans = new List<HelperFan> { new() { Id = "cpu", Name = "CPU Fan", Rpm = 1200 } },
            },
            FpsReply = new FpsResponse { Ok = true, Pid = 4242, Fps = 144.0 },
        };
        var client = NewClient(channel);
        SetFpsDemand(client, true);
        SetFanDemand(client, true);

        Assert.True(client.Connect());
        client.Tick(4242);

        Assert.True(channel.Requests.Any(r => ClientFakeChannel.TypeOf(r) == "start" && r.Contains("\"fps\"")),
            "start(mode fps) not sent when FPS is demanded together with fans (FanDemand suppresses it)");
        Assert.Equal(1, channel.CountOf("fans"));
        Assert.Equal(1, channel.CountOf("fps"));
        Assert.Equal<double?>(144.0, client.Current.Fps);
        Assert.Equal("Ok", StatusOf(CurrentFans(client)));
    }

    // S26 RED: FPS demand turning on after a fan-only connect must start ETW once (S08 HLP4: start is idempotent).
    [Fact]
    public void LateFpsDemand_OnConnectedFanClient_SendsStartFpsOnce_AndFpsValuesFlow()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse
            {
                Ok = true,
                Driver = "ok",
                Fans = new List<HelperFan> { new() { Id = "cpu", Name = "CPU Fan", Rpm = 1200 } },
            },
            FpsReply = new FpsResponse { Ok = true, Pid = 4242, Fps = 144.0 },
        };
        var client = NewClient(channel);
        SetFpsDemand(client, false);
        SetFanDemand(client, true);
        Assert.True(client.Connect());

        // Non-vacuous: fan-only connect did not start ETW.
        Assert.Equal(0, channel.CountOf("start"));

        SetFpsDemand(client, true);
        client.Tick(4242);

        Assert.Equal(1, channel.CountOf("start"));
        Assert.Equal(1, channel.CountOf("fps"));
        Assert.Equal<double?>(144.0, client.Current.Fps);
        Assert.Equal("Ok", StatusOf(CurrentFans(client)));

        client.Tick(4242);

        Assert.Equal(1, channel.CountOf("start"));
        Assert.Equal(2, channel.CountOf("fps"));
    }

    // S26 RED: FPS demand turning off on a connected client sends stop once and keeps fan polling running.
    [Fact]
    public void LateFpsDemandOff_OnConnectedFanClient_SendsStopOnce_AndKeepsFansRunning()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse
            {
                Ok = true,
                Driver = "ok",
                Fans = new List<HelperFan> { new() { Id = "cpu", Name = "CPU Fan", Rpm = 1200 } },
            },
            FpsReply = new FpsResponse { Ok = true, Pid = 4242, Fps = 144.0 },
        };
        var client = NewClient(channel);
        SetFpsDemand(client, false);
        SetFanDemand(client, true);
        Assert.True(client.Connect());
        SetFpsDemand(client, true);
        client.Tick(4242);
        int fansBefore = channel.CountOf("fans");

        SetFpsDemand(client, false);
        client.Tick(null);

        Assert.Equal(1, channel.CountOf("stop"));
        Assert.Equal(fansBefore + 1, channel.CountOf("fans"));
        Assert.Equal("Ok", StatusOf(CurrentFans(client)));
    }

    // ---- T30c RED: volts travel HelperServer cache -> pipe -> HelperFpsClient -> FanSnapshot.Volts (VoltSensor list).
    // Fakes only; headless. Guards (no volts, ok=false, "volts":null, Close) pass on the current code and must stay green.
    [Fact]
    public void T30c_Tick_WithVolts_ExposesSameVoltSensorsOnCurrent()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse
            {
                Ok = true,
                Driver = "ok",
                Fans = new List<HelperFan> { new() { Id = "cpu", Name = "CPU Fan", Rpm = 1200 } },
                Volts = new List<HelperVolt>
                {
                    new() { Id = "/lpc/it8689e/0/voltage/0", Name = "+12V", Volts = 12.25 },
                    new() { Id = "/lpc/it8689e/0/voltage/1", Name = "Vcore", Volts = null },
                },
            },
        };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);

        client.Tick(null);

        var snap = CurrentFans(client);
        Assert.Equal("Ok", StatusOf(snap));
        var volts = VoltsOf(snap);
        Assert.Equal(2, volts.Count);
        Assert.Equal("/lpc/it8689e/0/voltage/0", Prop(volts[0], "Id"));
        Assert.Equal("+12V", Prop(volts[0], "Name"));
        Assert.Equal<double?>(12.25, (double?)Prop(volts[0], "Volts"));
        Assert.Equal("Vcore", Prop(volts[1], "Name"));
        Assert.Null(Prop(volts[1], "Volts"));
    }

    [Fact]
    public void T30c_Tick_FanResponseWithoutVolts_ExposesEmptyVolts()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse
            {
                Ok = true,
                Driver = "ok",
                Fans = new List<HelperFan> { new() { Id = "cpu", Name = "CPU Fan", Rpm = 1200 } },
            },
        };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);

        client.Tick(null);

        var snap = CurrentFans(client);
        Assert.Equal("Ok", StatusOf(snap));
        Assert.Single(FansOf(snap));
        Assert.Empty(VoltsOf(snap));
    }

    [Fact]
    public void T30c_Tick_VoltsJsonNull_DoesNotThrow_ExposesEmptyVolts()
    {
        var channel = new FanScriptedChannel
        {
            RawFanReply = "{\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\",\"fans\":[],\"volts\":null}",
        };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);

        var ex = Record.Exception(() => client.Tick(null));

        Assert.Null(ex);
        var snap = CurrentFans(client);
        Assert.Equal("Ok", StatusOf(snap));
        Assert.Empty(VoltsOf(snap));
    }

    [Fact]
    public void T30c_Tick_NotOkReply_ExposesUnavailableWithNoVolts()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse
            {
                Ok = false,
                Driver = "ok",
                Volts = new List<HelperVolt> { new() { Id = "/lpc/it8689e/0/voltage/0", Name = "+12V", Volts = 12.25 } },
            },
        };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);

        client.Tick(null);

        var snap = CurrentFans(client);
        Assert.Equal("Unavailable", StatusOf(snap));
        Assert.Empty(VoltsOf(snap));
    }

    [Fact]
    public void T30c_Close_ClearsVoltsFromCurrent()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse
            {
                Ok = true,
                Driver = "ok",
                Volts = new List<HelperVolt> { new() { Id = "/lpc/it8689e/0/voltage/0", Name = "+12V", Volts = 12.25 } },
            },
        };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);
        client.Tick(null);
        Assert.Single(VoltsOf(CurrentFans(client)));

        client.Close();

        var snap = CurrentFans(client);
        Assert.Equal("Unavailable", StatusOf(snap));
        Assert.Empty(VoltsOf(snap));
    }

    private static List<object> VoltsOf(object snap)
    {
        var volts = Prop(snap, "Volts");
        Assert.True(volts is IEnumerable, "FanSnapshot.Volts is missing or null (T30c: client must map FanResponse.Volts).");
        return ((IEnumerable)volts!).Cast<object>().ToList();
    }

    // T281 RED: the client exposes the latest CpuTemp/CpuPower of the fans poll; old helper JSON without them -> null.
    [Fact]
    public void T281_Tick_ExposesCpuTempAndPower_AndNullForOldHelperJson()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = new FanResponse { Ok = true, Driver = "ok", CpuTemp = 55.25, CpuPower = 54.2 },
        };
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);

        client.Tick(null);

        Assert.Equal(55.25, client.CpuTemp);
        Assert.Equal(54.2, client.CpuPower);

        channel.RawFanReply = "{\"v\":1,\"id\":3,\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\",\"fans\":[]}";
        client.Tick(null);

        Assert.Null(client.CpuTemp);
        Assert.Null(client.CpuPower);
    }

    [Fact]
    public void T976_Tick_ExposesSensorsAndValuesById()
    {
        var channel = new FanScriptedChannel
        {
            FanReply = SensorReply(
                new HelperSensor { Id = "/amdcpu/0/power/0", Name = "Package", Unit = "W", Value = 54.5 },
                new HelperSensor { Id = "/amdcpu/0/clock/1", Name = "Core", Unit = "MHz", Value = null }),
        };
        var client = TickedClient(channel);

        var rows = SensorsOf(client);
        Assert.Equal(2, rows.Count);
        Assert.Equal(
            new ExtraSensor("/amdcpu/0/power/0", "Package", ExtraSensorProvider.BuildKey("/amdcpu/0/power/0"), "W", true),
            rows[0]);
        Assert.Equal("MHz", rows[1].Unit);
        var values = ValuesOf(client);
        Assert.Equal(54.5, values["/amdcpu/0/power/0"]);
        Assert.Null(values["/amdcpu/0/clock/1"]);
    }

    [Theory]
    [InlineData("{\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\",\"fans\":[]}")]
    [InlineData("{\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\",\"fans\":[],\"sensors\":null}")]
    [InlineData("{\"ok\":false,\"driver\":\"ok\",\"sensors\":[{\"id\":\"a\",\"v\":1}]}")]
    [InlineData("{\"ok\":true,\"driver\":\"error\",\"sensors\":[{\"id\":\"a\",\"v\":1}]}")]
    [InlineData("not json")]
    public void T976_Tick_OldOrFailedReply_EmptiesSensors(string raw)
    {
        var channel = new FanScriptedChannel { FanReply = OneSensorReply() };
        var client = TickedClient(channel);
        Assert.Single(SensorsOf(client));

        channel.RawFanReply = raw;
        client.Tick(null);

        Assert.Empty(SensorsOf(client));
        Assert.Empty(ValuesOf(client));
    }

    [Theory]
    [InlineData("close")]
    [InlineData("status")]
    [InlineData("fans-timeout")]
    [InlineData("dead-link")]
    public void T976_LostLink_EmptiesSensors(string how)
    {
        var channel = new FanScriptedChannel { FanReply = OneSensorReply() };
        var client = TickedClient(channel);
        Assert.Single(SensorsOf(client));

        switch (how)
        {
            case "close":
                client.Close();
                break;
            case "status":
                client.SetFanStatus(FanStatus.Unavailable);
                break;
            case "fans-timeout":
                channel.Silent = type => type == "fans";
                client.Tick(null);
                break;
            default:
                // Two silent heartbeats never reach TickFans; only Fail() can empty the list.
                channel.Silent = _ => true;
                client.Tick(null);
                client.Tick(null);
                break;
        }

        Assert.Empty(SensorsOf(client));
        Assert.Empty(ValuesOf(client));
    }

    private static FanResponse SensorReply(params HelperSensor[] sensors) =>
        new() { Ok = true, Driver = "ok", Sensors = sensors };

    private static FanResponse OneSensorReply() =>
        SensorReply(new HelperSensor { Id = "/amdcpu/0/power/0", Name = "Package", Unit = "W", Value = 54.5 });

    private static HelperFpsClient TickedClient(FanScriptedChannel channel)
    {
        var client = NewClient(channel);
        Assert.True(client.Connect());
        SetFanDemand(client, true);
        client.Tick(null);
        return client;
    }

    private static IReadOnlyList<ExtraSensor> SensorsOf(HelperFpsClient client)
    {
        var source = (object)client as IExtraSensorSource;
        Assert.True(source is not null, "seam missing: HelperFpsClient : IExtraSensorSource");
        return source!.Sensors;
    }

    private static IReadOnlyDictionary<string, double?> ValuesOf(HelperFpsClient client) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, double?>>(Prop(client, "ExtraValues"));

    private static HelperFpsClient NewClient(FanScriptedChannel channel) =>
        new(new FanScriptedConnector(channel), new FanFakeProcess(HelperPid), PipeName, Nonce);

    private static void SetFpsDemand(HelperFpsClient client, bool on)
    {
        var pi = typeof(HelperFpsClient).GetProperty("FpsDemand", BindingFlags.Public | BindingFlags.Instance);
        Assert.True(pi is not null, "seam missing: HelperFpsClient.FpsDemand { get; set; } (FPS demand flag, independent of FanDemand)");
        pi!.SetValue(client, on);
    }

    private static void SetFanDemand(HelperFpsClient client, bool on)
    {
        var pi = typeof(HelperFpsClient).GetProperty("FanDemand", BindingFlags.Public | BindingFlags.Instance);
        Assert.True(pi is not null, "seam missing: HelperFpsClient.FanDemand { get; set; } (fan demand flag)");
        pi!.SetValue(client, on);
    }

    // Returns the FanSnapshot from IFanSensors.Current (resolved by interface name, no compile dependency).
    private static object CurrentFans(HelperFpsClient client)
    {
        var iface = typeof(HelperFpsClient).GetInterfaces().FirstOrDefault(i => i.Name == "IFanSensors");
        Assert.True(iface is not null, "seam missing: HelperFpsClient : IFanSensors (Current -> FanSnapshot)");
        var pi = iface!.GetProperty("Current");
        Assert.True(pi is not null, "seam missing: IFanSensors.Current");
        var snap = pi!.GetValue(client);
        Assert.True(snap is not null, "IFanSensors.Current returned null");
        return snap!;
    }

    private static string StatusOf(object snap) => Assert.IsType<string>(Prop(snap, "Status")?.ToString());

    private static List<object> FansOf(object snap)
    {
        var fans = Prop(snap, "Fans");
        Assert.True(fans is IEnumerable, "FanSnapshot.Fans missing");
        return ((IEnumerable)fans!).Cast<object>().ToList();
    }

    private static object? Prop(object target, string name)
    {
        var pi = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(pi is not null, $"seam missing: {target.GetType().Name}.{name}");
        return pi!.GetValue(target);
    }

    private sealed class FanScriptedChannel : IHelperChannel
    {
        public List<string> Requests { get; } = new();
        public FanResponse? FanReply { get; set; }
        public string? RawFanReply { get; set; }
        public bool BadRequestForFans { get; set; }
        public FpsResponse? FpsReply { get; set; }

        public Func<string?, bool> Silent { get; set; } = _ => false;

        public string? Exchange(string requestJson, TimeSpan timeout)
        {
            Requests.Add(requestJson);
            if (Silent(ClientFakeChannel.TypeOf(requestJson))) return null;
            return ClientFakeChannel.TypeOf(requestJson) switch
            {
                "hello" => JsonSerializer.Serialize(new HelloResponse { Ok = true, HelperPid = HelperPid, Nonce = Nonce }),
                "fans" when BadRequestForFans => JsonSerializer.Serialize(new HelperResponse { Ok = false, Code = "bad-request" }),
                "fans" when RawFanReply is not null => RawFanReply,
                "fans" => JsonSerializer.Serialize(FanReply ?? new FanResponse { Ok = true, Driver = "ok" }),
                "fps" => JsonSerializer.Serialize(FpsReply ?? new FpsResponse { Ok = true }),
                _ => JsonSerializer.Serialize(new HelperResponse { Ok = true }),
            };
        }

        public int CountOf(string type) => Requests.Count(r => ClientFakeChannel.TypeOf(r) == type);

        public void Dispose()
        {
        }
    }

    private sealed class FanScriptedConnector : IHelperPipeConnector
    {
        private readonly FanScriptedChannel _channel;

        public FanScriptedConnector(FanScriptedChannel channel) => _channel = channel;

        public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout) =>
            new(_channel, HelperPid);
    }

    private sealed class FanFakeProcess : IElevatedProcess
    {
        public FanFakeProcess(int processId) => ProcessId = processId;

        public int ProcessId { get; }

        public void Kill()
        {
        }
    }
}
