// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Service;
using Xunit;

namespace OpenTurzx.Core.Tests.Service;

public sealed class BootServiceReadLineTests
{
    private const int Max = 64;
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);

    // Returns one byte per read, so multibyte characters are split.
    private sealed class OneByteStream : MemoryStream
    {
        public OneByteStream(byte[] data) : base(data) { }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], ct);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            base.ReadAsync(buffer, offset, Math.Min(1, count), ct);
    }

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static (NamedPipeServerStream Server, NamedPipeClientStream Client) ConnectedPair()
    {
        var name = "Local\\ot-test-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var wait = server.WaitForConnectionAsync();
        client.Connect(2000);
        wait.GetAwaiter().GetResult();
        return (server, client);
    }

    [Fact]
    public void NormalLine_ReturnedUnchanged()
    {
        using var s = Bytes("{\"type\":\"status\"}\n");
        Assert.Equal("{\"type\":\"status\"}", BootServiceProtocol.ReadLineLimited(s, Max, Long));
    }

    [Fact]
    public void Utf8SplitOverReads_DecodedCorrectly()
    {
        using var s = new OneByteStream(Encoding.UTF8.GetBytes("Žluťoučký kůň €\n"));
        Assert.Equal("Žluťoučký kůň €", BootServiceProtocol.ReadLineLimited(s, Max, Long));
    }

    [Theory]
    [InlineData("abcd\n", "abcd")]
    [InlineData("abcde\n", null)]
    [InlineData("abcde", null)]
    public void SizeLimit_CountsLineBytes(string input, string? expected)
    {
        using var s = Bytes(input);
        Assert.Equal(expected, BootServiceProtocol.ReadLineLimited(s, 4, Long));
    }

    [Theory]
    [InlineData("\n", "")]
    [InlineData("abc\r\n", "abc")]
    [InlineData("\uFEFFabc\n", "abc")]
    public void Terminators_AreStripped(string input, string expected)
    {
        using var s = Bytes(input);
        Assert.Equal(expected, BootServiceProtocol.ReadLineLimited(s, Max, Long));
    }

    [Theory]
    [InlineData("")]
    [InlineData("partial")]
    public void EarlyEnd_ReturnsNull(string input)
    {
        using var s = Bytes(input);
        Assert.Null(BootServiceProtocol.ReadLineLimited(s, Max, Long));
    }

    [Fact]
    public async Task Pipe_NormalLine_Returned()
    {
        var (server, client) = ConnectedPair();
        using (server)
        using (client)
        {
            // The write completes only when the server reads.
            var write = client.WriteAsync(Encoding.UTF8.GetBytes("{\"type\":\"status\"}\r\n")).AsTask();
            Assert.Equal("{\"type\":\"status\"}", BootServiceProtocol.ReadLineLimited(server, 8192, Long));
            await write.WaitAsync(Long);
        }
    }

    [Fact]
    public void Pipe_SilentClient_ReturnsNullAfterTimeout()
    {
        var (server, client) = ConnectedPair();
        using (server)
        using (client)
        {
            var sw = Stopwatch.StartNew();
            Assert.Null(BootServiceProtocol.ReadLineLimited(server, Max, Short));
            Assert.True(sw.Elapsed < Short * 3, $"took {sw.Elapsed}");
        }
    }

    [Fact]
    public void Pipe_ClosedClient_ReturnsNull()
    {
        var (server, client) = ConnectedPair();
        using (server)
        {
            client.Dispose();
            var sw = Stopwatch.StartNew();
            Assert.Null(BootServiceProtocol.ReadLineLimited(server, Max, Long));
            Assert.True(sw.Elapsed < Long, $"took {sw.Elapsed}");
        }
    }

    [Fact]
    public void InvalidArguments_Throw()
    {
        using var s = Bytes("a\n");
        Assert.Throws<ArgumentNullException>(() => BootServiceProtocol.ReadLineLimited(null!, Max, Long));
        Assert.Throws<ArgumentOutOfRangeException>(() => BootServiceProtocol.ReadLineLimited(s, 0, Long));
        Assert.Throws<ArgumentOutOfRangeException>(() => BootServiceProtocol.ReadLineLimited(s, Max, TimeSpan.Zero));
    }
}
