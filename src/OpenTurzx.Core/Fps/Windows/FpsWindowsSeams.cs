// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace OpenTurzx.Core.Fps.Windows;

// S13 PL4 thin Windows seams. Anticheat posture (S13 sec 6 / C01): OpenProcess only with the literal 0x1000.
internal static partial class FpsNative
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(IntPtr h);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool QueryFullProcessImageName(IntPtr h, uint flags, [Out] char[] buf, ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetExitCodeProcess(IntPtr h, out uint code);

    [LibraryImport("user32.dll")]
    internal static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(IntPtr hwnd, out Rect r);

    [LibraryImport("user32.dll")]
    internal static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetMonitorInfo(IntPtr mon, ref MonitorInfo mi);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }
}

// pid -> exe file name (QueryFullProcessImageName) and liveness (exit code STILL_ACTIVE).
public sealed class WindowsProcessInfo : IProcessInfo, IProcessAlive
{
    private const int StillActive = 259;

    public string? ExeName(int pid)
    {
        var h = Open(pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buf = new char[1024];
            uint size = (uint)buf.Length;
            if (!FpsNative.QueryFullProcessImageName(h, 0, buf, ref size) || size == 0) return null;
            return Path.GetFileName(new string(buf, 0, (int)size));
        }
        catch
        {
            return null;
        }
        finally
        {
            FpsNative.CloseHandle(h);
        }
    }

    public bool IsAlive(int pid)
    {
        var h = Open(pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            return FpsNative.GetExitCodeProcess(h, out uint code) && code == StillActive;
        }
        catch
        {
            return false;
        }
        finally
        {
            FpsNative.CloseHandle(h);
        }
    }

    private static IntPtr Open(int pid)
    {
        if (pid <= 0) return IntPtr.Zero;
        try
        {
            return FpsNative.OpenProcess(0x1000, false, (uint)pid);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }
}

// QPC milliseconds via Stopwatch (same base as ETW QPC timestamps, S13 PL4).
public sealed class WindowsFpsClock : IFpsClock
{
    public long NowMs => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
}

// Foreground window via user32 only (S13 3.1). Never throws; failures -> pid 0, fraction 0, not fullscreen.
public sealed class WindowsForegroundInfo : IForegroundInfo
{
    private const uint MonitorDefaultToNearest = 2;

    public int ForegroundPid
    {
        get
        {
            try
            {
                var w = FpsNative.GetForegroundWindow();
                if (w == IntPtr.Zero) return 0;
                FpsNative.GetWindowThreadProcessId(w, out uint pid);
                return (int)pid;
            }
            catch
            {
                return 0;
            }
        }
    }

    public double WindowAreaFractionOfMonitor
    {
        get
        {
            try
            {
                var w = FpsNative.GetForegroundWindow();
                if (w == IntPtr.Zero || !FpsNative.GetWindowRect(w, out var r)) return 0.0;
                var m = FpsNative.MonitorFromWindow(w, MonitorDefaultToNearest);
                if (m == IntPtr.Zero) return 0.0;
                var mi = new FpsNative.MonitorInfo { Size = Marshal.SizeOf<FpsNative.MonitorInfo>() };
                if (!FpsNative.GetMonitorInfo(m, ref mi)) return 0.0;
                double ma = (double)(mi.Monitor.Right - mi.Monitor.Left) * (mi.Monitor.Bottom - mi.Monitor.Top);
                if (ma <= 0) return 0.0;
                int iw = Math.Min(r.Right, mi.Monitor.Right) - Math.Max(r.Left, mi.Monitor.Left);
                int ih = Math.Min(r.Bottom, mi.Monitor.Bottom) - Math.Max(r.Top, mi.Monitor.Top);
                if (iw <= 0 || ih <= 0) return 0.0;
                return Math.Clamp((double)iw * ih / ma, 0.0, 1.0);
            }
            catch
            {
                return 0.0;
            }
        }
    }

    public bool IsFullscreen => WindowAreaFractionOfMonitor >= 0.999;
}
