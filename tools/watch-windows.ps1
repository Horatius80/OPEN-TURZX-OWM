# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) Open-TURZX-OWM contributors
# System-wide top-level window-show watcher (out-of-proc WinEvent hook, EVENT_OBJECT_SHOW) for flicker hunts.
# Logs CSV: time,hwnd,pid,process,class,title,rect,onScreen,visible,event (rect read in-callback; loop waits on messages, no 10ms lag). Stops when -StopFile exists or after -Seconds.
# Passive: no focus/input APIs.
param([Parameter(Mandatory)][string]$Out, [string]$StopFile = '', [int]$Seconds = 1200)
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class WinWatch {
  delegate void WinEventProc(IntPtr h, uint ev, IntPtr hwnd, int idObj, int idChild, uint thr, uint ms);
  delegate bool MonProc(IntPtr m, IntPtr dc, ref RECT r, IntPtr d);
  [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
  [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public int x, y; }
  [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint a, uint b, IntPtr mod, WinEventProc p, uint pid, uint tid, uint flags);
  [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
  [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint a, uint b, uint rm);
  [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
  [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
  [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjects(uint n, IntPtr p, bool all, uint ms, uint mask);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonProc p, IntPtr d);
  static StreamWriter w; static WinEventProc cb; static List<RECT> mons = new List<RECT>();
  static void Refresh() { var l = new List<RECT>(); EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr dc, ref RECT r, IntPtr d) => { l.Add(r); return true; }, IntPtr.Zero); mons = l; }
  static string Esc(string s) { return "\"" + (s ?? "").Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\""; }
  static void OnEv(IntPtr h, uint ev, IntPtr hwnd, int idObj, int idChild, uint thr, uint ms) {
    try {
      if (idObj != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
      if (GetAncestor(hwnd, 1) != GetAncestor(IntPtr.Zero, 1) && GetAncestor(hwnd, 1) != IntPtr.Zero) { }
      IntPtr parent = GetAncestor(hwnd, 1);
      if (parent != IntPtr.Zero && parent != GetDesktop()) return;
      RECT r; GetWindowRect(hwnd, out r);
      uint pid; GetWindowThreadProcessId(hwnd, out pid);
      string pn = ""; try { pn = Process.GetProcessById((int)pid).ProcessName; } catch { }
      // foreground: all processes; uncloak/location: only testhost (noise filter)
      if ((ev == 0x8018 || ev == 0x800B) && !pn.StartsWith("testhost", StringComparison.OrdinalIgnoreCase)) return;
      string evn = ev == 0x0003 ? "FOREGROUND" : ev == 0x8018 ? "UNCLOAKED" : ev == 0x800B ? "LOCATIONCHANGE" : "SHOW";
      var c = new StringBuilder(256); GetClassName(hwnd, c, 256);
      var t = new StringBuilder(256); GetWindowText(hwnd, t, 256);
      bool on = false; foreach (var m in mons) if (r.L < m.R && r.R > m.L && r.T < m.B && r.B > m.T && r.R > r.L && r.B > r.T) on = true;
      bool vis = IsWindowVisible(hwnd);
      w.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + "," + hwnd.ToInt64() + "," + pid + "," + Esc(pn) + "," + Esc(c.ToString()) + "," + Esc(t.ToString()) + "," + Esc(r.L + " " + r.T + " " + r.R + " " + r.B) + "," + on + "," + vis + "," + evn);
    } catch { }
  }
  [DllImport("user32.dll", EntryPoint = "GetDesktopWindow")] static extern IntPtr GetDesktop();
  public static void Run(string outPath, string stopFile, int seconds) {
    w = new StreamWriter(new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
    w.WriteLine("time,hwnd,pid,process,class,title,rect,onScreen,visible,event");
    Refresh(); cb = OnEv;
    IntPtr hook = SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, cb, 0, 0, 0);
    if (hook == IntPtr.Zero) throw new Exception("SetWinEventHook failed");
    IntPtr h2 = SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, cb, 0, 0, 0), h3 = SetWinEventHook(0x8018, 0x8018, IntPtr.Zero, cb, 0, 0, 0), h4 = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, cb, 0, 0, 0);
    var end = DateTime.UtcNow.AddSeconds(seconds); int n = 0;
    while (DateTime.UtcNow < end && !(stopFile != "" && File.Exists(stopFile))) {
      MSG m; while (PeekMessage(out m, IntPtr.Zero, 0, 0, 1)) { TranslateMessage(ref m); DispatchMessage(ref m); }
      MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 200, 0x04FF); if (++n % 500 == 0) Refresh();
    }
    UnhookWinEvent(hook); UnhookWinEvent(h2); UnhookWinEvent(h3); UnhookWinEvent(h4); w.Dispose();
  }
}
'@
[WinWatch]::Run($Out, $StopFile, $Seconds)
