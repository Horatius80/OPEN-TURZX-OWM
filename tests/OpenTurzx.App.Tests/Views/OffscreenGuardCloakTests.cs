// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// FLASH RED (2026-11-19, docs/work-notes/flash-rootcause-2026-11-19.md): guarded test windows must be DWM-cloaked
// before they become visible, so a window shown at -32000 never flashes mid-screen on the user's desktop.
// Tier-1 harness: guarded STA thread, off-screen non-activating window. No input emulation, no screen capture.
[Collection("Views")]
public class OffscreenGuardCloakTests
{
    private const uint DWMWA_CLOAKED = 14;

    [Fact]
    public void OffscreenGuard_ShownWindow_IsDwmCloaked()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new Window
        {
            Title = "OffscreenGuardCloakProbe",
            Width = 200,
            Height = 120,
        });

        try
        {
            var (hr, cloaked) = ui.Invoke(() =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                var hrResult = DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int value, sizeof(int));
                return (hrResult, value);
            });

            Assert.Equal(0, hr);
            Assert.NotEqual(0, cloaked);
        }
        finally
        {
            ui.Invoke(() =>
            {
                window.Close();
                return true;
            });
        }
    }

    // FOCUS RED (2026-11-19, flash root cause): opening a ComboBox popup via UIA ExpandCollapse (as DevicePageS18Tests.Expand does)
    // must never move the foreground to this test process. Guarded window + popup stay off-screen and non-activating.
    [Fact]
    public void OffscreenGuard_ComboExpand_DoesNotTakeForeground()
    {
        var fgBefore = GetForegroundWindow();
        GetWindowThreadProcessId(fgBefore, out uint pidBefore);
        Assert.False(
            fgBefore != IntPtr.Zero && pidBefore == (uint)Environment.ProcessId,
            $"precondition not met: this test process already owns the foreground (hwnd {fgBefore}); focus another app and rerun");

        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new Window
        {
            Title = "OffscreenGuardFocusProbe",
            Width = 200,
            Height = 120,
            Content = new ComboBox { Name = "ProbeCombo", Width = 160, ItemsSource = new[] { "One", "Two" } },
        });

        try
        {
            ui.Invoke(() =>
            {
                var combo = (ComboBox)window.Content;
                combo.ApplyTemplate();
                window.UpdateLayout();
                var provider = UIElementAutomationPeer.CreatePeerForElement(combo)?
                    .GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider;
                Assert.True(provider is not null, "ComboBox has no ExpandCollapse pattern");
                provider!.Expand();
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return true;
            });

            var (fgAfter, pidAfter) = ui.Invoke(() =>
            {
                var hwnd = GetForegroundWindow();
                GetWindowThreadProcessId(hwnd, out uint pid);
                return (hwnd, pid);
            });

            Assert.True(
                pidAfter != (uint)Environment.ProcessId,
                $"test process took the foreground after ComboBox Expand (fg hwnd {fgAfter}, pid {pidAfter}, before pid {pidBefore})");
        }
        finally
        {
            ui.Invoke(() =>
            {
                window.Close();
                return true;
            });
        }
    }

    // ACTIVATE RED (2026-11-19, flash trace work-notes/watch-s18-2026-11-19.csv): an explicit Window.Activate() on a guarded
    // STA window must not move the foreground to this test process. OffscreenGuard allows HCBT_ACTIVATE by design (line 56),
    // so this test pins the real behaviour instead of assuming it.
    [Fact]
    public void OffscreenGuard_Activate_DoesNotTakeForeground()
    {
        var fgBefore = GetForegroundWindow();
        GetWindowThreadProcessId(fgBefore, out uint pidBefore);
        Assert.False(
            fgBefore != IntPtr.Zero && pidBefore == (uint)Environment.ProcessId,
            $"precondition not met: this test process already owns the foreground (hwnd {fgBefore}); focus another app and rerun");

        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new Window
        {
            Title = "OffscreenGuardActivateProbe",
            Width = 200,
            Height = 120,
        });

        try
        {
            ui.Invoke(() =>
            {
                window.Activate();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return true;
            });

            var (fgAfter, pidAfter) = ui.Invoke(() =>
            {
                var hwnd = GetForegroundWindow();
                GetWindowThreadProcessId(hwnd, out uint pid);
                return (hwnd, pid);
            });

            Assert.True(
                pidAfter != (uint)Environment.ProcessId,
                $"test process took the foreground after Window.Activate() (fg hwnd {fgAfter}, pid {pidAfter}, before pid {pidBefore})");
        }
        finally
        {
            ui.Invoke(() =>
            {
                window.Close();
                return true;
            });
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
