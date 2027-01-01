// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OpenTurzx.App.Tests.Process;

/// <summary>
/// Test infrastructure (S08 PM3): runs a GUI exe on a private hidden Win32 desktop so no window can
/// ever appear on the interactive desktop. Stdout is captured through an inheritable pipe.
/// </summary>
internal sealed class HiddenDesktopProcess : IDisposable
{
    private const uint DESKTOP_READOBJECTS = 0x0001;
    private const uint DESKTOP_CREATEWINDOW = 0x0002;
    private const uint DESKTOP_WRITEOBJECTS = 0x0080;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint STARTF_USESTDHANDLES = 0x100;
    private const uint WAIT_OBJECT_0 = 0;
    private const uint WAIT_TIMEOUT = 0x102;
    private const uint HANDLE_FLAG_INHERIT = 1;

    private IntPtr _desktop;
    private IntPtr _process;
    private IntPtr _thread;
    private SafeFileHandle? _stdoutRead;
    private Thread? _reader;
    private readonly StringBuilder _out = new();
    private bool _disposed;

    private HiddenDesktopProcess() { }

    public int ProcessId { get; private set; }

    public string DesktopName { get; private set; } = "";

    public string StandardOutput
    {
        get { lock (_out) { return _out.ToString(); } }
    }

    public static HiddenDesktopProcess Start(string exePath, string args, string envSuffix, IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        var p = new HiddenDesktopProcess();
        try
        {
            p.StartCore(exePath, args, envSuffix, extraEnv);
            return p;
        }
        catch
        {
            p.Dispose();
            throw;
        }
    }

    private void StartCore(string exePath, string args, string envSuffix, IReadOnlyDictionary<string, string>? extraEnv)
    {
        DesktopName = "OpenTurzxTest-" + Guid.NewGuid().ToString("N");
        _desktop = CreateDesktopW(DesktopName, IntPtr.Zero, IntPtr.Zero, 0,
            DESKTOP_CREATEWINDOW | DESKTOP_READOBJECTS | DESKTOP_WRITEOBJECTS, IntPtr.Zero);
        if (_desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDesktop");

        var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = true };
        if (!CreatePipe(out var readH, out var writeH, ref sa, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe");
        _stdoutRead = readH;
        IntPtr env = IntPtr.Zero;
        try
        {
            // The read end must not be inherited by the child.
            if (!SetHandleInformation(readH, HANDLE_FLAG_INHERIT, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetHandleInformation");

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = "WinSta0\\" + DesktopName,
                dwFlags = STARTF_USESTDHANDLES,
                hStdOutput = writeH.DangerousGetHandle(),
                hStdError = writeH.DangerousGetHandle(),
                hStdInput = IntPtr.Zero,
            };

            env = BuildEnvironment(envSuffix, extraEnv);
            var cmd = new StringBuilder("\"" + exePath + "\"");
            if (!string.IsNullOrEmpty(args)) cmd.Append(' ').Append(args);

            // Try setting __COMPAT_LAYER=RunAsInvoker in the child's environment to avoid UAC elevation prompt
            // Build a modified environment block with __COMPAT_LAYER added/overridden
            IntPtr compatEnv = IntPtr.Zero;
            try
            {
                // Build child environment with __COMPAT_LAYER=RunAsInvoker
                var compatSb = new StringBuilder();
                foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
                {
                    var k = (string)e.Key;
                    if (string.Equals(k, "OPENTURZX_INSTANCE_SUFFIX", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(k, "__COMPAT_LAYER", StringComparison.OrdinalIgnoreCase)) continue;
                    if (extraEnv != null && extraEnv.ContainsKey(k)) continue;
                    compatSb.Append(k).Append('=').Append((string?)e.Value).Append('\0');
                }
                if (extraEnv != null) foreach (var kv in extraEnv) compatSb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
                compatSb.Append("OPENTURZX_INSTANCE_SUFFIX=").Append(envSuffix).Append('\0');
                compatSb.Append("__COMPAT_LAYER=RunAsInvoker\0\0");
                compatEnv = Marshal.StringToHGlobalUni(compatSb.ToString());

                bool ok = CreateProcessW(exePath, cmd, IntPtr.Zero, IntPtr.Zero, true,
                    CREATE_UNICODE_ENVIRONMENT, compatEnv, Path.GetDirectoryName(exePath), ref si, out var pi);
                int err = Marshal.GetLastWin32Error();
                if (!ok)
                {
                    var ex = new Win32Exception(err, $"CreateProcess failed with error {err}");
                    throw ex;
                }
                _process = pi.hProcess;
                _thread = pi.hThread;
                ProcessId = pi.dwProcessId;
            }
            finally
            {
                if (compatEnv != IntPtr.Zero) Marshal.FreeHGlobal(compatEnv);
            }
        }
        finally
        {
            if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
            writeH.Dispose(); // parent's copy; EOF arrives when the child exits
        }

        var stream = new FileStream(_stdoutRead, FileAccess.Read, 4096, false);
        _reader = new Thread(() =>
        {
            using var sr = new StreamReader(stream, Encoding.UTF8);
            var buf = new char[1024];
            int n;
            try
            {
                while ((n = sr.Read(buf, 0, buf.Length)) > 0)
                    lock (_out) { _out.Append(buf, 0, n); }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }) { IsBackground = true };
        _reader.Start();
    }

    private static IntPtr BuildEnvironment(string envSuffix, IReadOnlyDictionary<string, string>? extraEnv)
    {
        var sb = new StringBuilder();
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            var k = (string)e.Key;
            if (string.Equals(k, "OPENTURZX_INSTANCE_SUFFIX", StringComparison.OrdinalIgnoreCase)) continue;
            if (extraEnv != null && extraEnv.ContainsKey(k)) continue;
            sb.Append(k).Append('=').Append((string?)e.Value).Append('\0');
        }
        if (extraEnv != null) foreach (var kv in extraEnv) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        sb.Append("OPENTURZX_INSTANCE_SUFFIX=").Append(envSuffix).Append('\0').Append('\0');
        return Marshal.StringToHGlobalUni(sb.ToString());
    }

    /// <summary>Waits for exit. Returns the exit code, or null on timeout.</summary>
    public int? WaitForExit(TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint r = WaitForSingleObject(_process, (uint)Math.Min(timeout.TotalMilliseconds, int.MaxValue - 1));
        if (r == WAIT_TIMEOUT) return null;
        if (r != WAIT_OBJECT_0) throw new Win32Exception(Marshal.GetLastWin32Error(), "WaitForSingleObject");
        _reader?.Join(2000);
        if (!GetExitCodeProcess(_process, out var code)) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetExitCodeProcess");
        return unchecked((int)code);
    }

    /// <summary>
    /// Counts visible top-level windows owned by this process on its hidden desktop
    /// (EnumDesktopWindows + GetWindowThreadProcessId + IsWindowVisible). Never touches the interactive desktop.
    /// </summary>
    public int CountVisibleTopLevelWindows()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int count = 0;
        uint target = unchecked((uint)ProcessId);
        bool ok = EnumDesktopWindows(_desktop, (hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == target && IsWindowVisible(hwnd)) count++;
            return true;
        }, IntPtr.Zero);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 0) throw new Win32Exception(err, "EnumDesktopWindows");
        }
        return count;
    }

    public void Kill()
    {
        if (_disposed || _process == IntPtr.Zero) return;
        if (WaitForSingleObject(_process, 0) == WAIT_TIMEOUT) TerminateProcess(_process, 1);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Kill();
        if (_process != IntPtr.Zero) WaitForSingleObject(_process, 5000);
        _reader?.Join(2000);
        _disposed = true;
        _stdoutRead?.Dispose();
        if (_thread != IntPtr.Zero) CloseHandle(_thread);
        if (_process != IntPtr.Zero) CloseHandle(_process);
        if (_desktop != IntPtr.Zero) CloseDesktop(_desktop);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDesktopW(string lpszDesktop, IntPtr lpszDevice, IntPtr pDevmode,
        uint dwFlags, uint dwDesiredAccess, IntPtr lpsa);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe,
        ref SECURITY_ATTRIBUTES lpPipeAttributes, uint nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(SafeFileHandle h, uint dwMask, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string lpApplicationName, StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDesktopWindows(IntPtr hDesktop, EnumWindowsProc lpfn, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr h, uint ms);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr h, out uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr h, uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr h);
}
