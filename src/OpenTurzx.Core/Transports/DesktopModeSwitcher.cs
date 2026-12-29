// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.Threading;

namespace OpenTurzx.Core.Transports;

public enum DesktopSwitchResult
{
    Ok,
    DriverMissing,
    Failed,
    ReturnFailed,
}

/// <summary>DM-07: orchestrates monitor <-> desktop mode switches with rescan and retry.</summary>
public sealed class DesktopModeSwitcher
{
    private readonly DesktopModeDriver _driver;

    public DesktopModeSwitcher(DesktopModeDriver driver)
    {
        _driver = driver;
    }

    public DesktopSwitchResult SwitchToDesktop(
        string serial,
        Func<bool> sendOp150,
        Func<bool> isHidPresent,
        Action<int>? delayMs = null,
        int maxPolls = 20,
        int pollIntervalMs = 500)
    {
        if (!_driver.IsDriverPresent())
        {
            Trace.WriteLine($"[DesktopModeSwitcher] SwitchToDesktop({serial}): driver missing");
            return DesktopSwitchResult.DriverMissing;
        }

        bool sent;
        try { sent = sendOp150(); }
        catch (Exception ex)
        {
            Trace.WriteLine($"[DesktopModeSwitcher] SwitchToDesktop({serial}) op150 threw: {ex.Message}");
            return DesktopSwitchResult.Failed;
        }
        if (!sent)
        {
            Trace.WriteLine($"[DesktopModeSwitcher] SwitchToDesktop({serial}): op150 failed");
            return DesktopSwitchResult.Failed;
        }

        var wait = delayMs ?? Thread.Sleep;
        for (int i = 0; i < maxPolls; i++)
        {
            wait(pollIntervalMs);
            if (isHidPresent())
            {
                Trace.WriteLine($"[DesktopModeSwitcher] SwitchToDesktop({serial}): HID present on poll {i + 1}");
                return DesktopSwitchResult.Ok;
            }
        }

        Trace.WriteLine($"[DesktopModeSwitcher] SwitchToDesktop({serial}): HID rescan timeout");
        return DesktopSwitchResult.Failed;
    }

    public DesktopSwitchResult SwitchToMonitor(
        string serial,
        Func<bool> sendHid5f3759df,
        Func<bool> isComPresent,
        Action<int>? delayMs = null,
        int maxPolls = 50,
        int pollIntervalMs = 500)
    {
        // Works without display driver (HID only); retry once on transient failure.
        bool sent = TrySend(sendHid5f3759df, serial, 1) || TrySend(sendHid5f3759df, serial, 2);
        if (!sent)
        {
            Trace.WriteLine($"[DesktopModeSwitcher] SwitchToMonitor({serial}): HID send failed after retry");
            return DesktopSwitchResult.ReturnFailed;
        }

        var wait = delayMs ?? Thread.Sleep;
        for (int i = 0; i < maxPolls; i++)
        {
            wait(pollIntervalMs);
            if (isComPresent())
            {
                Trace.WriteLine($"[DesktopModeSwitcher] SwitchToMonitor({serial}): COM present on poll {i + 1}");
                return DesktopSwitchResult.Ok;
            }
        }

        Trace.WriteLine($"[DesktopModeSwitcher] SwitchToMonitor({serial}): COM rescan timeout");
        return DesktopSwitchResult.ReturnFailed;
    }

    private static bool TrySend(Func<bool> send, string serial, int attempt)
    {
        try { return send(); }
        catch (Exception ex)
        {
            Trace.WriteLine($"[DesktopModeSwitcher] SwitchToMonitor({serial}) attempt {attempt} threw: {ex.Message}");
            return false;
        }
    }
}
