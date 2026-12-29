// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading.Tasks;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Helper.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP-I4c RED tests: real client adapters (NamedPipeHelperConnector, ShellExecuteElevatedLauncher,
// ElevatedProcessHandle). Unelevated, no UAC, never calls ShellExecuteEx. Pipe names carry a test-instance suffix
// (HLP5). Every wait is bounded to <= 5 s.
public sealed class HelperClientWindowsAdaptersTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string Nonce = "00112233445566778899aabbccddeeff";

    // HLP5 name + test instance suffix; nonce is 16 random bytes, hex, unique per call.
    private static string NewPipeName()
    {
        var nonce = System.Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        return HelperArgs.PipeName(WindowsIdentity.GetCurrent().User!.Value, nonce) + "-test-" + Guid.NewGuid().ToString("N");
    }

    private static Process StartCmd(string arguments)
    {
        var psi = new ProcessStartInfo("cmd.exe", arguments) { UseShellExecute = false, CreateNoWindow = true };
        var child = Process.Start(psi);
        Assert.NotNull(child);
        return child!;
    }

    // Test-side cleanup only (not product code): kills the cmd.exe wrapper and its ping child.
    private static void KillTree(Process child)
    {
        if (child.HasExited) return;
        using var killer = Process.Start(new ProcessStartInfo("taskkill", $"/T /F /PID {child.Id}")
        { UseShellExecute = false, CreateNoWindow = true });
        killer?.WaitForExit((int)Bound.TotalMilliseconds);
    }

    [Fact]
    public async Task NamedPipeConnector_ReachesFactoryServer_ReportsServerProcessId()
    {
        var factory = new NamedPipeHelperPipeFactory();
        var name = NewPipeName();
        using var cts = new System.Threading.CancellationTokenSource(Bound);

        var acceptTask = factory.AcceptAsync(name, cts.Token);
        var connection = new NamedPipeHelperConnector().Connect(name, Bound);

        Assert.NotNull(connection);
        using (connection!.Channel)
        using (var server = await acceptTask.WaitAsync(Bound))
        {
            Assert.Equal(Environment.ProcessId, connection.ServerProcessId);
        }
    }

    [Fact]
    public void NamedPipeConnector_NoServer_ReturnsNullWithinTimeout()
    {
        var sw = Stopwatch.StartNew();
        var connection = new NamedPipeHelperConnector().Connect(NewPipeName(), TimeSpan.FromMilliseconds(300));
        sw.Stop();

        Assert.Null(connection);
        Assert.True(sw.Elapsed < Bound, $"connect took {sw.Elapsed}");
    }

    [Fact]
    public void BuildShellExecuteInfo_SetsRunAsFileArgsMaskAndHidden()
    {
        var args = $"--pipe-nonce {Nonce} --parent-pid 4242 --user-sid {Sid}";
        var request = new ElevatedLaunchRequest(@"C:\Apps\TURZX\OpenTURZX.Helper.exe", args);

        var info = ShellExecuteElevatedLauncher.BuildShellExecuteInfo(request);

        Assert.Equal("runas", info.Verb);
        Assert.Equal(@"C:\Apps\TURZX\OpenTURZX.Helper.exe", info.FilePath);
        Assert.Equal(args, info.Parameters);
        Assert.Equal(0x00000040u, info.Mask);
        Assert.Equal(0, info.Show);
    }

    [Fact]
    public void BuildShellExecuteInfo_PassesHlp5ArgumentsVerbatim_WithQuotedSpacePath()
    {
        var args = $"--pipe-nonce {Nonce} --parent-pid 4242 --user-sid {Sid} \"C:\\Program Files\\x\"";
        var request = new ElevatedLaunchRequest(@"C:\My Apps\OpenTURZX.Helper.exe", args);

        var info = ShellExecuteElevatedLauncher.BuildShellExecuteInfo(request);

        Assert.Equal(@"C:\My Apps\OpenTURZX.Helper.exe", info.FilePath);
        Assert.Equal(args, info.Parameters);
        Assert.Contains("\"C:\\Program Files\\x\"", info.Parameters);
    }

    [Fact]
    public void MapFailure_Win32Cancelled1223_IsDeclined()
    {
        var failure = ShellExecuteElevatedLauncher.MapFailure(1223);

        Assert.Equal(ElevatedLaunchOutcome.Declined, failure.Outcome);
        Assert.Equal(1223, failure.Win32Error);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(740)]
    public void MapFailure_OtherCodes_AreErrorWithCode(int code)
    {
        var failure = ShellExecuteElevatedLauncher.MapFailure(code);

        Assert.Equal(ElevatedLaunchOutcome.Error, failure.Outcome);
        Assert.Equal(code, failure.Win32Error);
    }

    [Fact]
    public void ElevatedProcessHandle_CmdExitZero_WaitForExitReturnsTrue()
    {
        var child = StartCmd("/c exit 0");
        try
        {
            var handle = new ElevatedProcessHandle(child);

            Assert.Equal(child.Id, handle.ProcessId);
            Assert.True(handle.WaitForExit(Bound));
            Assert.True(child.HasExited);
        }
        finally
        {
            KillTree(child);
            child.Dispose();
        }
    }

    [Fact]
    public void ElevatedProcessHandle_RunningChild_WaitForExitShortTimeoutReturnsFalse()
    {
        var child = StartCmd("/c ping -n 30 127.0.0.1 >nul");
        try
        {
            var handle = new ElevatedProcessHandle(child);

            Assert.False(handle.WaitForExit(TimeSpan.FromMilliseconds(200)));
            Assert.False(child.HasExited);
        }
        finally
        {
            KillTree(child);
            child.Dispose();
        }
    }

    [Fact]
    public void ElevatedProcessHandle_Stop_WithTwoSecondGrace_KillsRunningChild()
    {
        var child = StartCmd("/c ping -n 30 127.0.0.1 >nul");
        try
        {
            var handle = new ElevatedProcessHandle(child);
            var sw = Stopwatch.StartNew();

            handle.Stop(TimeSpan.FromSeconds(2));
            sw.Stop();

            Assert.True(child.HasExited);
            Assert.True(sw.Elapsed < Bound, $"stop took {sw.Elapsed}");
        }
        finally
        {
            KillTree(child);
            child.Dispose();
        }
    }

    // S08 HLP5/L7 RED: after one Exchange timeout the channel is closed; the next Exchange fails fast (no desynced read).
    // The server answers request 1 only after the client timed out; a desynced channel would surface that stale frame.
    [Fact]
    public async Task PipeChannel_AfterExchangeTimeout_ChannelClosedAndNextExchangeFailsFast()
    {
        var factory = new NamedPipeHelperPipeFactory();
        var name = NewPipeName();
        using var serverCts = new System.Threading.CancellationTokenSource();
        Stream? server = null;
        IHelperChannel? channel = null;
        try
        {
            var acceptTask = factory.AcceptAsync(name, serverCts.Token);
            var connection = new NamedPipeHelperConnector().Connect(name, Bound);
            Assert.NotNull(connection);
            channel = connection!.Channel;
            server = await acceptTask.WaitAsync(Bound);

            // Request 1: the server never replies, so the client Exchange must time out. Whether the frame was fully
            // written is not asserted; only the client-side outcome is.
            var first = channel.Exchange("{\"v\":1,\"id\":1,\"type\":\"heartbeat\"}", TimeSpan.FromMilliseconds(300));
            Assert.Null(first);

            // Request 2 on the timed-out channel must fail fast (channel closed), never reach the pipe.
            var sw = Stopwatch.StartNew();
            var second = channel.Exchange("{\"v\":1,\"id\":2,\"type\":\"heartbeat\"}", TimeSpan.FromSeconds(2));
            sw.Stop();
            Assert.Null(second);
            Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"second exchange took {sw.Elapsed}");

            // Drain what the server can read: every read is bounded (500 ms window, cancellable via serverCts).
            // Any bytes for request 2 would mean the closed channel still wrote to the pipe.
            var received = new MemoryStream();
            var buffer = new byte[4096];
            while (true)
            {
                var readTask = server.ReadAsync(buffer, serverCts.Token).AsTask();
                var finished = await Task.WhenAny(readTask, Task.Delay(TimeSpan.FromMilliseconds(500)));
                if (finished != readTask) break;
                int read;
                try
                {
                    read = await readTask;
                }
                catch (IOException)
                {
                    break;
                }
                if (read <= 0) break;
                received.Write(buffer, 0, read);
            }

            var text = Encoding.UTF8.GetString(received.ToArray());
            Assert.DoesNotContain("\"id\":2", text);
        }
        finally
        {
            // Explicit teardown order: client first, then cancel the server token, then dispose the server.
            channel?.Dispose();
            serverCts.Cancel();
            server?.Dispose();
        }
    }
}
