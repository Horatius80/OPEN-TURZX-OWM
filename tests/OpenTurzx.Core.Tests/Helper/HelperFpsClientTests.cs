// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP-I4a RED tests: HelperFpsClient (HLP2, HLP6, HLP7; HLP-T10, HLP-T13; A22). Fakes only; headless.
// Fake clock = ClientFakeClock, advanced by the fake channel on every timed-out exchange (HLP7 2 s).
public sealed class HelperFpsClientTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string OtherNonce = "ffeeddccbbaa99887766554433221100";
    private const string PipeName = "OpenTURZX.Helper.test.instance";
    private const int HelperPid = 7777;
    private const int TargetPid = 4242;
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";

    // HLP-T10: server PID mismatch -> helper-unavailable; disconnect before any request; no retry on another pipe.
    [Fact]
    public void Connect_ServerPidMismatch_IsHelperUnavailableWithoutHello()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock);
        var connector = new ClientFakePipeConnector(serverProcessId: 9999, channel);
        var client = new HelperFpsClient(connector, new ClientFakeProcess(HelperPid), PipeName, Nonce);

        var connected = client.Connect();

        Assert.False(connected);
        Assert.Equal(HelperLinkState.HelperUnavailable, client.State);
        Assert.True(channel.Disposed);
        Assert.Empty(channel.Requests);
        Assert.Equal(1, connector.ConnectCount);
    }

    // HLP-T10: hello echoes a different nonce -> helper-unavailable, pipe closed.
    [Fact]
    public void Connect_HelloNonceMismatch_IsHelperUnavailableAndChannelClosed()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock) { EchoNonce = OtherNonce };
        var connector = new ClientFakePipeConnector(HelperPid, channel);
        var client = new HelperFpsClient(connector, new ClientFakeProcess(HelperPid), PipeName, Nonce);

        var connected = client.Connect();

        Assert.False(connected);
        Assert.Equal(HelperLinkState.HelperUnavailable, client.State);
        Assert.True(channel.Disposed);
        Assert.Single(channel.Requests);
        Assert.Equal("hello", ClientFakeChannel.TypeOf(channel.Requests[0]));
    }

    // HLP-T10: hello reports a helperPid other than the launched process -> helper-unavailable, pipe closed.
    [Fact]
    public void Connect_HelloHelperPidMismatch_IsHelperUnavailableAndChannelClosed()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock) { ReportedHelperPid = 1234 };
        var connector = new ClientFakePipeConnector(HelperPid, channel);
        var client = new HelperFpsClient(connector, new ClientFakeProcess(HelperPid), PipeName, Nonce);

        var connected = client.Connect();

        Assert.False(connected);
        Assert.Equal(HelperLinkState.HelperUnavailable, client.State);
        Assert.True(channel.Disposed);
    }

    // HLP-T10 positive control: matching PID and nonce -> connected, hello sent once with the nonce.
    [Fact]
    public void Connect_MatchingPidAndNonce_IsConnectedAfterHello()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock);
        var connector = new ClientFakePipeConnector(HelperPid, channel);
        var client = new HelperFpsClient(connector, new ClientFakeProcess(HelperPid), PipeName, Nonce);

        var connected = client.Connect();

        Assert.True(connected);
        Assert.Equal(HelperLinkState.Connected, client.State);
        Assert.False(channel.Disposed);
        Assert.Equal(2, channel.Requests.Count);
        Assert.Equal("hello", ClientFakeChannel.TypeOf(channel.Requests[0]));
        Assert.Equal(Nonce, ClientFakeChannel.FieldOf(channel.Requests[0], "nonce"));
        Assert.Equal("start", ClientFakeChannel.TypeOf(channel.Requests[1]));
        Assert.Equal(PipeName, connector.LastPipeName);
    }

    // HLP-T13: each 1000 ms tick sends fps for the target pid, or heartbeat without a target; fps value reaches IFpsSource.
    [Fact]
    public void Tick_SendsFpsForTargetAndHeartbeatWithoutTarget()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock) { FpsValue = 59.5 };
        var client = ConnectedClient(channel, clock);

        client.Tick(TargetPid);
        Assert.Equal(59.5, client.Current.Fps);
        clock.Advance(TimeSpan.FromMilliseconds(1000));
        client.Tick(null);

        // Connect sends hello then start (HLP4); the ticks follow.
        Assert.Equal(4, channel.Requests.Count);
        Assert.Equal("start", ClientFakeChannel.TypeOf(channel.Requests[1]));
        Assert.Equal("fps", ClientFakeChannel.TypeOf(channel.Requests[2]));
        Assert.Equal(TargetPid, ClientFakeChannel.IntFieldOf(channel.Requests[2], "pid"));
        Assert.Equal("heartbeat", ClientFakeChannel.TypeOf(channel.Requests[3]));
        Assert.Equal(0.0, client.Current.Fps);
        Assert.Equal(string.Empty, client.Current.Target);
        Assert.Equal(HelperLinkState.Connected, client.State);
    }

    // HLP-T13 / HLP7: request/response timeout is 2 s; two consecutive timeouts -> helper-unavailable, pipe closed.
    [Fact]
    public void Tick_TwoConsecutiveTimeouts_MakeHelperUnavailableAndCloseChannel()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock);
        var client = ConnectedClient(channel, clock);
        var elapsedBefore = clock.Elapsed;
        channel.TimeoutNext = 2;

        client.Tick(TargetPid);
        Assert.Equal(HelperLinkState.Connected, client.State);
        Assert.False(channel.Disposed);

        client.Tick(TargetPid);
        Assert.Equal(HelperLinkState.HelperUnavailable, client.State);
        Assert.True(channel.Disposed);
        Assert.Equal(2, channel.TimeoutsUsed.Count);
        Assert.All(channel.TimeoutsUsed, t => Assert.Equal(TimeSpan.FromSeconds(2), t));
        Assert.Equal(TimeSpan.FromSeconds(4), clock.Elapsed - elapsedBefore);
    }

    // HLP-T13 / HLP7: a successful exchange between two timeouts resets the count -> stays connected.
    [Fact]
    public void Tick_NonConsecutiveTimeouts_StayConnected()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock);
        var client = ConnectedClient(channel, clock);

        channel.TimeoutNext = 1;
        client.Tick(TargetPid);
        client.Tick(TargetPid);
        channel.TimeoutNext = 1;
        client.Tick(TargetPid);

        Assert.Equal(HelperLinkState.Connected, client.State);
        Assert.False(channel.Disposed);
        Assert.Equal(2, channel.TimeoutsUsed.Count);
    }

    // Stop path at client level: Close closes the pipe exactly once and reports Disconnected.
    [Fact]
    public void Close_ClosesChannelAndReportsDisconnected()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock);
        var client = ConnectedClient(channel, clock);

        client.Close();

        Assert.True(channel.Disposed);
        Assert.Equal(HelperLinkState.Disconnected, client.State);
    }

    private static HelperFpsClient ConnectedClient(ClientFakeChannel channel, ClientFakeClock clock)
    {
        var connector = new ClientFakePipeConnector(HelperPid, channel);
        var client = new HelperFpsClient(connector, new ClientFakeProcess(HelperPid), PipeName, Nonce);
        Assert.True(client.Connect());
        Assert.Equal(HelperLinkState.Connected, client.State);
        return client;
    }
    // S08 HLP4 `start` {mode}: Connect sends exactly one start (mode "fps") after hello, before any fps. RED: no start sent.
    [Fact]
    public void Connect_AfterHello_SendsOneStartWithModeBeforeAnyFps()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock);
        var connector = new ClientFakePipeConnector(HelperPid, channel);
        var client = new HelperFpsClient(connector, new ClientFakeProcess(HelperPid), PipeName, Nonce);

        Assert.True(client.Connect());
        client.Tick(TargetPid);

        var starts = channel.Requests.FindAll(r => ClientFakeChannel.TypeOf(r) == "start");
        Assert.Single(starts);
        Assert.Equal("fps", ClientFakeChannel.FieldOf(starts[0], "mode"));
        var startIndex = channel.Requests.FindIndex(r => ClientFakeChannel.TypeOf(r) == "start");
        var fpsIndex = channel.Requests.FindIndex(r => ClientFakeChannel.TypeOf(r) == "fps");
        Assert.True(fpsIndex > startIndex, $"fps at {fpsIndex} before start at {startIndex}");
        Assert.Equal(HelperLinkState.Connected, client.State);
    }

    // S08 HLP4: a start error reply -> helper-unavailable, pipe closed, Connect false.
    [Fact]
    public void Connect_StartError_IsHelperUnavailableAndChannelClosed()
    {
        var clock = new ClientFakeClock();
        var channel = new ClientFakeChannel(HelperPid, clock) { StartErrorCode = HelperCodes.SessionError };
        var connector = new ClientFakePipeConnector(HelperPid, channel);
        var client = new HelperFpsClient(connector, new ClientFakeProcess(HelperPid), PipeName, Nonce);

        var connected = client.Connect();

        Assert.False(connected);
        Assert.Equal(HelperLinkState.HelperUnavailable, client.State);
        Assert.True(channel.Disposed);
        Assert.Contains(channel.Requests, r => ClientFakeChannel.TypeOf(r) == "start");
    }

    // End-to-end over the real HelperServer (duplex stream, fake ETW). The fake pipeline only yields values while an
    // ETW session is started, as the real one does. RED: client never sends start -> fps is no-target (Fps 0).
    [Fact]
    public void EndToEnd_HelloStartFps_ReturnsFakeEtwValueNotNoTarget()
    {
        var clock = new FakeClock();
        var sessions = new FakeEtwSessionFactory();
        var registry = new FakeTraceRegistry();
        var inner = new FakeFpsPipeline();
        inner.Values[TargetPid] = 59.5;
        var gated = new EtwGatedFpsPipeline(sessions, inner);
        var pair = DuplexPair.Create();
        using var cts = new CancellationTokenSource();
        var server = new HelperServer(new HelperServerOptions(Nonce, 4242, UserSid, HelperPid, "test"), sessions, registry, gated, clock);
        _ = server.RunAsync(pair.Server, cts.Token);
        var client = new HelperFpsClient(new ClientFakePipeConnector(HelperPid, new DuplexHelperChannel(pair.Client)),
            new ClientFakeProcess(HelperPid), PipeName, Nonce);
        try
        {
            Assert.True(client.Connect());
            client.Tick(TargetPid);

            Assert.Single(sessions.Sessions);
            Assert.Equal(1, sessions.Sessions[0].Starts);
            Assert.Equal(TargetPid.ToString(), client.Current.Target);
            Assert.Equal(59.5, client.Current.Fps);
        }
        finally
        {
            cts.Cancel();
            client.Close();
        }
    }

}

internal sealed class ClientFakeClock
{
    public TimeSpan Elapsed { get; private set; }

    public void Advance(TimeSpan by) => Elapsed += by;
}

internal sealed class ClientFakeProcess : IElevatedProcess
{
    public ClientFakeProcess(int processId) => ProcessId = processId;

    public int ProcessId { get; }

    public bool Killed { get; private set; }

    public void Kill() => Killed = true;
}

// In-memory helper: answers hello/fps/heartbeat/stop as the real helper would (HLP4). A timed-out exchange returns null.
internal sealed class ClientFakeChannel : IHelperChannel
{
    private readonly int _helperPid;
    private readonly ClientFakeClock _clock;

    public ClientFakeChannel(int helperPid, ClientFakeClock clock)
    {
        _helperPid = helperPid;
        _clock = clock;
        ReportedHelperPid = helperPid;
    }

    public string? EchoNonce { get; init; }

    public int ReportedHelperPid { get; init; }

    public double FpsValue { get; set; } = 60.0;

    public string? StartErrorCode { get; init; }

    public int TimeoutNext { get; set; }

    public List<string> Requests { get; } = new();

    public List<TimeSpan> TimeoutsUsed { get; } = new();

    public bool Disposed { get; private set; }

    public string? Exchange(string requestJson, TimeSpan timeout)
    {
        Requests.Add(requestJson);
        if (TimeoutNext > 0)
        {
            TimeoutNext--;
            TimeoutsUsed.Add(timeout);
            _clock.Advance(timeout);
            return null;
        }

        using var doc = JsonDocument.Parse(requestJson);
        var root = doc.RootElement;
        var id = root.GetProperty("id").GetInt32();
        switch (root.GetProperty("type").GetString())
        {
            case "hello":
                var echo = EchoNonce ?? root.GetProperty("nonce").GetString();
                return $"{{\"v\":1,\"id\":{id},\"ok\":true,\"code\":\"ok\",\"helperPid\":{ReportedHelperPid},\"nonce\":\"{echo}\",\"protocol\":1,\"build\":\"test\"}}";
            case "start":
                return StartErrorCode is null
                    ? $"{{\"v\":1,\"id\":{id},\"ok\":true,\"code\":\"ok\"}}"
                    : $"{{\"v\":1,\"id\":{id},\"ok\":false,\"code\":\"{StartErrorCode}\"}}";
            case "fps":
                var pid = root.GetProperty("pid").GetInt32();
                return $"{{\"v\":1,\"id\":{id},\"ok\":true,\"code\":\"ok\",\"pid\":{pid},\"fps\":{FpsValue.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"state\":\"ok\",\"seq\":1}}";
            default:
                return $"{{\"v\":1,\"id\":{id},\"ok\":true,\"code\":\"ok\"}}";
        }
    }

    public void Dispose() => Disposed = true;

    public static string? TypeOf(string json) => FieldOf(json, "type");

    public static string? FieldOf(string json, string name)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty(name).GetString();
    }

    public static int IntFieldOf(string json, string name)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty(name).GetInt32();
    }
}

internal sealed class ClientFakePipeConnector : IHelperPipeConnector
{
    private readonly IHelperChannel _channel;
    private readonly int _serverProcessId;

    public ClientFakePipeConnector(int serverProcessId, IHelperChannel channel)
    {
        _serverProcessId = serverProcessId;
        _channel = channel;
    }

    public int ConnectCount { get; private set; }

    public string? LastPipeName { get; private set; }

    public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout)
    {
        ConnectCount++;
        LastPipeName = pipeName;
        return new HelperPipeConnection(_channel, _serverProcessId);
    }
}

// Real HelperServer answers only while an ETW session is started (HLP4 start); mirrors the production gating.
internal sealed class EtwGatedFpsPipeline : IHelperFpsPipeline
{
    private readonly FakeEtwSessionFactory _sessions;
    private readonly FakeFpsPipeline _inner;

    public EtwGatedFpsPipeline(FakeEtwSessionFactory sessions, FakeFpsPipeline inner)
    {
        _sessions = sessions;
        _inner = inner;
    }

    public HelperFpsReading? Read(int pid) =>
        _sessions.Sessions.Exists(x => x.Starts > 0 && x.Stops == 0) ? _inner.Read(pid) : null;
}

// Client side of the in-memory duplex pair: FrameCodec framing, bounded wait per exchange.
internal sealed class DuplexHelperChannel : IHelperChannel
{
    private readonly Stream _stream;

    public DuplexHelperChannel(Stream stream) => _stream = stream;

    public string? Exchange(string requestJson, TimeSpan timeout)
    {
        FrameCodec.WriteFrame(_stream, Encoding.UTF8.GetBytes(requestJson));
        var read = Task.Run(() => FrameCodec.ReadFrame(_stream));
        return read.Wait(timeout) ? Encoding.UTF8.GetString(read.Result) : null;
    }

    public void Dispose() => _stream.Dispose();
}
