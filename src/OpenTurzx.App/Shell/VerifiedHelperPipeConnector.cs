// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenTurzx.Core.Helper;

namespace OpenTurzx.App.Shell;

// S34 Design 4 / Nemesis 3: after the pipe connects, the server (by PID) must be elevated and its canonical image path
// must equal the Program Files helper. Mismatch -> channel disposed before any hello, connect = null.
public sealed class VerifiedHelperPipeConnector : IVerifyingHelperPipeConnector
{
    private readonly IHelperPipeConnector _inner;
    private readonly Func<int, string, bool> _identity;
    private readonly string _targetHelperPath;

    public VerifiedHelperPipeConnector(IHelperPipeConnector inner, Func<int, string, bool> identity, string targetHelperPath)
    {
        _inner = inner;
        _identity = identity;
        _targetHelperPath = targetHelperPath;
    }

    // Fail closed: verification is on unless the launcher turns it off for the runas path.
    public bool VerifyIdentity { get; set; } = true;

    public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout)
    {
        var connection = _inner.Connect(pipeName, timeout);
        if (connection is null || !VerifyIdentity) return connection;
        bool ok;
        try { ok = _identity(connection.ServerProcessId, _targetHelperPath); }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { ok = false; }
        if (ok) return connection;
        connection.Channel.Dispose();
        return null;
    }
}

// Real identity check: OpenProcessToken + TokenElevation, QueryFullProcessImageName vs the canonical target. Not run in tests.
public static class WindowsServerIdentity
{
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;

    public static bool IsElevatedProgramFilesHelper(int pid, string targetHelperPath)
    {
        var process = OpenProcess(0x1000, false, (uint)pid);
        if (process == IntPtr.Zero) return false;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (!QueryFullProcessImageName(process, 0, sb, ref size)) return false;
            if (!string.Equals(Path.GetFullPath(sb.ToString()), Path.GetFullPath(targetHelperPath), StringComparison.OrdinalIgnoreCase)) return false;
            if (!OpenProcessToken(process, TokenQuery, out var token)) return false;
            try
            {
                return GetTokenInformation(token, TokenElevationClass, out int elevated, sizeof(int), out _) && elevated != 0;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
