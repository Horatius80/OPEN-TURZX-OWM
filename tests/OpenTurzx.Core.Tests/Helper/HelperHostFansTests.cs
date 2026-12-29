// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Helper;
using Xunit;

// Bounded waits on in-memory fakes only (see Receive and RunWithTimeout); no real pipe, ETW or UAC.
#pragma warning disable xUnit1031

namespace OpenTurzx.Core.Tests.Helper;

// S26 app audit B1: HelperHost must pass an IFanReader through to HelperServer so `fans` is served.
// RED test: the IFanReader seam on HelperHost does not exist yet, so the first test fails on the seam assertion.
// The reflection lookup keeps this file compiling against today's HelperHost. Fakes only; headless.
public sealed class HelperHostFansTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const int HelperPid = 7777;
    private const string CpuFanId = "/lpc/it8689e/0/fan/0";
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    private static readonly string[] ValidArgs =
    {
        "--pipe-nonce", Nonce,
        "--parent-pid", "4242",
        "--user-sid", UserSid,
    };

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

    private sealed class PairPipeFactory : IHelperPipeFactory
    {
        private readonly (DuplexEnd Client, DuplexEnd Server) _pair;

        public PairPipeFactory((DuplexEnd Client, DuplexEnd Server) pair) => _pair = pair;

        public Task<Stream> AcceptAsync(string pipeName, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(_pair.Server);
    }

    // Parent stays alive until the test releases it, so RunAsync only returns after the scripted exchange.
    private sealed class HeldParent : IParentProcessMonitor
    {
        private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WaitForExitAsync(int pid, CancellationToken cancellationToken) => _exit.Task;

        public void Exit() => _exit.TrySetResult();
    }

    private sealed class Rig
    {
        public Rig()
        {
            Pair = DuplexPair.Create();
            Parent = new HeldParent();
        }

        public (DuplexEnd Client, DuplexEnd Server) Pair { get; }
        public HeldParent Parent { get; }

        // Builds HelperHost through its public constructors, mapping each parameter by type to a fake.
        public HelperHost CreateWithReader(IFanReader reader)
        {
            var ctor = typeof(HelperHost).GetConstructors()
                .FirstOrDefault(c => c.GetParameters().Any(p => p.ParameterType == typeof(IFanReader)));
            if (ctor is null)
            {
                Assert.Fail("seam missing: HelperHost(IFanReader)");
            }

            var args = ctor!.GetParameters().Select(p => ArgFor(p, reader)).ToArray();
            return (HelperHost)ctor.Invoke(args);
        }

        public HelperHost CreateWithoutReader()
        {
            return new HelperHost(
                new PairPipeFactory(Pair),
                Parent,
                new FakeEtwSessionFactory(),
                new FakeTraceRegistry(),
                new FakeFpsPipeline(),
                new FakeClock(),
                HelperPid,
                "test",
                null);
        }

        private object? ArgFor(ParameterInfo p, IFanReader reader)
        {
            var t = p.ParameterType;
            if (t == typeof(IHelperPipeFactory)) return new PairPipeFactory(Pair);
            if (t == typeof(IParentProcessMonitor)) return Parent;
            if (t == typeof(IHelperEtwSessionFactory)) return new FakeEtwSessionFactory();
            if (t == typeof(ITraceSessionRegistry)) return new FakeTraceRegistry();
            if (t == typeof(IHelperFpsPipeline)) return new FakeFpsPipeline();
            if (t == typeof(IFpsClock)) return new FakeClock();
            if (t == typeof(IFanReader)) return reader;
            if (t == typeof(int)) return HelperPid;
            if (t == typeof(string)) return "test";
            return null;
        }
    }

    private static void Send<T>(Stream stream, T message) =>
        FrameCodec.WriteFrame(stream, Encoding.UTF8.GetBytes(HelperProtocol.ToJson(message)));

    private static JsonElement Receive(Stream stream, TimeSpan limit)
    {
        var read = Task.Run(() => FrameCodec.ReadFrame(stream));
        Assert.True(read.Wait(limit), $"No reply within {limit.TotalSeconds} s.");
        using var doc = JsonDocument.Parse(read.Result);
        return doc.RootElement.Clone();
    }

    private static void Hello((DuplexEnd Client, DuplexEnd Server) pair)
    {
        Send(pair.Client, new HelloRequest { Id = 1, Nonce = Nonce });
        var reply = Receive(pair.Client, Bound);
        Assert.Equal(HelperCodes.Ok, reply.GetProperty("code").GetString());
    }

    // Fails the test (instead of hanging) when the host does not return within the bound.
    private static async Task<int> RunWithTimeout(Task<int> run)
    {
        var completed = await Task.WhenAny(run, Task.Delay(Bound));
        Assert.Same(run, completed);
        return await run;
    }

    [Fact]
    public async Task S26_HelperHost_Fans_ServesFakeReaderReading()
    {
        var reader = new ScriptedFanReader
        {
            Next = () => new FanResponse
            {
                Ok = true,
                Code = HelperCodes.Ok,
                Driver = "ok",
                Fans = [new HelperFan { Id = CpuFanId, Name = "CPU Fan", Rpm = 1503 }],
            },
        };
        var rig = new Rig();
        var host = rig.CreateWithReader(reader);
        var run = host.RunAsync(ValidArgs, CancellationToken.None);
        Hello(rig.Pair);

        // The server refreshes its cache on a worker, so `fans` is re-asked (each call bounded) until ready.
        JsonElement reply = default;
        string driver = "<absent>";
        for (var id = 2; id < 12 && driver != "ok"; id++)
        {
            Send(rig.Pair.Client, new FanRequest { Id = id });
            reply = Receive(rig.Pair.Client, Bound);
            driver = reply.TryGetProperty("driver", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString() ?? "" : "<absent>";
        }

        rig.Parent.Exit();
        await RunWithTimeout(run);

        Assert.True(reader.Calls > 0, "IFanReader.Read was never called by HelperHost's server.");
        Assert.Equal("ok", driver);
        Assert.Equal(HelperCodes.Ok, reply.GetProperty("code").GetString());
        var fans = reply.GetProperty("fans");
        Assert.Equal(1, fans.GetArrayLength());
        Assert.Equal(CpuFanId, fans[0].GetProperty("id").GetString());
        Assert.Equal("CPU Fan", fans[0].GetProperty("name").GetString());
        Assert.Equal(1503, fans[0].GetProperty("rpm").GetInt32());
    }

    [Fact]
    public async Task HelperHost_Fans_WithoutReader_StillAnswersBadRequest()
    {
        var rig = new Rig();
        var host = rig.CreateWithoutReader();
        var run = host.RunAsync(ValidArgs, CancellationToken.None);
        Hello(rig.Pair);

        Send(rig.Pair.Client, new FanRequest { Id = 2 });
        var reply = Receive(rig.Pair.Client, Bound);

        rig.Parent.Exit();
        await RunWithTimeout(run);

        Assert.Equal(HelperCodes.BadRequest, reply.GetProperty("code").GetString());
    }
}
