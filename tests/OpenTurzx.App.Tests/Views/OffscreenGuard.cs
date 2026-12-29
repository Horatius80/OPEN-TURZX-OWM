// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Runtime.InteropServices;

namespace OpenTurzx.App.Tests.Views;

// Thread-local WH_CBT + WH_CALLWNDPROC hooks for UI test threads on the normal desktop: every top-level window
// (incl. WPF Popups, tooltips, menus) is created and kept at -32000/-32000, never gets WS_EX_APPWINDOW and never
// activates. Needed because Popups opened on off-screen windows get clamped onto a monitor (flash at 0,0).
internal sealed class OffscreenGuard
{
    private const int WH_CALLWNDPROC = 4, WH_CBT = 5, HCBT_CREATEWND = 3, HCBT_ACTIVATE = 5, WM_WINDOWPOSCHANGING = 0x46;
    private const int Off = -32000;
    private const uint WS_CHILD = 0x40000000, WS_EX_APPWINDOW = 0x40000, SWP_NOMOVE = 2;
    private const int GWL_STYLE = -16;

    [ThreadStatic] private static OffscreenGuard? _current;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    private readonly HookProc _cbt;
    private readonly HookProc _cwp;
    private IntPtr _cbtHook, _cwpHook;

    private OffscreenGuard()
    {
        _cbt = CbtProc;
        _cwp = CwpProc;
    }

    // Idempotent per thread; call on the thread that creates windows.
    public static void Install()
    {
        if (_current is not null) return;
        var g = new OffscreenGuard();
        uint tid = GetCurrentThreadId();
        g._cbtHook = SetWindowsHookEx(WH_CBT, g._cbt, IntPtr.Zero, tid);
        g._cwpHook = SetWindowsHookEx(WH_CALLWNDPROC, g._cwp, IntPtr.Zero, tid);
        _current = g;
    }

    public static void Uninstall()
    {
        var g = _current;
        if (g is null) return;
        if (g._cbtHook != IntPtr.Zero) UnhookWindowsHookEx(g._cbtHook);
        if (g._cwpHook != IntPtr.Zero) UnhookWindowsHookEx(g._cwpHook);
        _current = null;
    }


    private IntPtr CbtProc(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            // Deny activation only when another process owns the foreground (keeps keyboard-focus tests working, never steals focus).
            // OPENTURZX_ALLOW_ACTIVATION=1 (set by tools/test.ps1 pass 2, hidden desktop only) lifts the denial.
            if (code == HCBT_ACTIVATE && Environment.GetEnvironmentVariable("OPENTURZX_ALLOW_ACTIVATION") != "1")
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint fgPid);
                if (fgPid != (uint)Environment.ProcessId) return (IntPtr)1;
            }
            if (code == HCBT_CREATEWND)
            {
                var lpcs = Marshal.ReadIntPtr(lParam); // CBT_CREATEWND.lpcs
                var cs = Marshal.PtrToStructure<CREATESTRUCT>(lpcs);
                if ((cs.style & WS_CHILD) == 0)
                {
                    cs.x = Off;
                    cs.y = Off;
                    cs.dwExStyle &= ~WS_EX_APPWINDOW;
                    Marshal.StructureToPtr(cs, lpcs, false);
                }
            }
        }
        catch { /* never throw into the hook chain */ }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private IntPtr CwpProc(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                var m = Marshal.PtrToStructure<CWPSTRUCT>(lParam);
                if (m.message == 0x47 && (GetWindowLongPtr(m.hwnd, GWL_STYLE).ToInt64() & WS_CHILD) == 0)
                {
                    var done = Marshal.PtrToStructure<WINDOWPOS>(m.lParam);
                    if (done.x != Off || done.y != Off) SetWindowPos(m.hwnd, IntPtr.Zero, Off, Off, 0, 0, 0x1 | 0x4 | 0x10);
                }
                if (m.message == WM_WINDOWPOSCHANGING && (GetWindowLongPtr(m.hwnd, GWL_STYLE).ToInt64() & WS_CHILD) == 0)
                {
                    var wp = Marshal.PtrToStructure<WINDOWPOS>(m.lParam);
                    // Park hook point: first WM_WINDOWPOSCHANGING carrying SWP_SHOWWINDOW = HWND fully created, not yet visible,
                    // so the window never flashes on the user's current desktop (HCBT_CREATEWND is too early: window not finished).
                    if ((wp.flags & 0x40) != 0)
                    {
                        int one = 1; // cloak first: Park alone still lets DWM compose one frame on the user's desktop
                        DwmSetWindowAttribute(m.hwnd, 13 /* DWMWA_CLOAK */, ref one, 4);
                        VirtualDesktopParking.Park(m.hwnd);
                    }
                    if ((wp.flags & SWP_NOMOVE) == 0 && (wp.x != Off || wp.y != Off))
                    {
                        wp.x = Off;
                        wp.y = Off;
                        Marshal.StructureToPtr(wp, m.lParam, false);
                    }
                }
            }
        }
        catch { }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CWPSTRUCT { public IntPtr lParam; public IntPtr wParam; public uint message; public IntPtr hwnd; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CREATESTRUCT
    {
        public IntPtr lpCreateParams, hInstance, hMenu, hwndParent;
        public int cy, cx, y, x;
        public uint style;
        public IntPtr lpszName, lpszClass;
        public uint dwExStyle;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attr, ref int value, int size);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
