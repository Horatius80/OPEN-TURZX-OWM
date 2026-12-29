// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace OpenTurzx.Core.Shell;

// S08 sec 2.1 single instance (mutex + control pipe).
public sealed record SendResult(int ExitCode, string Reply);

public sealed partial class SingleInstance : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string _mutexName;
    private readonly string _pipeName;
    private readonly object _gate = new();
    private Mutex? _mutex;
    private bool _owned;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _disposed;

    public static string DefaultMutexName => @"Local\OpenTURZX.SingleInstance";

    public static TimeSpan DefaultResponseTimeout => TimeSpan.FromSeconds(2);

    public SingleInstance(string mutexName, string pipeName, TimeSpan? responseTimeout = null)
    {
        _mutexName = mutexName ?? throw new ArgumentNullException(nameof(mutexName));
        _pipeName = pipeName ?? throw new ArgumentNullException(nameof(pipeName));
        ResponseTimeout = responseTimeout ?? DefaultResponseTimeout;
    }

    public TimeSpan ResponseTimeout { get; }

    // T348: foreground grant for the pipe owner (test seam); a refused grant only leaves the taskbar flashing.
    internal Action<int> AllowForeground { get; set; } = static pid => AllowSetForegroundWindow(pid);

    // T348: a --no-activate sender must not hand over the foreground right.
    internal bool SuppressForegroundGrant { get; set; } = Environment.GetCommandLineArgs().Contains("--no-activate", StringComparer.Ordinal);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    public bool TryAcquire()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_owned) return true;
        var m = new Mutex(true, _mutexName, out bool created);
        if (!created) { m.Dispose(); return false; }
        _mutex = m;
        _owned = true;
        return true;
    }

    // T14c: waits up to `wait` for the previous owner to release (relaunch child); Zero = single attempt.
    public bool TryAcquire(TimeSpan wait)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_owned) return true;
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            if (TryAcquire()) return true;
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return false;
            Thread.Sleep(left < TimeSpan.FromMilliseconds(25) ? left : TimeSpan.FromMilliseconds(25));
        }
    }

    public void RunServer(Func<string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_loop != null) return;
            _cts = new CancellationTokenSource();
            var first = CreateServer(); // created synchronously so clients can connect right after return
            var ct = _cts.Token;
            _loop = Task.Run(() => ServeAsync(first, handler, ct));
        }
    }

    private NamedPipeServerStream CreateServer() =>
        NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, BuildPipeSecurity());

    private async Task ServeAsync(NamedPipeServerStream server, Func<string, string> handler, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var io = CancellationTokenSource.CreateLinkedTokenSource(ct);
                io.CancelAfter(ResponseTimeout);
                string reply;
                try
                {
                    using var reader = new StreamReader(server, Utf8, false, 1024, leaveOpen: true);
                    var line = await reader.ReadLineAsync(io.Token).ConfigureAwait(false);
                    reply = line is null ? "ERR" : Safe(handler, line.Trim());
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { reply = "ERR"; }
                var bytes = Utf8.GetBytes(reply + "\n");
                await server.WriteAsync(bytes, io.Token).ConfigureAwait(false);
                await server.FlushAsync(io.Token).ConfigureAwait(false);
                try { server.WaitForPipeDrain(); } catch (IOException) { }
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { }
            catch (ObjectDisposedException) { break; }
            finally
            {
                server.Dispose();
            }
            if (ct.IsCancellationRequested) break;
            try { server = CreateServer(); } catch (IOException) { break; }
        }
    }

    private static string Safe(Func<string, string> handler, string cmd)
    {
        try
        {
            var r = handler(cmd);
            return string.IsNullOrEmpty(r) ? "ERR" : r.Replace('\r', ' ').Replace('\n', ' ');
        }
        catch (Exception) { return "ERR"; }
    }

    public SendResult Send(string command)
    {
        try { return SendAsync(command).GetAwaiter().GetResult(); }
        catch (Exception) { return new SendResult(3, string.Empty); }
    }

    private async Task<SendResult> SendAsync(string command)
    {
        using var cts = new CancellationTokenSource(ResponseTimeout);
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(cts.Token).ConfigureAwait(false);
            // T348: grant before the write, so the owner holds the right when its handler shows the window.
            if (!SuppressForegroundGrant && command is "SHOW" or "EDITOR"
                && GetNamedPipeServerProcessId(client.SafePipeHandle, out var serverPid))
                AllowForeground((int)serverPid);
            var bytes = Utf8.GetBytes((command ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ') + "\n");
            await client.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
            await client.FlushAsync(cts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(client, Utf8, false, 1024, leaveOpen: true);
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            return line is null ? new SendResult(3, string.Empty) : new SendResult(0, line.Trim());
        }
        catch (OperationCanceledException) { return new SendResult(3, string.Empty); }
        catch (IOException) { return new SendResult(3, string.Empty); }
    }

    public static string BuildPipeName() => "OpenTURZX.Control." + CurrentSid().Value;

    public static PipeSecurity BuildPipeSecurity()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(CurrentSid(),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        return sec;
    }

    private static SecurityIdentifier CurrentSid()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.User!;
    }

    public void Dispose()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            loop = _loop;
            _cts?.Cancel();
        }
        try { loop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _cts?.Dispose();
        if (_mutex != null)
        {
            if (_owned)
            {
                try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            }
            _mutex.Dispose();
            _mutex = null;
            _owned = false;
        }
    }
}
