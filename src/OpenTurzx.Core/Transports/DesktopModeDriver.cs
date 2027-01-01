// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace OpenTurzx.Core.Transports;

public enum DriverInstallResult
{
    Ok,
    UacDeclined,
    Failed,
}

/// <summary>DM-06: probes and installs the bundled TURZX display driver via elevated pnputil.</summary>
public sealed class DesktopModeDriver
{
    private readonly Func<bool> _pnpProbe;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string, int> _runElevated;

    public DesktopModeDriver(
        Func<bool>? pnpProbe = null,
        Func<string, bool>? fileExists = null,
        Func<string, string, int>? runElevated = null)
    {
        _pnpProbe = pnpProbe ?? DefaultPnpProbe;
        _fileExists = fileExists ?? File.Exists;
        _runElevated = runElevated ?? DefaultRunElevated;
    }

    public bool IsDriverPresent()
    {
        try
        {
            if (_pnpProbe())
            {
                Trace.WriteLine("[DesktopModeDriver] IsDriverPresent: PnP device OK");
                return true;
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[DesktopModeDriver] IsDriverPresent PnP probe threw: {ex.Message}");
        }

        try
        {
            var sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var dll = Path.Combine(sys32, "drivers", "TURZX_display_driver.dll");
            if (_fileExists(dll))
            {
                Trace.WriteLine($"[DesktopModeDriver] IsDriverPresent: found {dll}");
                return true;
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[DesktopModeDriver] IsDriverPresent file probe threw: {ex.Message}");
        }

        Trace.WriteLine("[DesktopModeDriver] IsDriverPresent: absent");
        return false;
    }

    public DriverInstallResult InstallDriver(string infPath)
    {
        if (string.IsNullOrWhiteSpace(infPath) || !_fileExists(infPath))
        {
            Trace.WriteLine($"[DesktopModeDriver] InstallDriver: missing inf '{infPath}'");
            return DriverInstallResult.Failed;
        }

        try
        {
            var args = $"/add-driver \"{infPath}\" /install";
            int exitCode = _runElevated("pnputil.exe", args);
            Trace.WriteLine($"[DesktopModeDriver] pnputil exit={exitCode}");
            return exitCode is 0 or 3010 ? DriverInstallResult.Ok : DriverInstallResult.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Trace.WriteLine("[DesktopModeDriver] InstallDriver: UAC declined (1223)");
            return DriverInstallResult.UacDeclined;
        }
        catch (OperationCanceledException)
        {
            Trace.WriteLine("[DesktopModeDriver] InstallDriver: UAC cancelled");
            return DriverInstallResult.UacDeclined;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[DesktopModeDriver] InstallDriver failed: {ex.Message}");
            return DriverInstallResult.Failed;
        }
    }

    private static bool DefaultPnpProbe()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var usb = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (usb is null) return false;
        foreach (var name in usb.GetSubKeyNames())
        {
            if (name.Contains("VID_1A86", StringComparison.OrdinalIgnoreCase) &&
                name.Contains("PID_AD11", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static int DefaultRunElevated(string fileName, string args)
    {
        var psi = new ProcessStartInfo(fileName, args)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start pnputil");
        proc.WaitForExit();
        return proc.ExitCode;
    }
}
