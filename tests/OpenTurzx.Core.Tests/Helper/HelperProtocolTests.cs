// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP3 (bad-version), HLP4 (message schema, exact wire field names). HLP-T3 + JSON round-trip. Headless.
public sealed class HelperProtocolTests
{
    private static string[] Names(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }

    private static string[] Sorted(params string[] names) =>
        names.OrderBy(n => n, StringComparer.Ordinal).ToArray();

    [Fact]
    public void HLP_T3_VersionMismatch_RequestFrame_ReturnsBadVersionWithSupportedList()
    {
        var frame = Encoding.UTF8.GetBytes("{\"v\":2,\"id\":7,\"type\":\"status\"}");
        using var ms = new MemoryStream();
        FrameCodec.WriteFrame(ms, frame);
        ms.Position = 0;
        var payload = FrameCodec.ReadFrame(ms);

        var reply = HelperProtocol.CheckVersion(payload);

        Assert.NotNull(reply);
        Assert.False(reply!.Ok);
        Assert.Equal(HelperCodes.BadVersion, reply.Code);
        Assert.Equal(new[] { 1 }, reply.Supported);
        Assert.Equal(Sorted("ok", "code", "supported"), Names(HelperProtocol.ToJson(reply)));
    }

    [Fact]
    public void HLP_T3_MatchingVersion_IsNotRejected()
    {
        var payload = Encoding.UTF8.GetBytes("{\"v\":1,\"id\":7,\"type\":\"status\"}");

        var reply = HelperProtocol.CheckVersion(payload);

        Assert.Null(reply);
    }

    [Fact]
    public void Hello_Request_RoundTripsWithExactFieldNames()
    {
        var msg = new HelloRequest { Id = 1, Nonce = "00ff" };

        var json = HelperProtocol.ToJson(msg);

        Assert.Equal(Sorted("v", "id", "type", "nonce"), Names(json));
        var back = HelperProtocol.FromJson<HelloRequest>(json);
        Assert.Equal(1, back.V);
        Assert.Equal(1, back.Id);
        Assert.Equal("hello", back.Type);
        Assert.Equal("00ff", back.Nonce);
    }

    [Fact]
    public void Status_Request_RoundTripsWithExactFieldNames()
    {
        var json = HelperProtocol.ToJson(new StatusRequest { Id = 2 });

        Assert.Equal(Sorted("v", "id", "type"), Names(json));
        var back = HelperProtocol.FromJson<StatusRequest>(json);
        Assert.Equal(2, back.Id);
        Assert.Equal("status", back.Type);
    }

    [Fact]
    public void Start_Request_RoundTripsWithExactFieldNames()
    {
        var json = HelperProtocol.ToJson(new StartRequest { Id = 3, Mode = "fps" });

        Assert.Equal(Sorted("v", "id", "type", "mode"), Names(json));
        var back = HelperProtocol.FromJson<StartRequest>(json);
        Assert.Equal("start", back.Type);
        Assert.Equal("fps", back.Mode);
    }

    [Fact]
    public void Stop_Request_RoundTripsWithExactFieldNames()
    {
        var json = HelperProtocol.ToJson(new StopRequest { Id = 4 });

        Assert.Equal(Sorted("v", "id", "type"), Names(json));
        var back = HelperProtocol.FromJson<StopRequest>(json);
        Assert.Equal(4, back.Id);
        Assert.Equal("stop", back.Type);
    }

    [Fact]
    public void Fps_Request_RoundTripsWithExactFieldNames()
    {
        var json = HelperProtocol.ToJson(new FpsRequest { Id = 5, Pid = 4242 });

        Assert.Equal(Sorted("v", "id", "type", "pid"), Names(json));
        var back = HelperProtocol.FromJson<FpsRequest>(json);
        Assert.Equal(4242, back.Pid);
        Assert.Equal("fps", back.Type);
    }

    [Fact]
    public void Heartbeat_Request_RoundTripsWithExactFieldNames()
    {
        var json = HelperProtocol.ToJson(new HeartbeatRequest { Id = 6 });

        Assert.Equal(Sorted("v", "id", "type"), Names(json));
        var back = HelperProtocol.FromJson<HeartbeatRequest>(json);
        Assert.Equal("heartbeat", back.Type);
    }

    [Fact]
    public void Hello_Response_RoundTripsWithExactFieldNames()
    {
        var msg = new HelloResponse
        {
            Id = 1, Ok = true, Code = HelperCodes.Ok,
            HelperPid = 999, Nonce = "00ff", Protocol = 1, Build = "test",
        };

        var json = HelperProtocol.ToJson(msg);

        Assert.Equal(Sorted("v", "id", "ok", "code", "helperPid", "nonce", "protocol", "build"), Names(json));
        var back = HelperProtocol.FromJson<HelloResponse>(json);
        Assert.Equal(999, back.HelperPid);
        Assert.Equal("00ff", back.Nonce);
        Assert.Equal(1, back.Protocol);
        Assert.Equal("test", back.Build);
    }

    [Fact]
    public void Status_Response_RoundTripsWithExactFieldNames()
    {
        var msg = new StatusResponse { Id = 2, Ok = true, Code = HelperCodes.Ok, Session = "running", Etw = "needs-admin" };

        var json = HelperProtocol.ToJson(msg);

        Assert.Equal(Sorted("v", "id", "ok", "code", "session", "etw"), Names(json));
        var back = HelperProtocol.FromJson<StatusResponse>(json);
        Assert.Equal("running", back.Session);
        Assert.Equal("needs-admin", back.Etw);
    }

    [Fact]
    public void Fps_Response_RoundTripsWithExactFieldNames_AndNullFps()
    {
        var msg = new FpsResponse { Id = 5, Ok = true, Code = HelperCodes.Ok, Pid = 4242, Fps = null, State = "ok", Seq = 9 };

        var json = HelperProtocol.ToJson(msg);

        Assert.Equal(Sorted("v", "id", "ok", "code", "pid", "fps", "state", "seq"), Names(json));
        Assert.Contains("\"fps\":null", json);
        var back = HelperProtocol.FromJson<FpsResponse>(json);
        Assert.Null(back.Fps);
        Assert.Equal(9, back.Seq);
    }

    [Fact]
    public void Fps_Response_RoundTripsNumericFps()
    {
        var msg = new FpsResponse { Id = 5, Ok = true, Code = HelperCodes.Ok, Pid = 4242, Fps = 59.5, State = "ok", Seq = 10 };

        var back = HelperProtocol.FromJson<FpsResponse>(HelperProtocol.ToJson(msg));

        Assert.Equal(59.5, back.Fps);
    }

    [Fact]
    public void Base_Response_RoundTripsWithExactFieldNames()
    {
        var msg = new HelperResponse { Id = 3, Ok = false, Code = HelperCodes.NotGreeted };

        var json = HelperProtocol.ToJson(msg);

        Assert.Equal(Sorted("v", "id", "ok", "code"), Names(json));
        var back = HelperProtocol.FromJson<HelperResponse>(json);
        Assert.False(back.Ok);
        Assert.Equal(HelperCodes.NotGreeted, back.Code);
    }

    [Fact]
    public void BadVersion_Response_RoundTripsWithExactFieldNames()
    {
        var msg = new BadVersionResponse { Ok = false, Code = HelperCodes.BadVersion, Supported = new[] { 1 } };

        var json = HelperProtocol.ToJson(msg);

        Assert.Equal(Sorted("ok", "code", "supported"), Names(json));
        Assert.Contains("\"supported\":[1]", json);
        var back = HelperProtocol.FromJson<BadVersionResponse>(json);
        Assert.Equal(new[] { 1 }, back.Supported);
    }
}
