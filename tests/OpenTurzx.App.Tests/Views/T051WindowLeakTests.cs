// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T051 RED: test windows must never be visible on any monitor, neither while a WPF Popup is open nor after the
// session is disposed (L1), nor while the production MainWindowHost is composed/shown (L2).
// Own EnumWindows sampler (1 ms) that works on any desktop (hidden or input); probe OnScreenWindowProbe is untouched.
[Collection("Views")]
[Trait("Category", "Views/T051")]
public sealed class T051WindowLeakTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t051", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // L1: the real SysInfo filter popup (S25dPickerViewTests flow, opened via UIA Invoke) left open at UiSession.Dispose
    // must not surface on a monitor (S25dPickerViewTests leaks a 329x163/253 HwndWrapper at 0,0).
    // Reuses the private S25d fixture helpers by reflection so the exact production popup is exercised.
    [Theory]
    [InlineData("Storage")]
    [InlineData("Fans")]
    public void SysInfoFilterPopup_LeftOpenAtSessionDispose_NeverVisibleOnMonitor(string card)
    {
        using var sampler = new OwnWindowSampler();
        var ui = new UiSession();
        try
        {
            var t = typeof(S25dPickerViewTests);
            const System.Reflection.BindingFlags bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var src = t.GetMethod("Fixture", bf)!.Invoke(null, new object[] { 3, 2, true })!;
            var page = t.GetMethod("ShowPage", bf)!.Invoke(null, new[] { ui, src, OpenTurzx.App.Shell.ThemeMode.Light })!;
            var window = (Window)page.GetType().GetField("Item1")!.GetValue(page)!;
            var clicked = (bool)ui.Invoke(() => t.GetMethod("ClickButton", bf)!.Invoke(null, new object[] { window, "SysInfo.Filter." + card })!);
            Assert.True(clicked, "SysInfo.Filter." + card + " not invokable");
            if (card == "Storage")
                foreach (var disk in new[] { "disk:1A2B3C4D", "disk:2B3C4D5E", "disk:3C4D5E6F" })
                    Assert.True((bool)ui.Invoke(() => t.GetMethod("ToggleItem", bf)!.Invoke(null, new object[] { window, "SysInfo.FilterItem." + disk })!), "item " + disk);
            // no settle delay on purpose: S25d tests dispose right after the last UIA call (popup HWND may still be pending)
        }
        finally
        {
            ui.Dispose();
        }
        Thread.Sleep(150); // sample the aftermath of Dispose too
        sampler.Stop();

        Assert.True(sampler.Passes > 10, $"sampler ran only {sampler.Passes} passes (vacuous)");
        Assert.True(sampler.OwnWindowSamples > 0, "no own-PID window was ever sampled (vacuous)");
        Assert.True(sampler.Leaks.IsEmpty, "visible on-monitor own window(s): " + string.Join("; ", sampler.Leaks.Values));
    }

    // L2: production composition (MainWindowHost.Compose/Show, as S08ScopeUnitsE2ERedTests) must not show a 1x1 Static at 0,0.
    [Fact]
    public void MainWindowHost_ComposeAndShow_NeverVisibleOnMonitor()
    {
        var settings = Path.Combine(_dir, "settings");
        Directory.CreateDirectory(settings);
        File.WriteAllText(Path.Combine(settings, "settings.json"), """{"schemaVersion":1}""");

        using var sampler = new OwnWindowSampler();
        // T1599: Show() posts to the Application's thread, so the session must be that thread.
        using (var ui = UiSession.OnApplicationThread())
        {
            var host = MainWindowHost.Compose(settings, "en", noActivate: true, autostart: null, devices: null, useRealLibrary: false);
            var shown = ui.Invoke(() =>
            {
                host.Show();
                return typeof(MainWindowHost).GetField("_window", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(host) as Window;
            });
            Assert.NotNull(shown);
            Thread.Sleep(200);
            ui.Invoke(() => { host.Hide(); return 0; }); // the shared session does not hide untracked windows
        }
        Thread.Sleep(100);
        sampler.Stop();

        Assert.True(sampler.Passes > 10, $"sampler ran only {sampler.Passes} passes (vacuous)");
        Assert.True(sampler.Leaks.IsEmpty, "visible on-monitor own window(s): " + string.Join("; ", sampler.Leaks.Values));
    }

    // Positive control: a real visible own-PID window (not on the allowlist) must still be reported as a leak.
    [Fact]
    public void Sampler_StillFlagsRealVisibleOwnWindow()
    {
        using var sampler = new OwnWindowSampler(onMonitorOnly: false); // control window is off-screen, so count off-monitor too
        IntPtr hwnd = IntPtr.Zero;
        var t = new Thread(() =>
        {
            try
            {
                // Off-screen (-32000) so the visible control never appears on the user's monitor.
                hwnd = CreateWindowEx(0x08000080 /*WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW*/, "Static", "T051-control", 0x10000000 /*WS_VISIBLE*/, -32000, -32000, 50, 50, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                SpinWait.SpinUntil(() => sampler.Leaks.ContainsKey(hwnd), 2000);
            }
            finally
            {
                if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
            }
        });
        t.Start();
        t.Join(5000);
        sampler.Stop();
        Assert.NotEqual(IntPtr.Zero, hwnd);
        Assert.True(sampler.Leaks.ContainsKey(hwnd), "real visible own window was not flagged");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);

    private sealed class OwnWindowSampler : IDisposable
    {
        private readonly uint _pid = (uint)Environment.ProcessId;
        private readonly Thread _thread;
        private volatile bool _stop;
        private int _passes, _own;
        public ConcurrentDictionary<IntPtr, string> Leaks { get; } = new();
        public int Passes => Volatile.Read(ref _passes);
        public int OwnWindowSamples => Volatile.Read(ref _own);

        private readonly bool _onMonitorOnly;

        public OwnWindowSampler(bool onMonitorOnly = true)
        {
            _onMonitorOnly = onMonitorOnly;
            _thread = new Thread(Run) { IsBackground = true, Name = "T051-sampler" };
            _thread.Start();
            SpinWait.SpinUntil(() => Passes > 0, 2000);
        }

        public void Stop()
        {
            _stop = true;
            _thread.Join(2000);
        }

        public void Dispose() => Stop();

        private void Run()
        {
            while (!_stop)
            {
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out uint pid);
                    if (pid != _pid) return true;
                    Interlocked.Increment(ref _own);
                    if (!IsWindowVisible(h) || !GetWindowRect(h, out RECT r)) return true;
                    if (r.Right - r.Left <= 0 || r.Bottom - r.Top <= 0 || (_onMonitorOnly && MonitorFromRect(ref r, 0) == IntPtr.Zero)) return true;
                    var cls = new StringBuilder(256);
                    GetClassName(h, cls, cls.Capacity);
                    // Windows' UAC input-indicator DLL is injected into testhost and owns windows in this PID (environmental, not app code).
                    // Exact class-name allowlist only; every other own-PID window still counts as a leak.
                    if (cls.ToString() is "UAC Input Indicator" or "UAC_InputIndicatorOverlayWnd") return true;
                    Leaks.TryAdd(h, $"hwnd=0x{h.ToInt64():X} class={cls} rect=({r.Left},{r.Top})-({r.Right},{r.Bottom})");
                    return true;
                }, IntPtr.Zero);
                Interlocked.Increment(ref _passes);
                Thread.Sleep(1);
            }
        }
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
}
