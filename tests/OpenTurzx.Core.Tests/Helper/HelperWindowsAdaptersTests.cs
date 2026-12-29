// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Helper.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP-I3c RED tests: real named-pipe server factory (HLP5, HLP9 test coverage) and ProcessParentMonitor
// (HLP9). Windows-only, unelevated, no UAC, no ETW (fake ETW session via HelperServerFakes). Every pipe name carries a
// unique nonce and a test-instance suffix (HLP5, PM5). Every wait is bounded to <= 5 s.
public sealed class HelperWindowsAdaptersTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    private static string CurrentUserSid() => WindowsIdentity.GetCurrent().User!.Value;

    // HLP5 name + PM5-style test instance suffix; nonce is 16 random bytes, hex, unique per call.
    private static string NewPipeName()
    {
        var nonce = System.Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var suffix = "-test-" + Guid.NewGuid().ToString("N");
        return HelperArgs.PipeName(CurrentUserSid(), nonce) + suffix;
    }

    private static CancellationTokenSource NewBound() => new(Bound);

    // Probes the pipe namespace for an existing instance of name (poll target; no sleep-based waits).
    private static bool PipeExists(string name) =>
        Directory.EnumerateFileSystemEntries(@"\\.\pipe\").Any(p => p.EndsWith(name, StringComparison.Ordinal));

    // Connects a real client to a pipe the factory is accepting on; returns the accepted server stream.
    private static async Task<(NamedPipeClientStream Client, Stream Server)> ConnectAsync(
        NamedPipeHelperPipeFactory factory, string name, Task<Stream> acceptTask, CancellationTokenSource cts)
    {
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync((int)Bound.TotalMilliseconds, cts.Token);
        var server = await acceptTask.WaitAsync(Bound);
        return (client, server);
    }

    private static void WriteJson(Stream stream, string json) =>
        FrameCodec.WriteFrame(stream, Encoding.UTF8.GetBytes(json));

    private static string ReadJson(Stream stream)
    {
        var frame = Task.Run(() => FrameCodec.ReadFrame(stream)).WaitAsync(Bound).GetAwaiter().GetResult();
        return Encoding.UTF8.GetString(frame);
    }

    private static Process StartChild()
    {
        var psi = new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true };
        var child = Process.Start(psi);
        Assert.NotNull(child);
        return child!;
    }

    [Fact]
    public async Task NamedPipeFactory_RoundTrip_HelloAndStatus_ThroughHelperServer()
    {
        using var cts = NewBound();
        var factory = new NamedPipeHelperPipeFactory();
        var name = NewPipeName();
        const string nonce = "00112233445566778899aabbccddeeff";
        var options = new HelperServerOptions(nonce, Environment.ProcessId, CurrentUserSid(), 7777, "test");
        var sessions = new FakeEtwSessionFactory();

        var acceptTask = factory.AcceptAsync(name, cts.Token);
        var (client, server) = await ConnectAsync(factory, name, acceptTask, cts);
        using (client)
        using (server)
        {
            var helper = new HelperServer(options, sessions, new FakeTraceRegistry(), new FakeFpsPipeline(), new FakeClock());
            var run = helper.RunAsync(server, cts.Token);

            WriteJson(client, HelperProtocol.ToJson(new HelloRequest { Id = 1, Nonce = nonce }));
            var hello = HelperProtocol.FromJson<HelloResponse>(ReadJson(client));
            Assert.True(hello.Ok);
            Assert.Equal(HelperCodes.Ok, hello.Code);
            Assert.Equal(nonce, hello.Nonce);
            Assert.Equal(7777, hello.HelperPid);
            Assert.Equal(1, hello.Id);

            WriteJson(client, HelperProtocol.ToJson(new StatusRequest { Id = 2 }));
            var status = HelperProtocol.FromJson<StatusResponse>(ReadJson(client));
            Assert.True(status.Ok);
            Assert.Equal(2, status.Id);
            Assert.Equal("none", status.Session);
            Assert.Empty(sessions.Names);

            client.Dispose();
            await run.WaitAsync(Bound);
        }
    }

    [Fact]
    public async Task NamedPipeFactory_Acl_ReadBack_IsUserSidAndAdministratorsOnly()
    {
        using var cts = NewBound();
        var factory = new NamedPipeHelperPipeFactory();
        var name = NewPipeName();

        var acceptTask = factory.AcceptAsync(name, cts.Token);
        var (client, server) = await ConnectAsync(factory, name, acceptTask, cts);
        using (client)
        using (server)
        {
            var pipe = Assert.IsType<NamedPipeServerStream>(server);
            var security = pipe.GetAccessControl();
            var identities = security
                .GetAccessRules(true, false, typeof(SecurityIdentifier))
                .Cast<PipeAccessRule>()
                .Select(r => ((SecurityIdentifier)r.IdentityReference).Value)
                .ToList();

            Assert.Contains(CurrentUserSid(), identities);
            Assert.Contains("S-1-5-32-544", identities); // BUILTIN\Administrators
            Assert.DoesNotContain("S-1-1-0", identities); // Everyone
            Assert.DoesNotContain("S-1-5-7", identities); // anonymous logon
            Assert.DoesNotContain("S-1-5-11", identities); // authenticated users
        }
    }

    [Fact]
    public async Task NamedPipeFactory_SecondServerWithSameName_Fails()
    {
        using var cts = NewBound();
        var factory = new NamedPipeHelperPipeFactory();
        var name = NewPipeName();

        // First server accepts (single instance) and holds the name until the client connects or cts is cancelled.
        var first = factory.AcceptAsync(name, cts.Token);
        var deadline = DateTime.UtcNow + Bound;
        while (!PipeExists(name) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
        Assert.True(PipeExists(name));

        await Assert.ThrowsAnyAsync<IOException>(() => factory.AcceptAsync(name, cts.Token));
        Assert.False(first.IsCompleted);
    }

    [Fact]
    public async Task ProcessParentMonitor_CompletesAfterChildProcessExits()
    {
        using var cts = NewBound();
        using var child = StartChild();
        var monitor = new ProcessParentMonitor();

        var wait = monitor.WaitForExitAsync(child.Id, cts.Token);
        await wait.WaitAsync(Bound);

        Assert.True(wait.IsCompletedSuccessfully);
        Assert.True(child.HasExited);
    }

    [Fact]
    public async Task ProcessParentMonitor_CompletesAtOnce_ForNonexistentPid()
    {
        using var cts = NewBound();
        int gonePid;
        using (var exited = StartChild())
        {
            Assert.True(exited.WaitForExit((int)Bound.TotalMilliseconds));
            gonePid = exited.Id;
        }
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(gonePid));

        var monitor = new ProcessParentMonitor();
        var wait = monitor.WaitForExitAsync(gonePid, cts.Token);
        await wait.WaitAsync(Bound);

        Assert.True(wait.IsCompletedSuccessfully);
    }

    // HLP6: the connected client pid must equal --parent-pid. Here the real client is this test process,
    // so an expected pid of ProcessId + 1 must be rejected.
    [Fact]
    public async Task NamedPipeFactory_ClientPidMismatch_RejectsConnection()
    {
        using var cts = NewBound();
        var factory = new NamedPipeHelperPipeFactory(expectedClientPid: Environment.ProcessId + 1);
        var name = NewPipeName();

        var acceptTask = factory.AcceptAsync(name, cts.Token);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync((int)Bound.TotalMilliseconds, cts.Token);

        var done = await Task.WhenAny(acceptTask, Task.Delay(Bound));
        if (acceptTask.IsCompletedSuccessfully)
        {
            (await acceptTask).Dispose();
        }

        Assert.Same(acceptTask, done);
        Assert.True(acceptTask.IsFaulted, "accept must reject a client whose pid differs from --parent-pid");
    }

    // HLP6 guard: the matching pid is accepted and the server stream stays connected.
    [Fact]
    public async Task NamedPipeFactory_ClientPidMatches_AcceptsConnection()
    {
        using var cts = NewBound();
        var factory = new NamedPipeHelperPipeFactory(expectedClientPid: Environment.ProcessId);
        var name = NewPipeName();

        var acceptTask = factory.AcceptAsync(name, cts.Token);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync((int)Bound.TotalMilliseconds, cts.Token);
        using var server = await acceptTask.WaitAsync(Bound);

        Assert.True(acceptTask.IsCompletedSuccessfully);
        Assert.True(Assert.IsType<NamedPipeServerStream>(server).IsConnected);
    }
}
