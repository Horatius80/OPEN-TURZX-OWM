// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Helper;
using Xunit;

// Blocking waits here are bounded timeouts on in-memory fakes (no real I/O); see Receive and FansUntil.
#pragma warning disable xUnit1031

namespace OpenTurzx.Core.Tests.Helper;

// S26 Plan step 1 + Nemesis RETHINK item 3 (cached fans reading, worker thread, pipe never blocks);
// S08 sec 2.2.1 HLP4 (additive `fans` request, exact wire field names). RED tests. Fakes only; headless.
public sealed class HelperFansTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const int HelperPid = 7777;
    private const string CpuFanId = "/lpc/it8689e/0/fan/0";
    private const string CaseFanId = "/lpc/it8689e/0/fan/1";

    private static readonly HelperServerOptions Options = new(Nonce, 4242, UserSid, HelperPid, "test");

    private sealed class ScriptedFanReader : IFanReader
    {
        public Func<FanResponse> Next { get; set; } = () => throw new InvalidOperationException("Read not scripted.");

        public int Calls;

        public FanResponse Read()
        {
            Interlocked.Increment(ref Calls);
            return Next();
        }
    }

    private sealed class Rig
    {
        public readonly FakeClock Clock = new();
        public readonly DuplexEnd Client;
        public readonly HelperServer Server;
        public readonly Task Run;

        public Rig(IFanReader fans)
        {
            var pair = DuplexPair.Create();
            Client = pair.Client;
            Server = new HelperServer(Options, new FakeEtwSessionFactory(), new FakeTraceRegistry(), new FakeFpsPipeline(), Clock, fans);
            Run = Server.RunAsync(pair.Server, CancellationToken.None);
        }
    }

    private static HelperFan Fan(string id, string name, int? rpm) => new() { Id = id, Name = name, Rpm = rpm };

    private static FanResponse Reading(string driver, params HelperFan[] fans) =>
        new() { Ok = true, Code = HelperCodes.Ok, Driver = driver, Fans = [.. fans] };

    private static string[] Names(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }

    private static string[] Sorted(params string[] names) =>
        names.OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static void Send<T>(Stream stream, T message) =>
        FrameCodec.WriteFrame(stream, Encoding.UTF8.GetBytes(HelperProtocol.ToJson(message)));

    private static JsonElement Receive(Stream stream, TimeSpan limit)
    {
        var read = Task.Run(() => FrameCodec.ReadFrame(stream));
        Assert.True(read.Wait(limit), $"No reply within {limit.TotalSeconds} s.");
        using var doc = JsonDocument.Parse(read.Result);
        return doc.RootElement.Clone();
    }

    private static void Hello(Rig rig)
    {
        Send(rig.Client, new HelloRequest { Id = 1, Nonce = Nonce });
        var reply = Receive(rig.Client, TimeSpan.FromSeconds(5));
        Assert.Equal(HelperCodes.Ok, reply.GetProperty("code").GetString());
    }

    private static (JsonElement Reply, TimeSpan Elapsed) Fans(Rig rig, int id)
    {
        var clock = Stopwatch.StartNew();
        Send(rig.Client, new FanRequest { Id = id });
        var reply = Receive(rig.Client, TimeSpan.FromSeconds(2));
        clock.Stop();
        return (reply, clock.Elapsed);
    }

    private static string DriverOf(JsonElement reply) =>
        reply.TryGetProperty("driver", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "<absent>";

    private static bool WaitUntil(Func<bool> condition, TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) return false;
            Task.Delay(20).Wait();
        }

        return true;
    }

    // The worker refreshes the cache asynchronously, so `fans` is polled (each call still bounded at 2 s) until ready.
    private static JsonElement FansUntil(Rig rig, Func<JsonElement, bool> ready)
    {
        var id = 10;
        JsonElement reply = default;
        var ok = WaitUntil(() =>
        {
            reply = Fans(rig, id++).Reply;
            return ready(reply);
        }, TimeSpan.FromSeconds(2));
        Assert.True(ok, "Cached fans reading never reached the expected state within 2 s.");
        return reply;
    }

    [Fact]
    public void S26_FansRequest_RoundTripsWithExactFieldNames()
    {
        var json = HelperProtocol.ToJson(new FanRequest { Id = 3 });

        Assert.Equal(Sorted("v", "id", "type"), Names(json));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("fans", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("id").GetInt32());
        var back = HelperProtocol.FromJson<FanRequest>(json);
        Assert.Equal(3, back.Id);
        Assert.Equal("fans", back.Type);
    }

    [Fact]
    public void S26_FansResponse_DeserializesWireShape_WithNullRpm()
    {
        const string json = "{\"v\":1,\"id\":7,\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\",\"fans\":["
            + "{\"id\":\"/lpc/it8689e/0/fan/0\",\"name\":\"CPU Fan\",\"rpm\":1503},"
            + "{\"id\":\"/lpc/it8689e/0/fan/1\",\"name\":\"Case Fan #2\",\"rpm\":null}]}";

        var reply = HelperProtocol.FromJson<FanResponse>(json);

        Assert.True(reply.Ok);
        Assert.Equal("ok", reply.Driver);
        var fans = reply.Fans.ToArray();
        Assert.Equal(2, fans.Length);
        Assert.Equal(CpuFanId, fans[0].Id);
        Assert.Equal("CPU Fan", fans[0].Name);
        Assert.Equal<int?>(1503, fans[0].Rpm);
        Assert.Equal("Case Fan #2", fans[1].Name);
        Assert.Null(fans[1].Rpm);
    }

    [Fact]
    public void S26_FansResponse_SerializesWireShape_WithNullRpmAsJsonNull()
    {
        var built = new FanResponse
        {
            Id = 7,
            Ok = true,
            Code = HelperCodes.Ok,
            Driver = "ok",
            Fans = [Fan(CpuFanId, "CPU Fan", 1503), Fan(CaseFanId, "Case Fan #2", null)],
        };

        var json = HelperProtocol.ToJson(built);

        Assert.Equal(Sorted("v", "id", "ok", "code", "driver", "fans", "volts", "cpuTemp", "cpuPower", "sensors"), Names(json)); // "sensors" added by T972
        using var doc = JsonDocument.Parse(json);
        var volts = doc.RootElement.GetProperty("volts");
        Assert.Equal(JsonValueKind.Array, volts.ValueKind);
        Assert.Equal(0, volts.GetArrayLength());
        var fans = doc.RootElement.GetProperty("fans");
        Assert.Equal(2, fans.GetArrayLength());
        Assert.Equal(1503, fans[0].GetProperty("rpm").GetInt32());
        Assert.Equal(JsonValueKind.Null, fans[1].GetProperty("rpm").ValueKind);
        var back = HelperProtocol.FromJson<FanResponse>(json);
        Assert.Equal("ok", back.Driver);
        Assert.Null(back.Fans.ToArray()[1].Rpm);
    }

    [Fact]
    public void S26_Fans_ReturnsCachedLastReading_FromFanReader()
    {
        var reader = new ScriptedFanReader { Next = () => Reading("ok", Fan(CpuFanId, "CPU Fan", 1503)) };
        var rig = new Rig(reader);
        Hello(rig);

        var reply = FansUntil(rig, r => DriverOf(r) == "ok");

        Assert.True(reader.Calls > 0, "IFanReader.Read was never called by the server.");
        Assert.Equal(HelperCodes.Ok, reply.GetProperty("code").GetString());
        var fans = reply.GetProperty("fans");
        Assert.Equal(1, fans.GetArrayLength());
        Assert.Equal(CpuFanId, fans[0].GetProperty("id").GetString());
        Assert.Equal("CPU Fan", fans[0].GetProperty("name").GetString());
        Assert.Equal(1503, fans[0].GetProperty("rpm").GetInt32());
    }

    // T281 RED: the server cache must copy FanResponse.CpuTemp/CpuPower (CachedFans drops them today).
    [Fact]
    public void T281_Fans_ReturnsCachedCpuTempAndPower()
    {
        var reader = new ScriptedFanReader { Next = () => { var r = Reading("ok", Fan(CpuFanId, "CPU Fan", 1503)); r.CpuTemp = 55.25; r.CpuPower = 54.2; return r; } };
        var rig = new Rig(reader);
        Hello(rig);

        var reply = FansUntil(rig, r => DriverOf(r) == "ok");

        Assert.Equal(55.25, reply.GetProperty("cpuTemp").GetDouble());
        Assert.Equal(54.2, reply.GetProperty("cpuPower").GetDouble());
    }

    // T30c RED: the server cache must copy FanResponse.Volts (HelperServer.cs CachedFans drops it today).
    [Fact]
    public void T30c_Fans_ReaderVolts_AreCachedAndServedInFansReply()
    {
        const string volt12Id = "/lpc/it8689e/0/voltage/0";
        var reader = new ScriptedFanReader
        {
            Next = () => new FanResponse
            {
                Ok = true,
                Code = HelperCodes.Ok,
                Driver = "ok",
                Fans = [Fan(CpuFanId, "CPU Fan", 1503)],
                Volts = [new HelperVolt { Id = volt12Id, Name = "+12V", Volts = 12.25 }],
            },
        };
        var rig = new Rig(reader);
        Hello(rig);

        var reply = FansUntil(rig, r => DriverOf(r) == "ok");

        Assert.True(reader.Calls > 0, "IFanReader.Read was never called by the server.");
        Assert.True(reply.TryGetProperty("volts", out var volts), "Fans reply has no \"volts\" (T30c: HelperServer cache drops Volts).");
        Assert.Equal(JsonValueKind.Array, volts.ValueKind);
        Assert.Equal(1, volts.GetArrayLength());
        Assert.Equal(volt12Id, volts[0].GetProperty("id").GetString());
        Assert.Equal("+12V", volts[0].GetProperty("name").GetString());
        Assert.Equal(12.25, volts[0].GetProperty("v").GetDouble(), 3);
    }

    // T30c guard: a reader without volts yields an empty "volts" array (or none), never a fault; fans still served.
    [Fact]
    public void T30c_Fans_ReaderWithoutVolts_ServesFansAndNoVolts()
    {
        var reader = new ScriptedFanReader { Next = () => Reading("ok", Fan(CpuFanId, "CPU Fan", 1503)) };
        var rig = new Rig(reader);
        Hello(rig);

        var reply = FansUntil(rig, r => DriverOf(r) == "ok");

        Assert.Equal(1, reply.GetProperty("fans").GetArrayLength());
        if (reply.TryGetProperty("volts", out var volts))
        {
            Assert.Equal(JsonValueKind.Array, volts.ValueKind);
            Assert.Equal(0, volts.GetArrayLength());
        }
    }

    // T30c guard: reader fault before any reading -> driver "error" and empty volts array (no null list).
    [Fact]
    public void T30c_Fans_ReaderThrows_ServesNoVolts()
    {
        var reader = new ScriptedFanReader { Next = () => throw new InvalidOperationException("boom") };
        var rig = new Rig(reader);
        Hello(rig);

        var reply = FansUntil(rig, r => DriverOf(r) == "error");

        Assert.True(reader.Calls > 0, "IFanReader.Read was never called by the server.");
        Assert.Equal("error", DriverOf(reply));
        if (reply.TryGetProperty("volts", out var volts))
        {
            Assert.Equal(JsonValueKind.Array, volts.ValueKind);
            Assert.Equal(0, volts.GetArrayLength());
        }
    }

    [Fact]
    public void T976_Fans_ReaderSensors_AreCachedAndServedInFansReply()
    {
        var reader = new ScriptedFanReader
        {
            Next = () => new FanResponse
            {
                Ok = true,
                Code = HelperCodes.Ok,
                Driver = "ok",
                Sensors = [new HelperSensor { Id = "/amdcpu/0/power/0", Name = "Package", Unit = "W", Value = 54.5 }],
            },
        };
        var rig = new Rig(reader);
        Hello(rig);

        var reply = FansUntil(rig, r => DriverOf(r) == "ok");

        Assert.True(reply.TryGetProperty("sensors", out var sensors), "Fans reply has no \"sensors\".");
        Assert.Equal(1, sensors.GetArrayLength());
        Assert.Equal("/amdcpu/0/power/0", sensors[0].GetProperty("id").GetString());
        Assert.Equal("Package", sensors[0].GetProperty("name").GetString());
        Assert.Equal("W", sensors[0].GetProperty("unit").GetString());
        Assert.Equal(54.5, sensors[0].GetProperty("v").GetDouble(), 3);
    }

    [Fact]
    public void T976_Fans_ReaderWithoutSensorsOrThrowing_ServesNoSensors()
    {
        foreach (var (driver, next) in new (string, Func<FanResponse>)[]
                 {
                     ("ok", () => Reading("ok", Fan(CpuFanId, "CPU Fan", 1503))),
                     ("error", () => throw new InvalidOperationException("boom")),
                 })
        {
            var rig = new Rig(new ScriptedFanReader { Next = next });
            Hello(rig);

            var reply = FansUntil(rig, r => DriverOf(r) == driver);

            if (reply.TryGetProperty("sensors", out var sensors))
            {
                Assert.Equal(JsonValueKind.Array, sensors.ValueKind);
                Assert.Equal(0, sensors.GetArrayLength());
            }
        }
    }

    [Fact]
    public void S26_Fans_DriverMissing_PassesThroughWithoutFans()
    {
        var rig = new Rig(new ScriptedFanReader { Next = () => Reading("missing") });
        Hello(rig);

        var reply = FansUntil(rig, r => DriverOf(r) == "missing");

        Assert.Equal("missing", DriverOf(reply));
        Assert.Equal(0, reply.GetProperty("fans").GetArrayLength());
    }

    [Fact]
    public void S26_Fans_ReaderThrows_ReturnsDriverError_AndPipeKeepsAnswering()
    {
        var rig = new Rig(new ScriptedFanReader { Next = () => throw new InvalidOperationException("LHM failed") });
        Hello(rig);

        var reply = FansUntil(rig, r => DriverOf(r) == "error");

        Assert.Equal("error", DriverOf(reply));
        Send(rig.Client, new StatusRequest { Id = 99 });
        var status = Receive(rig.Client, TimeSpan.FromSeconds(2));
        Assert.Equal(99, status.GetProperty("id").GetInt32());
        Assert.Equal(HelperCodes.Ok, status.GetProperty("code").GetString());
    }

    [Fact]
    public void S26_Fans_SlowReader_AnswersWithinTwoSeconds_FromCachedValue()
    {
        var reader = new ScriptedFanReader();
        var calls = 0;
        reader.Next = () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                return Reading("ok", Fan(CpuFanId, "CPU Fan", 1503));
            }

            // Simulates a blocking LHM Update on the worker thread; the pipe must not wait for it.
            Thread.Sleep(TimeSpan.FromSeconds(5));
            return Reading("ok", Fan(CpuFanId, "CPU Fan", 999));
        };
        var rig = new Rig(reader);
        Hello(rig);
        var cached = FansUntil(rig, r => DriverOf(r) == "ok");
        Assert.Equal(1503, cached.GetProperty("fans")[0].GetProperty("rpm").GetInt32());

        var (reply, elapsed) = Fans(rig, 50);

        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"fans took {elapsed.TotalMilliseconds} ms while the reader was blocked.");
        Assert.Equal(HelperCodes.Ok, reply.GetProperty("code").GetString());
        Assert.Equal(1503, reply.GetProperty("fans")[0].GetProperty("rpm").GetInt32());
        Assert.True(WaitUntil(() => Volatile.Read(ref calls) >= 2, TimeSpan.FromSeconds(2)),
            "Reader was never refreshed, so the blocking path was not exercised.");
    }
}
