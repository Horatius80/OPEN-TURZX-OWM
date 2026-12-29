// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenTurzx.App;

// Production work-area source: rcWork of the monitor holding the window, converted to DIP with the window's DPI.
internal sealed class Win32WorkAreaProvider(Window window) : IWorkAreaProvider
{
    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32 { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    public Rect WorkArea
    {
        get
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (hwnd == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(hwnd, MonitorDefaultToNearest), ref mi))
            {
                return new Rect(0, 0, double.PositiveInfinity, double.PositiveInfinity);
            }

            var dpi = VisualTreeHelper.GetDpi(window);
            var r = mi.Work;
            return new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY,
                (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY);
        }
    }
}
