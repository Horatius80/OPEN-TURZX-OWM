// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Helper;

namespace OpenTurzx.Core.Tests.Helper;

// HLP12 fakes for the helper server tests: in-memory duplex stream, fake clock, fake ETW session/registry/pipeline.
// No pipe, no ETW, no UAC.

internal sealed class FakeClock : IFpsClock
{
    public long NowMs { get; set; }
}

internal sealed class FakeEtwSession : IHelperEtwSession
{
    public int Starts { get; private set; }
    public int Stops { get; private set; }
    public int Disposed { get; private set; }
    public string? LastMode { get; private set; }

    public TraceStartResult Start(string mode)
    {
        Starts++;
        LastMode = mode;
        return TraceStartResult.Ok;
    }

    public void Stop() => Stops++;

    public void Dispose() => Disposed++;
}

internal sealed class FakeEtwSessionFactory : IHelperEtwSessionFactory
{
    public List<string> Names { get; } = new();
    public List<FakeEtwSession> Sessions { get; } = new();

    public IHelperEtwSession Create(string name)
    {
        Names.Add(name);
        var session = new FakeEtwSession();
        Sessions.Add(session);
        return session;
    }
}

internal sealed class FakeTraceRegistry : ITraceSessionRegistry
{
    public List<string> Active { get; } = new();
    public List<string> Stopped { get; } = new();

    public IReadOnlyList<string> ActiveSessionNames() => Active;

    public void Stop(string name) => Stopped.Add(name);
}

internal sealed class FakeFpsPipeline : IHelperFpsPipeline
{
    public Dictionary<int, double> Values { get; } = new();
    public List<int> Queried { get; } = new();

    public HelperFpsReading? Read(int pid)
    {
        Queried.Add(pid);
        return Values.TryGetValue(pid, out var fps) ? new HelperFpsReading(fps, "ok", 1) : null;
    }
}

// One direction of the duplex pair. Blocking read with a 5 s guard so a hung server fails the test instead of hanging it.
internal sealed class PipeBuffer
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);
    private readonly object _gate = new();
    private readonly Queue<byte> _bytes = new();
    private bool _closed;

    public void Write(byte[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            for (var i = 0; i < count; i++)
            {
                _bytes.Enqueue(buffer[offset + i]);
            }

            Monitor.PulseAll(_gate);
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            Monitor.PulseAll(_gate);
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            var deadline = DateTime.UtcNow + ReadTimeout;
            while (_bytes.Count == 0 && !_closed)
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(_gate, left))
                {
                    throw new TimeoutException("No data within 5 s.");
                }
            }

            var n = Math.Min(count, _bytes.Count);
            for (var i = 0; i < n; i++)
            {
                buffer[offset + i] = _bytes.Dequeue();
            }

            return n;
        }
    }
}

// One end of an in-memory duplex connection. Dispose closes the outbound direction, so the peer reads end-of-stream.
internal sealed class DuplexEnd : Stream
{
    private readonly PipeBuffer _inbound;
    private readonly PipeBuffer _outbound;

    public DuplexEnd(PipeBuffer inbound, PipeBuffer outbound)
    {
        _inbound = inbound;
        _outbound = outbound;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => _inbound.Read(buffer, offset, count);

    public override void Write(byte[] buffer, int offset, int count) => _outbound.Write(buffer, offset, count);

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _outbound.Close();
        }

        base.Dispose(disposing);
    }
}

internal static class DuplexPair
{
    // Returns (client end, server end).
    public static (DuplexEnd Client, DuplexEnd Server) Create()
    {
        var clientToServer = new PipeBuffer();
        var serverToClient = new PipeBuffer();
        return (new DuplexEnd(serverToClient, clientToServer), new DuplexEnd(clientToServer, serverToClient));
    }
}
