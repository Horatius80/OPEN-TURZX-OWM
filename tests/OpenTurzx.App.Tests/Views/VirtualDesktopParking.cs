// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OpenTurzx.App.Tests.Views;

// Optional test-harness helper (env OPENTURZX_PARK_DESKTOP=1): moves this process's top-level windows to a 2nd
// Windows virtual desktop using only the documented IVirtualDesktopManager. No registry writes, no undocumented COM.
internal static class VirtualDesktopParking
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    [ThreadStatic] private static IVirtualDesktopManager? _mgr;
    [ThreadStatic] private static bool _mgrFailed;
    private static int _initDone;
    private static Guid _target;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, bool> Parked = new();

    public static bool EnvEnabled => Environment.GetEnvironmentVariable("OPENTURZX_PARK_DESKTOP") == "1";

    // n x 16-byte GUIDs; a trailing partial chunk or null input yields only the complete ones.
    public static List<Guid> ParseIds(byte[]? data)
    {
        var list = new List<Guid>();
        if (data is null) return list;
        for (int i = 0; i + 16 <= data.Length; i += 16) list.Add(new Guid(data.AsSpan(i, 16)));
        return list;
    }

    public static Guid? ParseCurrent(byte[]? data) => data is { Length: >= 16 } ? new Guid(data.AsSpan(0, 16)) : null;

    // First desktop that is not the current one; when current is unknown, the 2nd desktop (index 1). Null if none.
    public static Guid? PickTarget(IReadOnlyList<Guid> ids, Guid? current)
    {
        if (ids.Count < 2) return null;
        if (current is null) return ids[1];
        foreach (var g in ids) if (g != current.Value) return g;
        return null;
    }

    private static void Log(string m) => Console.Error.WriteLine("[VirtualDesktopParking] " + m);

    private static bool EnsureInit()
    {
        if (Interlocked.Exchange(ref _initDone, 1) == 1) return _target != Guid.Empty;
        try
        {
            if (!EnvEnabled) { Log("disabled (OPENTURZX_PARK_DESKTOP != 1): no-op"); return false; }
            using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
            var t = PickTarget(ParseIds(k?.GetValue("VirtualDesktopIDs") as byte[]), ParseCurrent(k?.GetValue("CurrentVirtualDesktop") as byte[]));
            if (t is null) { Log("no 2nd virtual desktop found: no-op"); return false; }
            _target = t.Value;
            Log("enabled, target desktop " + _target);
            return true;
        }
        catch (Exception e) { Log("init failed: " + e.GetType().Name); return false; }
    }

    // Park a window of this process; safe to call repeatedly and from hooks (never throws).
    public static void Park(IntPtr hwnd)
    {
        try
        {
            if (!EnsureInit() || _mgrFailed || !Parked.TryAdd(hwnd, true)) return;
            _mgr ??= (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a"))!)!;
            int hr = _mgr.MoveWindowToDesktop(hwnd, ref _target);
            if (hr != 0) Log($"MoveWindowToDesktop hr=0x{hr:X8} hwnd=0x{hwnd.ToInt64():X}");
        }
        catch (Exception e) { _mgrFailed = true; Log("park failed: " + e.GetType().Name); }
    }

    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrent);
        [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }
}
