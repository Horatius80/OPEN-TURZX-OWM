// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Logging;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// T1258: one Info line per failed connect try; the try sequence itself stays the same.
public class SerialOpenTryLogTests
{
    private const string Good = "x chs_5inch.dev1 rom1.92";

    private sealed class FakePort : ISerialPort
    {
        private readonly string _name;
        private readonly List<string> _trace;

        public FakePort(string name, List<string> trace)
        {
            _name = name;
            _trace = trace;
        }

        public Queue<bool> Opens { get; } = new(); // empty = open succeeds
        public Queue<byte[]> Replies { get; } = new();
        public long Now { get; private set; }

        public bool Open(SerialPortSettings settings)
        {
            _trace.Add($"{_name}:open");
            return Opens.Count == 0 || Opens.Dequeue();
        }

        public void Close() => _trace.Add($"{_name}:close");

        public bool Write(byte[] data, int timeoutMs)
        {
            _trace.Add($"{_name}:write");
            return true;
        }

        public byte[] Read(int length, int timeoutMs)
        {
            if (timeoutMs == 50) return Array.Empty<byte>(); // stale input drain
            Now += 137;
            _trace.Add($"{_name}:read");
            return Replies.Count > 0 ? Replies.Dequeue() : Array.Empty<byte>();
        }
    }

    private sealed class FakeDelay : IDelay
    {
        private readonly List<string> _trace;
        public FakeDelay(List<string> trace) => _trace = trace;
        public void Sleep(int milliseconds) => _trace.Add($"sleep:{milliseconds}");
    }

    private sealed class FakeRestarter : IUsbDeviceRestarter
    {
        private readonly List<string> _trace;
        public FakeRestarter(List<string> trace) => _trace = trace;

        public bool Restart()
        {
            _trace.Add("restart");
            return true;
        }
    }

    // Runs one Open() and returns the trace and the Info lines of the log.
    private static (List<string> Trace, List<string> Info) Run(Action<FakePort> script)
    {
        var trace = new List<string>();
        var port = new FakePort("main", trace);
        script(port);
        var dir = Path.Combine(Path.GetTempPath(), "otx-t1258-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var log = new RollingLog(new RollingLogOptions { Directory = dir }))
            {
                var t = new SerialTransport(port, new FakePort("companion", trace), new FakeDelay(trace),
                    new FakeRestarter(trace), new FrameDeviceSettings())
                { Log = log, Clock = () => port.Now };
                Assert.True(t.Open());
            }
            var info = Directory.GetFiles(dir).SelectMany(File.ReadAllLines)
                .Where(l => l.Contains(" INFO ", StringComparison.Ordinal)).ToList();
            return (trace, info);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void Port_not_opened_writes_one_line_with_the_reason()
    {
        var (trace, info) = Run(p =>
        {
            p.Opens.Enqueue(false);
            p.Replies.Enqueue(Text(Good));
        });

        var line = Assert.Single(info);
        Assert.Matches(" INFO serial open try 1 failed: port not opened, fault=.+$", line);
        Assert.Equal(new[] { "main:open", "sleep:1500", "main:close", "restart", "sleep:4000", "main:open",
            "main:write", "main:read", "main:write" }, trace);
    }

    [Fact]
    public void Wrong_reply_writes_length_and_duration_without_the_text()
    {
        var (trace, info) = Run(p =>
        {
            p.Replies.Enqueue(Text("SECRETREPLY"));
            p.Replies.Enqueue(Text(Good));
        });

        var line = Assert.Single(info);
        Assert.EndsWith(" INFO serial open try 1 failed: handshake, reply len=11, ms=137", line);
        Assert.DoesNotContain("SECRETREPLY", line);
        Assert.Equal(new[] { "main:open", "main:write", "main:read", "sleep:1500", "main:close", "restart",
            "sleep:4000", "main:open", "main:write", "main:read", "main:write" }, trace);
    }

    [Fact]
    public void Success_on_try_1_writes_no_line()
    {
        var (trace, info) = Run(p => p.Replies.Enqueue(Text(Good)));

        Assert.Empty(info);
        Assert.Equal(new[] { "main:open", "main:write", "main:read", "main:write" }, trace);
    }
}
