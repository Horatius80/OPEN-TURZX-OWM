// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Helper;
using Xunit;

// Bounded waits on in-memory fakes only (see RunWithTimeout); no real pipe, ETW or UAC.
#pragma warning disable xUnit1031

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP-I3b RED tests: HelperHost lifecycle (HLP7 / HLP9, A22). Fakes only; headless.
public sealed class HelperHostTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const int ParentPid = 4242;
    private const int HelperPid = 7777;
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    private static readonly string[] ValidArgs =
    {
        "--pipe-nonce", Nonce,
        "--parent-pid", ParentPid.ToString(),
        "--user-sid", UserSid,
    };

    private sealed class FakePipeFactory : IHelperPipeFactory
    {
        public List<string> Names { get; } = new();
        public DuplexEnd? ClientEnd { get; private set; }

        public Task<Stream> AcceptAsync(string pipeName, CancellationToken cancellationToken)
        {
            Names.Add(pipeName);
            var pair = DuplexPair.Create();
            ClientEnd = pair.Client;
            return Task.FromResult<Stream>(pair.Server);
        }
    }

    // Accept never completes on its own; only cancellation ends it (parent-exit race, M4).
    private sealed class PendingPipeFactory : IHelperPipeFactory
    {
        public Task<Stream> AcceptAsync(string pipeName, CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return tcs.Task;
        }
    }

    // Connected client that never writes. Read blocks until Dispose (no timeout), so only the watchdog can end the run.
    private sealed class SilentStream : Stream
    {
        private readonly ManualResetEventSlim _released = new(false);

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

        public override int Read(byte[] buffer, int offset, int count)
        {
            _released.Wait();
            return 0;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _released.Set();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class SilentPipeFactory : IHelperPipeFactory
    {
        public SilentStream Pipe { get; } = new();

        public Task<Stream> AcceptAsync(string pipeName, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(Pipe);
    }

    private sealed class FakeParentMonitor : IParentProcessMonitor
    {
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<int> Pids { get; } = new();

        public Task WaitForExitAsync(int pid, CancellationToken cancellationToken)
        {
            Pids.Add(pid);
            return _exited.Task;
        }

        public void SimulateParentExit() => _exited.TrySetResult();
    }

    // Tick source the test drives: each DelayAsync parks until Fire(). No real time passes.
    private sealed class FakeTickScheduler : IHelperTickScheduler
    {
        private readonly object _gate = new();
        private readonly List<TaskCompletionSource> _parked = new();
        public List<TimeSpan> Intervals { get; } = new();

        public Task DelayAsync(TimeSpan interval, CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            lock (_gate)
            {
                Intervals.Add(interval);
                _parked.Add(tcs);
            }

            return tcs.Task;
        }

        private bool HasParked()
        {
            lock (_gate)
            {
                return _parked.Count > 0;
            }
        }

        // Bounded poll until a tick is requested; false when none is requested in time.
        public async Task<bool> WaitForRequestAsync(TimeSpan bound)
        {
            var deadline = DateTime.UtcNow + bound;
            while (!HasParked() && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10).ConfigureAwait(false);
            }

            return HasParked();
        }

        public void Fire()
        {
            List<TaskCompletionSource> due;
            lock (_gate)
            {
                due = new List<TaskCompletionSource>(_parked);
                _parked.Clear();
            }

            foreach (var tcs in due)
            {
                tcs.TrySetResult();
            }
        }
    }

    private sealed class Rig
    {
        public Rig(IHelperPipeFactory? pipeFactory = null)
        {
            PipeFactory = pipeFactory ?? Pipes;
        }

        public FakePipeFactory Pipes { get; } = new();
        public IHelperPipeFactory PipeFactory { get; }
        public FakeParentMonitor Parent { get; } = new();
        public FakeEtwSessionFactory Sessions { get; } = new();
        public FakeTraceRegistry Registry { get; } = new();
        public FakeFpsPipeline Pipeline { get; } = new();
        public FakeClock Clock { get; } = new();
        public FakeTickScheduler Ticks { get; } = new();

        public HelperHost CreateHost()
        {
            return new HelperHost(PipeFactory, Parent, Sessions, Registry, Pipeline, Clock, HelperPid, "test", Ticks);
        }
    }

    private sealed class ThrowingPipeFactory : IHelperPipeFactory
    {
        public Task<Stream> AcceptAsync(string pipeName, CancellationToken cancellationToken) =>
            Task.FromException<Stream>(new IOException("secret detail"));
    }

    [Fact]
    public async Task Run_Failure_IsTraced_WithExceptionTypeOnly()
    {
        var rig = new Rig(new ThrowingPipeFactory());
        using var trace = new TraceCapture();

        int rc = await RunWithTimeout(rig.CreateHost().RunAsync(ValidArgs, CancellationToken.None));

        Assert.Equal(1, rc);
        Assert.Contains("helper host failed: IOException", trace.Text);
        Assert.DoesNotContain("secret detail", trace.Text);
    }

    // Fails the test (instead of hanging) when the host does not return within the bound.
    private static async Task<int> RunWithTimeout(Task<int> run)
    {
        var completed = await Task.WhenAny(run, Task.Delay(Bound));
        Assert.Same(run, completed);
        return await run;
    }

    [Fact]
    public async Task ParentExit_ExitsZeroAndStopsSession()
    {
        var rig = new Rig();
        var host = rig.CreateHost();

        var run = host.RunAsync(ValidArgs, CancellationToken.None);
        rig.Parent.SimulateParentExit();
        var exitCode = await RunWithTimeout(run);

        Assert.Equal(0, exitCode);
        Assert.Contains(ParentPid, rig.Parent.Pids);
        Assert.Contains(HelperServer.SessionName, rig.Registry.Stopped);
    }

    [Fact]
    public async Task ServerExit_PipeClosed_ExitsZeroAndStopsSession()
    {
        var rig = new Rig();
        var host = rig.CreateHost();

        var run = host.RunAsync(ValidArgs, CancellationToken.None);
        rig.Pipes.ClientEnd!.Dispose();
        var exitCode = await RunWithTimeout(run);

        Assert.Equal(0, exitCode);
        Assert.Contains(HelperServer.SessionName, rig.Registry.Stopped);
    }

    [Fact]
    public async Task InvalidArgs_NonzeroExit_NeverStartsServer()
    {
        var rig = new Rig();
        var host = rig.CreateHost();
        var invalid = new[] { "--pipe-nonce", "not-hex", "--parent-pid", ParentPid.ToString(), "--user-sid", UserSid };

        var exitCode = await RunWithTimeout(host.RunAsync(invalid, CancellationToken.None));

        Assert.NotEqual(0, exitCode);
        Assert.Empty(rig.Pipes.Names);
        Assert.Empty(rig.Sessions.Names);
        Assert.Empty(rig.Parent.Pids);
    }

    // HLP7: a connected client that goes silent. The host must tick the watchdog itself (about every 1 s).
    // The test never calls CheckWatchdog; it only moves the fake clock and fires the scheduled tick.
    [Fact]
    public async Task SilentClient_WatchdogTickAt10s_ExitsZeroAndStopsSession()
    {
        using var cts = new CancellationTokenSource();
        var silent = new SilentPipeFactory();
        var rig = new Rig(silent);
        try
        {
            var run = rig.CreateHost().RunAsync(ValidArgs, cts.Token);

            Assert.True(await rig.Ticks.WaitForRequestAsync(Bound), "host never scheduled a watchdog tick");
            Assert.InRange(rig.Ticks.Intervals[0], TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(1));

            rig.Clock.NowMs = HelperServer.WatchdogMs - 1;
            rig.Ticks.Fire();
            Assert.True(await rig.Ticks.WaitForRequestAsync(Bound), "host stopped ticking before the 10 s mark");
            Assert.False(run.IsCompleted, "host exited before 10 s of heartbeat loss");

            rig.Clock.NowMs = HelperServer.WatchdogMs;
            rig.Ticks.Fire();
            var exitCode = await RunWithTimeout(run);

            Assert.Equal(0, exitCode);
            Assert.Contains(HelperServer.SessionName, rig.Registry.Stopped);
        }
        finally
        {
            silent.Pipe.Dispose();
            cts.Cancel();
        }
    }

    // HLP9 / M4: the parent dies while accept is still pending. The host must race parent exit against accept.
    [Fact]
    public async Task ParentExitWhileAcceptPending_ExitsZeroWithoutStartingServer()
    {
        using var cts = new CancellationTokenSource();
        var rig = new Rig(new PendingPipeFactory());
        try
        {
            var run = rig.CreateHost().RunAsync(ValidArgs, cts.Token);
            rig.Parent.SimulateParentExit();
            var exitCode = await RunWithTimeout(run);

            Assert.Equal(0, exitCode);
            Assert.Contains(ParentPid, rig.Parent.Pids);
            Assert.Empty(rig.Sessions.Names);
            Assert.Empty(rig.Pipeline.Queried);
            Assert.Contains(HelperServer.SessionName, rig.Registry.Stopped);
        }
        finally
        {
            cts.Cancel();
        }
    }
}
