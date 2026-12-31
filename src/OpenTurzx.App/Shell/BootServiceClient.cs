// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Service;

namespace OpenTurzx.App.Shell;

// Thin zero-throw Named Pipe client for OpenTURZX.BootService (Variant 2 pre-logon / lock-screen service).
// When OpenTURZX.BootService is not installed (portable mode without Autostart), all calls return in < 1 ms.
internal static class BootServiceClient
{
    private const int PipeTimeoutMs = 400;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, [Out] char[] pvInfo, uint nLength, out uint lpnLengthNeeded);

    // Detects whether the current session is locked (including Windows 11 ARSO pre-logon sign-in behind lock screen).
    // When locked, the active input desktop is "Winlogon" (inaccessible or non-"Default").
    public static bool IsWorkstationLocked()
    {
        try
        {
            const uint DesktopReadObjects = 0x0001u;
            const int UoiName = 2;
            IntPtr hDesk = OpenInputDesktop(0, false, DesktopReadObjects);
            if (hDesk == IntPtr.Zero) return true;
            try
            {
                var buf = new char[128];
                if (!GetUserObjectInformationW(hDesk, UoiName, buf, (uint)(buf.Length * 2), out uint needed) || needed == 0)
                    return false;
                int chars = (int)Math.Min(buf.Length, needed / 2);
                string name = new string(buf, 0, chars).TrimEnd('\0');
                return !string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(hDesk); }
        }
        catch { return false; }
    }

    private static string? CurrentUserSid()
    {
        try { return WindowsIdentity.GetCurrent().User?.Value; }
        catch { return null; }
    }

    public static bool IsServiceAvailable() => Send(new BootServiceRequest("status"))?.Ok == true;

    public static bool Claim()
    {
        var resp = Send(new BootServiceRequest(
            "claim",
            Pid: Environment.ProcessId,
            UserSid: CurrentUserSid(),
            AppPath: Environment.ProcessPath));
        return resp?.Ok == true;
    }

    public static void Release(string mode)
    {
        Send(new BootServiceRequest("release", Pid: Environment.ProcessId, Mode: mode));
    }

    // A freshly installed service starts in Standby and would contend for the COM port
    // the app already holds, so claim the panel again while the service comes up.
    internal static bool ReclaimAfterInstall(Func<bool> claim, Func<bool> isLocked, Action<int> sleep)
    {
        const int Tries = 20;
        for (int i = 0; i < Tries; i++)
        {
            if (i > 0) sleep(500);
            if (isLocked()) return false;
            if (claim()) return true;
        }
        return false;
    }

    public static void SyncDisplayAsync(int? rotation = null, int? brightness = null, string? language = null, bool? use12Hour = null)
    {
        _ = Task.Run(() =>
        {
            Send(new BootServiceRequest(
                "update",
                Pid: Environment.ProcessId,
                RotationDegrees: rotation,
                Brightness: brightness,
                Language: language,
                Use12Hour: use12Hour));
        });
    }

    // Reads the primary saved device's brightness and rotation from devices.json so BootService
    // always inherits the user's configured brightness (e.g. 3%) and rotation even before sliders are touched.
    public static (int Rotation, int Brightness) ReadSavedDisplaySettings(string? settingsDir)
    {
        try
        {
            string dir = string.IsNullOrWhiteSpace(settingsDir) ? ShellPaths.DefaultSettingsDir() : settingsDir;
            string path = Path.Combine(dir, "devices.json");
            if (!File.Exists(path)) return (0, 100);
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("devices", out var devs) && devs.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                foreach (var prop in devs.EnumerateObject())
                {
                    int rot = prop.Value.TryGetProperty("rotation", out var rEl) && rEl.TryGetInt32(out int rv) ? rv : 0;
                    int br = prop.Value.TryGetProperty("brightness", out var bEl) && bEl.TryGetInt32(out int bv) ? bv : 100;
                    return (rot, Math.Clamp(br, 0, 100));
                }
            }
        }
        catch { }
        return (0, 100);
    }

    // Tied directly to the existing Autostart toggle (no separate setting).
    // Graceful fallback: if UAC is declined or user is not an admin, regular LogonTrigger Autostart still succeeds.
    public static void SyncAutostart(bool enabled, string appExePath, int rotation = 0, int brightness = 100, string language = "en", bool use12Hour = false)
    {
        string? sid = CurrentUserSid();
        if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(appExePath)) return;

        if (enabled)
        {
            // If service is already running (e.g. installed by another user), register this user with zero UAC.
            var resp = Send(new BootServiceRequest(
                "update",
                Pid: Environment.ProcessId,
                UserSid: sid,
                AppPath: appExePath,
                RotationDegrees: rotation,
                Brightness: brightness,
                Language: language,
                Use12Hour: use12Hour,
                AutostartEnabled: true));
            if (resp?.Ok == true) return;

            string? svcExe = FindBundledBootServiceExe(appExePath);
            if (svcExe is null) return;
            string args = $"--install --user-sid \"{sid}\" --app-path \"{appExePath}\" --rotation {rotation} --brightness {brightness} --lang \"{language}\" --12h {(use12Hour ? 1 : 0)}";
            TryRunElevated(svcExe, args);
            _ = Task.Run(() =>
            {
                try { ReclaimAfterInstall(Claim, IsWorkstationLocked, Thread.Sleep); }
                catch (Exception ex) { Debug.WriteLine($"BootService re-claim failed: {ex.Message}"); }
            });
        }
        else
        {
            // Ask running service to unregister this user (and self-uninstall as SYSTEM if last user — zero UAC).
            var resp = Send(new BootServiceRequest("update", Pid: Environment.ProcessId, UserSid: sid, AutostartEnabled: false));
            if (resp?.Ok == true) return;

            // Service not running: if installed in ProgramData or bundled, best-effort elevated uninstall.
            string installed = BootDisplayConfigStore.DefaultServiceExePath();
            string? svcExe = File.Exists(installed) ? installed : FindBundledBootServiceExe(appExePath);
            if (svcExe is not null && File.Exists(installed))
                TryRunElevated(svcExe, $"--uninstall --user-sid \"{sid}\"");
        }
    }

    private static string? FindBundledBootServiceExe(string appExePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(appExePath);
            if (string.IsNullOrEmpty(dir)) return null;
            string candidate = Path.Combine(dir, "OpenTURZX.BootService.exe");
            return File.Exists(candidate) ? candidate : null;
        }
        catch { return null; }
    }

    private static void TryRunElevated(string exePath, string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exePath, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            p?.WaitForExit(15_000);
        }
        catch
        {
            // User declined UAC or no admin rights -> graceful fallback (LogonTrigger Autostart still works).
        }
    }

    private static BootServiceResponse? Send(BootServiceRequest request)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", BootServiceProtocol.PipeName, PipeDirection.InOut, PipeOptions.None);
            client.Connect(PipeTimeoutMs);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 4096, leaveOpen: true);
            writer.WriteLine(BootServiceProtocol.Serialize(request));
            string? line = reader.ReadLine();
            return string.IsNullOrWhiteSpace(line) ? null : BootServiceProtocol.Deserialize<BootServiceResponse>(line);
        }
        catch
        {
            return null;
        }
    }
}
