// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Fps;

namespace OpenTurzx.Core.Helper;

// S08 sec 2.2.1 HLP5 (pipe create), HLP7 (watchdog via HelperServer), HLP9 (exit on parent exit / server exit, stop session). HLP-I3b.

// Seam: creates the helper-side named pipe for pipeName and waits for the client connection.
public interface IHelperPipeFactory
{
    Task<Stream> AcceptAsync(string pipeName, CancellationToken cancellationToken);
}

// Seam: completes when the process with pid exits (HLP9 parent-pid wait handle).
public interface IParentProcessMonitor
{
    Task WaitForExitAsync(int pid, CancellationToken cancellationToken);
}

// Seam (S34): the helper's own user SID, read from its process token. The --user-sid argument is never used for the pipe.
public interface IHelperTokenIdentity
{
    string GetUserSid();
}

// Seam (S34): true when a pipe with this name already exists (pre-created by someone else); the helper then refuses to start.
public interface IHelperPipeFirstInstance
{
    bool PipeExists(string pipeName);
}

// Seam (S34): true when pid is a running process whose image file name equals imageName.
public interface IParentProcessProbe
{
    bool IsRunningWithImage(int pid, string imageName);
}

// Seam (HLP7): delays between watchdog ticks (about every 1 s). Injected so tests drive ticks without real time.
public interface IHelperTickScheduler
{
    Task DelayAsync(TimeSpan interval, CancellationToken cancellationToken);
}

// Composition of HelperServer for the helper process. Program.cs stays a thin composition root.
public sealed class HelperHost
{
    private readonly IHelperPipeFactory _pipes;
    private readonly IParentProcessMonitor _parent;
    private readonly IHelperEtwSessionFactory _sessions;
    private readonly ITraceSessionRegistry _registry;
    private readonly IHelperFpsPipeline _pipeline;
    private readonly IFpsClock _clock;
    private readonly int _helperPid;
    private readonly string _build;
    private readonly IHelperTickScheduler? _ticks;
    private readonly IFanReader? _fans;
    private readonly IHelperTokenIdentity _token;
    private readonly IHelperPipeFirstInstance? _firstInstance;
    private readonly IParentProcessProbe? _probe;

    public HelperHost(
        IHelperPipeFactory pipes,
        IParentProcessMonitor parent,
        IHelperEtwSessionFactory sessions,
        ITraceSessionRegistry registry,
        IHelperFpsPipeline pipeline,
        IFpsClock clock,
        int helperPid,
        string build,
        IHelperTickScheduler? ticks = null,
        IFanReader? fans = null,
        IHelperTokenIdentity? token = null,
        IHelperPipeFirstInstance? firstInstance = null,
        IParentProcessProbe? probe = null)
    {
        _token = token ?? new Windows.WindowsTokenIdentity();
        _firstInstance = firstInstance;
        _probe = probe;
        _pipes = pipes;
        _parent = parent;
        _sessions = sessions;
        _registry = registry;
        _pipeline = pipeline;
        _clock = clock;
        _helperPid = helperPid;
        _build = build;
        _ticks = ticks;
        _fans = fans;
    }

    // Invalid args -> returns nonzero without touching pipes, sessions or the registry.
    // Valid args -> runs HelperServer on the accepted pipe; returns 0 when the parent exits or the server exits,
    // and in both cases stops the named ETW session via the registry before returning.
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        HelperArgsResult parsed;
        try
        {
            parsed = HelperArgs.Parse(args);
        }
        catch
        {
            return 2;
        }

        if (parsed.Options is null)
        {
            return 2;
        }

        // S34: the SID comes from the process token, the --user-sid argument is only syntax-checked.
        var o = parsed.Options with { UserSid = _token.GetUserSid() };
        if (_probe is not null && !_probe.IsRunningWithImage(o.ParentPid, "OpenTURZX.exe"))
        {
            return 3;
        }

        var pipeName = HelperArgs.PipeName(o.UserSid, o.Nonce);
        if (_firstInstance is not null && _firstInstance.PipeExists(pipeName))
        {
            return 4;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            var parentTask = _parent.WaitForExitAsync(o.ParentPid, cts.Token);
            var acceptTask = _pipes.AcceptAsync(pipeName, cts.Token);
            await Task.WhenAny(acceptTask, parentTask).ConfigureAwait(false);
            if (!acceptTask.IsCompleted)
            {
                // HLP9: parent exited while accept was pending; cancel accept and never start the server.
                cts.Cancel();
                await Task.WhenAny(acceptTask, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
                if (acceptTask.IsCompletedSuccessfully)
                {
                    acceptTask.Result.Dispose();
                }
                else
                {
                    _ = acceptTask.Exception;
                }

                return 0;
            }

            var pipe = await acceptTask.ConfigureAwait(false);
            var server = new HelperServer(
                new HelperServerOptions(o.Nonce, o.ParentPid, o.UserSid, _helperPid, _build),
                _sessions, _registry, _pipeline, _clock, _fans);
            var serverTask = server.RunAsync(pipe, cts.Token);
            var ticks = _ticks ?? new TimerHelperTickScheduler();
            var tickTask = TickLoopAsync(server, ticks, cts.Token);
            await Task.WhenAny(serverTask, parentTask).ConfigureAwait(false);
            cts.Cancel();
            try
            {
                pipe.Dispose();
            }
            catch
            {
                // best effort
            }

            await Task.WhenAny(Task.WhenAll(serverTask, tickTask), Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
            (ticks as IDisposable)?.Dispose();
            return 0;
        }
        catch (Exception ex)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return 0;
            }

            System.Diagnostics.Trace.TraceError("helper host failed: " + ex.GetType().Name);
            return 1;
        }
        finally
        {
            try
            {
                _registry.Stop(HelperServer.SessionName);
            }
            catch
            {
                // never throw out
            }
        }
    }

    private static async Task TickLoopAsync(HelperServer server, IHelperTickScheduler ticks, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await ticks.DelayAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                server.CheckWatchdog();
            }
        }
        catch
        {
            // cancelled or scheduler failure: the loop ends, the host handles exit
        }
    }
}

// Production IHelperTickScheduler: a 1 s timer; disposing it releases the timer.
public sealed class TimerHelperTickScheduler : IHelperTickScheduler, IDisposable
{
    private readonly CancellationTokenSource _disposed = new();

    public async Task DelayAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
        using var timer = new PeriodicTimer(interval);
        await timer.WaitForNextTickAsync(linked.Token).ConfigureAwait(false);
    }

    public void Dispose() => _disposed.Cancel();
}
