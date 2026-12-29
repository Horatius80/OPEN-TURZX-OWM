// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace OpenTurzx.Core.Helper.Windows;

// S08 sec 2.2.1 HLP5 (client connect, pipe name from HelperArgs), HLP6 (server PID check), HLP8 (runas launch,
// SW_HIDE, SEE_MASK_NOCLOSEPROCESS, 1223 -> Declined), HLP9 (stop: 2 s grace, then kill). HLP-I4c.

// Real IHelperPipeConnector: NamedPipeClientStream, connect timeout, server PID via GetNamedPipeServerProcessId.
// Returns null on timeout or any connect failure (no retry). ServerProcessId is reported; nonce/PID policy is in HelperFpsClient.
public sealed class NamedPipeHelperConnector : IHelperPipeConnector
{
    public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout)
    {
        var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            client.Connect((int)Math.Max(1, timeout.TotalMilliseconds));
            if (!ClientNative.GetNamedPipeServerProcessId(client.SafePipeHandle, out var pid))
            {
                client.Dispose();
                return null;
            }

            return new HelperPipeConnection(new PipeHelperChannel(client), (int)pid);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            client.Dispose();
            return null;
        }
    }
}

internal static partial class ClientNative
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    [StructLayout(LayoutKind.Sequential)]
    internal struct ShellExecuteInfo
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpFile;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public IntPtr lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteExW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShellExecuteEx(ref ShellExecuteInfo info);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial uint GetProcessId(IntPtr process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(IntPtr h);
}

// Length-framed JSON request/response over the connected client pipe (FrameCodec). Null on timeout or I/O failure.
internal sealed class PipeHelperChannel : IHelperChannel
{
    private readonly NamedPipeClientStream _pipe;
    private volatile bool _closed;

    public PipeHelperChannel(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
    }

    public string? Exchange(string requestJson, TimeSpan timeout)
    {
        if (_closed) return null;
        var started = Stopwatch.StartNew();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            var payload = Encoding.UTF8.GetBytes(requestJson);
            if (payload.Length < 1 || payload.Length > FrameCodec.MaxFrameBytes)
            {
                throw new FrameException(HelperCodes.FrameTooLarge, true, "Frame length out of range 1..65536.");
            }

            var frame = new byte[FrameCodec.HeaderBytes + payload.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
            payload.CopyTo(frame, FrameCodec.HeaderBytes);

            // Write phase: the peer may not be draining yet. On timeout the channel is closed (later calls fail fast)
            // but the pipe stays open until Dispose, so the already queued frame is not torn apart; the write is
            // ended by Dispose (no blocked thread, no orphan read).
            var write = _pipe.WriteAsync(frame).AsTask();
            if (!write.Wait(timeout))
            {
                _closed = true;
                _ = write.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
                return null;
            }

            var remaining = timeout - started.Elapsed;
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            cts.CancelAfter(remaining);
            var body = ReadFrameAsync(cts.Token).GetAwaiter().GetResult();
            return Encoding.UTF8.GetString(body);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or FrameException or AggregateException)
        {
            // Timeout or failure: the pipe is dropped so the pending read ends and the channel never re-syncs.
            _closed = true;
            _pipe.Dispose();
            return null;
        }
    }

    private async Task<byte[]> ReadFrameAsync(CancellationToken token)
    {
        var header = new byte[FrameCodec.HeaderBytes];
        await ReadFullAsync(header, token).ConfigureAwait(false);
        var n = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header);
        if (n < 1 || n > FrameCodec.MaxFrameBytes)
        {
            throw new FrameException(HelperCodes.FrameTooLarge, true, "Frame length out of range 1..65536.");
        }

        var body = new byte[n];
        await ReadFullAsync(body, token).ConfigureAwait(false);
        return body;
    }

    private async Task ReadFullAsync(byte[] buffer, CancellationToken token)
    {
        var got = 0;
        while (got < buffer.Length)
        {
            var r = await _pipe.ReadAsync(buffer.AsMemory(got), token).ConfigureAwait(false);
            if (r <= 0) throw new FrameException(HelperCodes.FrameTooLarge, true, "Truncated frame.");
            got += r;
        }
    }

    public void Dispose()
    {
        _closed = true;
        _pipe.Dispose();
    }
}

// Outcome of a failed ShellExecuteEx (HLP8). Declined = Win32 1223 (ERROR_CANCELLED); Error = any other code.
public enum ElevatedLaunchOutcome { Declined, Error }

public sealed record ElevatedLaunchFailure(ElevatedLaunchOutcome Outcome, int Win32Error);

// Pure image of the SHELLEXECUTEINFO fields the launcher fills (no P/Invoke on construction).
public sealed record ShellExecuteInfoSpec(string Verb, string FilePath, string Parameters, uint Mask, int Show);

// Real IElevatedLauncher: ShellExecuteEx verb "runas", SEE_MASK_NOCLOSEPROCESS, SW_HIDE, no window (HLP8).
public sealed class ShellExecuteElevatedLauncher : IElevatedLauncher
{
    public const string RunAsVerb = "runas";
    public const uint SeeMaskNoCloseProcess = 0x00000040;
    public const int SwHide = 0;
    public const int ErrorCancelled = 1223;

    // Pure builder: maps an ElevatedLaunchRequest to the SHELLEXECUTEINFO fields. Never calls ShellExecuteEx.
    public static ShellExecuteInfoSpec BuildShellExecuteInfo(ElevatedLaunchRequest request) =>
        new(RunAsVerb, request.FilePath, request.Arguments, SeeMaskNoCloseProcess, SwHide);

    // Pure mapping of a failed Win32 code: 1223 -> Declined, any other code -> Error with the code.
    public static ElevatedLaunchFailure MapFailure(int win32Error) =>
        new(win32Error == ErrorCancelled ? ElevatedLaunchOutcome.Declined : ElevatedLaunchOutcome.Error, win32Error);

    public ElevatedLaunchResult Launch(ElevatedLaunchRequest request)
    {
        var spec = BuildShellExecuteInfo(request);
        var verb = Marshal.StringToHGlobalUni(spec.Verb);
        var file = Marshal.StringToHGlobalUni(spec.FilePath);
        var args = Marshal.StringToHGlobalUni(spec.Parameters);
        try
        {
            var info = new ClientNative.ShellExecuteInfo
            {
                cbSize = Marshal.SizeOf<ClientNative.ShellExecuteInfo>(),
                fMask = spec.Mask,
                lpVerb = verb,
                lpFile = file,
                lpParameters = args,
                nShow = spec.Show,
            };
            if (!ClientNative.ShellExecuteEx(ref info))
            {
                return new ElevatedLaunchResult(null, Marshal.GetLastPInvokeError());
            }

            if (info.hProcess == IntPtr.Zero)
            {
                return new ElevatedLaunchResult(null, 0);
            }

            try
            {
                var pid = (int)ClientNative.GetProcessId(info.hProcess);
                return new ElevatedLaunchResult(new ElevatedProcessHandle(Process.GetProcessById(pid)), 0);
            }
            catch (ArgumentException)
            {
                return new ElevatedLaunchResult(null, 0);
            }
            finally
            {
                ClientNative.CloseHandle(info.hProcess);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(verb);
            Marshal.FreeHGlobal(file);
            Marshal.FreeHGlobal(args);
        }
    }
}

// Real IElevatedProcess over the Process started by ShellExecuteEx (HLP6 PID, HLP9 stop).
public sealed class ElevatedProcessHandle : IElevatedProcess, IElevatedProcessExit
{
    private readonly Process _process;

    public ElevatedProcessHandle(Process process)
    {
        _process = process;
    }

    public int ProcessId => _process.Id;

    // Returns true when the process exited within timeout, false otherwise.
    public bool WaitForExit(TimeSpan timeout) => _process.WaitForExit(timeout);

    public void Kill()
    {
        try
        {
            _process.Kill(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
        }
    }

    // HLP9: wait up to grace for a voluntary exit, then kill as last resort.
    public void Stop(TimeSpan grace)
    {
        if (!WaitForExit(grace))
        {
            Kill();
            WaitForExit(TimeSpan.FromSeconds(2));
        }
    }
}
