// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Helper;
using Xunit;

// Blocking waits here are bounded timeouts on in-memory fakes (no real I/O); see Receive and T9.
#pragma warning disable xUnit1031

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP-I2 RED tests: HLP-T4..T9 (HLP12, A22 lifecycle) and HLP-T14 (pipe SDDL). Fakes only; headless.
public sealed class HelperServerTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string AdministratorsSid = "S-1-5-32-544";
    private const int HelperPid = 7777;

    private static readonly HelperServerOptions Options = new(Nonce, 4242, UserSid, HelperPid, "test");

    private sealed class Rig
    {
        public readonly FakeClock Clock = new();
        public readonly FakeEtwSessionFactory Sessions = new();
        public readonly FakeTraceRegistry Registry = new();
        public readonly FakeFpsPipeline Pipeline = new();
        public readonly DuplexEnd Client;
        public readonly HelperServer Server;
        public readonly Task Run;
        public bool Exited;

        public Rig()
        {
            var pair = DuplexPair.Create();
            Client = pair.Client;
            Server = new HelperServer(Options, Sessions, Registry, Pipeline, Clock);
            Server.Exited += () => Exited = true;
            Run = Server.RunAsync(pair.Server, CancellationToken.None);
        }
    }

    private sealed class ThrowingReadStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("secret detail");

        public override int Read(Span<byte> buffer) => throw new IOException("secret detail");

        public override int ReadByte() => throw new IOException("secret detail");
    }

    [Fact]
    public async Task PipeReadFailure_IsTraced_WithExceptionTypeOnly()
    {
        var server = new HelperServer(new HelperServerOptions("nonce", 1, "S-1-5-21-1", 2, "test"),
            new FakeEtwSessionFactory(), new FakeTraceRegistry(), new FakeFpsPipeline(), new FakeClock());
        using var trace = new TraceCapture();
        using var pipe = new ThrowingReadStream();

        await server.RunAsync(pipe, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("helper pipe read failed: IOException", trace.Text);
        Assert.DoesNotContain("secret detail", trace.Text);
    }

    private static void Send<T>(Stream stream, T message) =>
        FrameCodec.WriteFrame(stream, Encoding.UTF8.GetBytes(HelperProtocol.ToJson(message)));

    private static JsonElement Receive(Stream stream)
    {
        var read = Task.Run(() => FrameCodec.ReadFrame(stream));
        Assert.True(read.Wait(TimeSpan.FromSeconds(5)), "No reply within 5 s.");
        using var doc = JsonDocument.Parse(read.Result);
        return doc.RootElement.Clone();
    }

    private static JsonElement Call<T>(Rig rig, T request, string expectedCode)
    {
        Send(rig.Client, request);
        var reply = Receive(rig.Client);
        Assert.Equal(expectedCode, reply.GetProperty("code").GetString());
        Assert.Equal(expectedCode == HelperCodes.Ok, reply.GetProperty("ok").GetBoolean());
        return reply;
    }

    private static void Hello(Rig rig)
    {
        var reply = Call(rig, new HelloRequest { Id = 1, Nonce = Nonce }, HelperCodes.Ok);
        Assert.Equal(Nonce, reply.GetProperty("nonce").GetString());
        Assert.Equal(HelperPid, reply.GetProperty("helperPid").GetInt32());
    }

    [Fact]
    public void HLP_T4_RequestBeforeHello_ReturnsNotGreeted_AndQueriesNothing()
    {
        var rig = new Rig();

        var reply = Call(rig, new FpsRequest { Id = 5, Pid = 42 }, HelperCodes.NotGreeted);

        Assert.Equal(5, reply.GetProperty("id").GetInt32());
        Assert.Empty(rig.Pipeline.Queried);
    }

    [Fact]
    public void HLP_T5_WrongNonce_ReturnsBadNonce_AndClosesPipe()
    {
        var rig = new Rig();
        Send(rig.Client, new HelloRequest { Id = 1, Nonce = "ffffffffffffffffffffffffffffffff" });

        var reply = Receive(rig.Client);

        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Equal(HelperCodes.BadNonce, reply.GetProperty("code").GetString());
        Assert.Equal(-1, rig.Client.ReadByte());
        Assert.Empty(rig.Sessions.Sessions);
    }

    [Fact]
    public void HLP_T6_Fps_ReturnsPipelineValue_ForTargetPid()
    {
        var rig = new Rig();
        rig.Pipeline.Values[42] = 59.5;
        Hello(rig);

        var reply = Call(rig, new FpsRequest { Id = 2, Pid = 42 }, HelperCodes.Ok);

        Assert.Equal(42, reply.GetProperty("pid").GetInt32());
        Assert.Equal(59.5, reply.GetProperty("fps").GetDouble());
        Assert.Equal("ok", reply.GetProperty("state").GetString());
        Assert.Equal(new[] { 42 }, rig.Pipeline.Queried);
    }

    [Fact]
    public void HLP_T6_Fps_UnknownPid_ReturnsNoTarget()
    {
        var rig = new Rig();
        Hello(rig);

        Send(rig.Client, new FpsRequest { Id = 3, Pid = 999 });
        var reply = Receive(rig.Client);

        Assert.Equal("no-target", reply.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, reply.GetProperty("fps").ValueKind);
    }

    [Fact]
    public void HLP_T7_StartStop_AreIdempotent_AndSessionDisposed()
    {
        var rig = new Rig();
        Hello(rig);

        Call(rig, new StartRequest { Id = 2, Mode = "fps" }, HelperCodes.Ok);
        Call(rig, new StartRequest { Id = 3, Mode = "fps" }, HelperCodes.Ok);
        Assert.Single(rig.Sessions.Sessions);
        Assert.Equal(1, rig.Sessions.Sessions[0].Starts);

        Call(rig, new StopRequest { Id = 4 }, HelperCodes.Ok);
        Call(rig, new StopRequest { Id = 5 }, HelperCodes.Ok);
        Assert.Equal(1, rig.Sessions.Sessions[0].Stops);
        Assert.Equal(1, rig.Sessions.Sessions[0].Disposed);
    }

    [Fact]
    public void HLP_T8_Watchdog_10sWithoutRequest_ExitsAndStopsSession()
    {
        var rig = new Rig();
        rig.Clock.NowMs = 0;
        Hello(rig);
        Call(rig, new StartRequest { Id = 2, Mode = "fps" }, HelperCodes.Ok);

        rig.Clock.NowMs = 9_999;
        rig.Server.CheckWatchdog();
        Assert.False(rig.Server.HasExited, "Watchdog fired before 10 s.");

        rig.Clock.NowMs = 10_000;
        rig.Server.CheckWatchdog();

        Assert.True(rig.Server.HasExited);
        Assert.True(rig.Exited);
        Assert.Contains(HelperServer.SessionName, rig.Registry.Stopped);
        Assert.Equal(1, rig.Sessions.Sessions[0].Disposed);
    }

    [Fact]
    public void HLP_T9_PipeClose_ExitsAndStopsSession()
    {
        var rig = new Rig();
        Hello(rig);
        Call(rig, new StartRequest { Id = 2, Mode = "fps" }, HelperCodes.Ok);

        rig.Client.Dispose();

        Assert.True(rig.Run.Wait(TimeSpan.FromSeconds(5)), "Server loop did not end after pipe close.");
        Assert.True(rig.Server.HasExited);
        Assert.True(rig.Exited);
        Assert.Contains(HelperServer.SessionName, rig.Registry.Stopped);
        Assert.Equal(1, rig.Sessions.Sessions[0].Disposed);
    }

    [Fact]
    public void HLP_T14_PipeSddl_GrantsOnlyUserSidAndAdministrators_NoEveryone()
    {
        var sddl = PipeSecurityFactory.CreateSddl(UserSid);

        var descriptor = new RawSecurityDescriptor(sddl);
        Assert.NotNull(descriptor.DiscretionaryAcl);
        var dacl = descriptor.DiscretionaryAcl!;
        var aces = dacl.Cast<GenericAce>().OfType<QualifiedAce>().ToList();
        Assert.Equal(2, dacl.Count);
        Assert.Equal(dacl.Count, aces.Count);
        Assert.All(aces, ace => Assert.Equal(AceType.AccessAllowed, ace.AceType));

        var actual = aces.Select(a => a.SecurityIdentifier.Value).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        var expected = new[] { UserSid, AdministratorsSid }.OrderBy(s => s, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, actual);

        Assert.DoesNotContain("S-1-1-0", sddl);
        Assert.DoesNotContain(";WD)", sddl);
        Assert.DoesNotContain(";AN)", sddl);
        Assert.DoesNotContain(";AU)", sddl);
    }
}
