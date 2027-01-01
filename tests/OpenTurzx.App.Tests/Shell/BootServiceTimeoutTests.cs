// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Service;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// Fakes only: unique pipe name per test, never the live BootService pipe.
public class BootServiceTimeoutTests
{
    private static string UniquePipeName() => "Local\\ot-t1208-" + Guid.NewGuid().ToString("N");

    private static NamedPipeServerStream StartServer(string pipeName)
    {
        var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        _ = server.WaitForConnectionAsync();
        return server;
    }

    [Fact]
    public void SilentServer_ReturnsNullInUnderFourSeconds()
    {
        string name = UniquePipeName();
        using var server = StartServer(name);
        var sw = Stopwatch.StartNew();
        var result = BootServiceClient.SendForTest(new BootServiceRequest("status"), name);
        sw.Stop();

        Assert.Null(result);
        Assert.True(sw.ElapsedMilliseconds < 4000, $"Send took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void NormalServer_ReturnsDeserializedResponse()
    {
        string name = UniquePipeName();
        var expected = new BootServiceResponse(Ok: true, State: "claimed", OwnerPid: 42, RegisteredCount: 1, Error: "none");
        using var server = StartServer(name);
        _ = Task.Run(async () =>
        {
            while (!server.IsConnected) await Task.Delay(10); // StartServer already waits for the connection
            using var reader = new StreamReader(server, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            await reader.ReadLineAsync(); // like the real service: request first, then reply
            var writer = new StreamWriter(server, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(BootServiceProtocol.Serialize(expected));
        });

        var result = BootServiceClient.SendForTest(new BootServiceRequest("status"), name);

        Assert.NotNull(result);
        Assert.True(result!.Ok);
        Assert.Equal("claimed", result.State);
        Assert.Equal(42, result.OwnerPid);
        Assert.Equal(1, result.RegisteredCount);
        Assert.Equal("none", result.Error);
    }

    [Fact]
    public void MissingPipe_ReturnsQuickNull()
    {
        string name = UniquePipeName(); // no server ever listens
        var sw = Stopwatch.StartNew();
        var result = BootServiceClient.SendForTest(new BootServiceRequest("status"), name);
        sw.Stop();

        Assert.Null(result);
        Assert.True(sw.ElapsedMilliseconds < 4000, $"Send took {sw.ElapsedMilliseconds} ms");
    }
}