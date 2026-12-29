// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Xunit;

namespace OpenTurzx.App.Tests.Guard;

// Samples every top-level window of the test process (EnumWindows, ~10 ms). A window that is visible and whose
// rect intersects a monitor is a leak: tests must stay off-screen (Left/Top -32000, ShowActivated=false) or hidden.
// Leaks are appended to OPENTURZX_WINDOW_PROBE_LOG (set by tools/test.ps1, which fails the run if the file is non-empty).
public sealed class OnScreenWindowProbe
{
    private const string LogEnvVar = "OPENTURZX_WINDOW_PROBE_LOG";
    private const uint MonitorDefaultToNull = 0;
    private static readonly ConcurrentDictionary<IntPtr, byte> Reported = new();
    private static readonly object FileGate = new();
    private static readonly uint OwnPid = (uint)Environment.ProcessId;
    private static int _leakCount;

    internal static int LeakCount => Volatile.Read(ref _leakCount);

    [ModuleInitializer]
    internal static void Start()
    {
        var thread = new Thread(SampleLoop) { IsBackground = true, Name = "OnScreenWindowProbe" };
        thread.Start();
    }

    private static void SampleLoop()
    {
        EnumWindowsProc callback = (hwnd, _) => { Inspect(hwnd); return true; };
        while (true)
        {
            // Windows on a hidden desktop (Run-HiddenDesktop) cannot reach the user; only the input desktop counts.
            if (Counts()) EnumWindows(callback, IntPtr.Zero);
            Thread.Sleep(10);
        }
    }

    // Diagnostic only: OPENTURZX_WINDOW_PROBE_ALL=1 counts windows on every desktop (owner hunting on a hidden desktop).
    private static bool Counts() => Environment.GetEnvironmentVariable("OPENTURZX_WINDOW_PROBE_ALL") == "1" || ProcessOnInputDesktop();

    // True when this process's desktop is the desktop currently receiving input (the user's desktop).
    // Fails closed to false when the input desktop cannot be opened, so the guard never false-fails on a hidden desktop.
    internal static bool ProcessOnInputDesktop()
    {
        var input = OpenInputDesktop(0, false, DesktopReadObjects);
        if (input == IntPtr.Zero) return false;
        try
        {
            var own = GetThreadDesktop(GetCurrentThreadId());
            if (own == IntPtr.Zero) return false;
            var ownName = DesktopName(own);
            var inputName = DesktopName(input);
            return ownName is not null && string.Equals(ownName, inputName, StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(input); }
    }

    private static string? DesktopName(IntPtr desktop)
    {
        var sb = new StringBuilder(256);
        return GetUserObjectInformation(desktop, UoiName, sb, sb.Capacity * sizeof(char), out _) ? sb.ToString() : null;
    }

    private static void Inspect(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd)) return;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid != OwnPid) return;
        if (!GetWindowRect(hwnd, out RECT r)) return;
        if (r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0) return;
        if (MonitorFromRect(ref r, MonitorDefaultToNull) == IntPtr.Zero) return;
        if (!Reported.TryAdd(hwnd, 0)) return;
        Interlocked.Increment(ref _leakCount);
        var cls = new StringBuilder(256); GetClassName(hwnd, cls, cls.Capacity);
        var title = new StringBuilder(256); GetWindowText(hwnd, title, title.Capacity);
        var line = $"{DateTime.UtcNow:O} hwnd=0x{hwnd.ToInt64():X} class={cls} title='{title}' rect=({r.Left},{r.Top})-({r.Right},{r.Bottom})";
        var path = Environment.GetEnvironmentVariable(LogEnvVar);
        if (string.IsNullOrEmpty(path)) return;
        lock (FileGate) File.AppendAllText(path, line + Environment.NewLine);
    }

    [Fact]
    public void TestWindows_AreNeverVisibleOnAnyMonitor()
    {
        // Current-moment scan plus everything the sampler has recorded so far in this run.
        // Off the input desktop (hidden desktop run) nothing can reach the user, so the live count is 0 by definition.
        var liveLeaks = 0;
        if (Counts())
        {
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != OwnPid) return true;
                if (!GetWindowRect(hwnd, out RECT r)) return true;
                if (r.Right - r.Left > 0 && r.Bottom - r.Top > 0 && MonitorFromRect(ref r, MonitorDefaultToNull) != IntPtr.Zero)
                    Interlocked.Increment(ref liveLeaks);
                return true;
            }, IntPtr.Zero);
        }
        Assert.Equal(0, liveLeaks);
        Assert.Equal(0, LeakCount);
    }

    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr obj, int index, StringBuilder info, int length, out int needed);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
}
