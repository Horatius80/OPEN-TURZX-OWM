// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Service;

namespace OpenTurzx.App.Shell;

// Everything a renewal of the installed service program touches. There are no default values, so a caller that
// forgets one cannot reach the real service by accident.
internal sealed record ServiceRenewal(
    string InstalledExe,
    Func<string, bool> Exists,
    Func<string, string> Hash,
    Func<string, Version?> FileVersion,
    Func<string, string, bool> Install,
    Action Reclaim);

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
    public static bool IsWorkstationLocked() => IsLockedDesktop(InputDesktopName);

    // Only a desktop named "Default" is unlocked; a query that fails or throws counts as locked.
    internal static bool IsLockedDesktop(Func<string?> desktopName)
    {
        try { return !string.Equals(desktopName(), "Default", StringComparison.OrdinalIgnoreCase); }
        catch { return true; }
    }

    private static string? InputDesktopName()
    {
        const uint DesktopReadObjects = 0x0001u;
        const int UoiName = 2;
        IntPtr hDesk = OpenInputDesktop(0, false, DesktopReadObjects);
        if (hDesk == IntPtr.Zero) return null;
        try
        {
            var buf = new char[128];
            if (!GetUserObjectInformationW(hDesk, UoiName, buf, (uint)(buf.Length * 2), out uint needed) || needed == 0)
                return null;
            int chars = (int)Math.Min(buf.Length, needed / 2);
            return new string(buf, 0, chars).TrimEnd('\0');
        }
        finally { CloseDesktop(hDesk); }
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
    public static bool SyncAutostart(bool enabled, string appExePath, int rotation = 0, int brightness = 100, string language = "en", bool use12Hour = false,
        Func<BootServiceRequest, BootServiceResponse?>? send = null, ServiceRenewal? renewal = null)
    {
        string? sid = CurrentUserSid();
        if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(appExePath)) return false;

        if (enabled)
        {
            renewal ??= WindowsRenewal();
            // If service is already running (e.g. installed by another user), register this user with zero UAC.
            var request = new BootServiceRequest(
                "update",
                Pid: Environment.ProcessId,
                UserSid: sid,
                AppPath: appExePath,
                RotationDegrees: rotation,
                Brightness: brightness,
                Language: language,
                Use12Hour: use12Hour,
                AutostartEnabled: true);
            var resp = send is null ? Send(request) : send(request);
            if (resp?.Ok == true)
            {
                // The registration already succeeded, so a failed renewal does not change the result.
                RenewWhenNewer(appExePath, renewal);
                return true;
            }

            string? svcExe = FindBundledBootServiceExe(appExePath, renewal.Exists);
            if (svcExe is null) return false;
            string args = $"--install --user-sid \"{sid}\" --app-path \"{appExePath}\" --rotation {rotation} --brightness {brightness} --lang \"{language}\" --12h {(use12Hour ? 1 : 0)}";
            bool installedOk = renewal.Install(svcExe, args);
            renewal.Reclaim();
            return installedOk;
        }
        else
        {
            // Ask running service to unregister this user (and self-uninstall as SYSTEM if last user — zero UAC).
            var resp = Send(new BootServiceRequest("update", Pid: Environment.ProcessId, UserSid: sid, AutostartEnabled: false));
            if (resp?.Ok == true) return true;

            // Service not running: if installed in ProgramData or bundled, best-effort elevated uninstall.
            string installed = BootDisplayConfigStore.DefaultServiceExePath();
            string? svcExe = File.Exists(installed) ? installed : FindBundledBootServiceExe(appExePath);
            if (svcExe is not null && File.Exists(installed))
                return TryRunElevated(svcExe, $"--uninstall --user-sid \"{sid}\"");
            return true;
        }
    }

    private static ServiceRenewal WindowsRenewal() => new(
        BootDisplayConfigStore.DefaultServiceExePath(),
        File.Exists,
        path =>
        {
            // The service may be running from this file, so other handles on it must stay allowed.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(file));
        },
        ReadFileVersion,
        (exe, args) => TryRunElevated(exe, args),
        ReclaimInBackground);

    // Null when the file carries no version or cannot be read.
    private static Version? ReadFileVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return string.IsNullOrEmpty(info.FileVersion)
                ? null
                : new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"BootService version could not be read: {ex.GetType().Name}");
            return null;
        }
    }

    private static void ReclaimInBackground()
    {
        _ = Task.Run(() =>
        {
            try { ReclaimAfterInstall(Claim, IsWorkstationLocked, Thread.Sleep); }
            catch (Exception ex) { Trace.TraceWarning($"BootService re-claim failed: {ex.GetType().Name}"); }
        });
    }

    // Replaces an installed service program that differs from the bundled one, but never with an older copy.
    // Read errors reach the caller.
    internal static void RenewAfterUpdate(string appExePath, ServiceRenewal? renewal = null)
    {
        renewal ??= WindowsRenewal();
        if (!renewal.Exists(renewal.InstalledExe)) return;
        if (FindBundledBootServiceExe(appExePath, renewal.Exists) is not { } bundled) return;
        if (string.Equals(renewal.Hash(bundled), renewal.Hash(renewal.InstalledExe), StringComparison.OrdinalIgnoreCase)) return;
        if (renewal.FileVersion(bundled) is { } offered
            && renewal.FileVersion(renewal.InstalledExe) is { } current
            && offered < current) return;

        // Without display arguments the service keeps its saved settings. A failed install may still have
        // restarted the service, so the display is claimed again either way.
        renewal.Install(bundled, "--install");
        renewal.Reclaim();
    }

    // Renews a running service only when both versions are known and the bundled one is higher.
    private static void RenewWhenNewer(string appExePath, ServiceRenewal renewal)
    {
        try
        {
            if (!renewal.Exists(renewal.InstalledExe)) return;
            if (FindBundledBootServiceExe(appExePath, renewal.Exists) is not { } bundled) return;
            if (renewal.FileVersion(bundled) is not { } offered
                || renewal.FileVersion(renewal.InstalledExe) is not { } current
                || offered <= current) return;
            renewal.Install(bundled, "--install");
            renewal.Reclaim();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"BootService renewal failed: {ex.GetType().Name}");
        }
    }

    private static string? FindBundledBootServiceExe(string appExePath, Func<string, bool>? exists = null)
    {
        try
        {
            string? dir = Path.GetDirectoryName(appExePath);
            if (string.IsNullOrEmpty(dir)) return null;
            string candidate = Path.Combine(dir, "OpenTURZX.BootService.exe");
            return (exists ?? File.Exists)(candidate) ? candidate : null;
        }
        catch { return null; }
    }

    // False when the elevated run fails or UAC is cancelled; regular LogonTrigger Autostart still works.
    internal static bool TryRunElevated(string exePath, string arguments, Func<ProcessStartInfo, int?>? run = null)
    {
        try
        {
            int? exit = (run ?? RunAndWait)(new ProcessStartInfo(exePath, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (exit == 0) return true;
            Trace.TraceWarning($"BootService elevated run failed, exit {exit}");
            return false;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"BootService elevated run failed: {ex.GetType().Name}");
            return false;
        }
    }

    // Null when there is no process handle or it is still running after the wait.
    private static int? RunAndWait(ProcessStartInfo info)
    {
        using var p = Process.Start(info);
        return p is not null && p.WaitForExit(60_000) ? p.ExitCode : null;
    }

    private const int SendTimeoutMs = 2000;

    private static BootServiceResponse? Send(BootServiceRequest request, string? pipeName = null)
    {
        string name = string.IsNullOrWhiteSpace(pipeName) ? BootServiceProtocol.PipeName : pipeName;
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation, HandleInheritability.None);
            client.Connect(PipeTimeoutMs);
            // One overall limit for write + read: a silent service must not hang the app.
            var sw = Stopwatch.StartNew();
            // No StreamWriter: its Dispose would flush synchronously and block again after a cancelled write.
            byte[] payload = new UTF8Encoding(false).GetBytes(BootServiceProtocol.Serialize(request) + Environment.NewLine);
            using var writeLimit = new CancellationTokenSource(SendTimeoutMs);
            client.WriteAsync(payload.AsMemory(), writeLimit.Token).AsTask().GetAwaiter().GetResult();
            int remaining = SendTimeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0) return null;
            string? line = BootServiceProtocol.ReadLineLimited(client, 8192, TimeSpan.FromMilliseconds(remaining));
            return string.IsNullOrWhiteSpace(line) ? null : BootServiceProtocol.Deserialize<BootServiceResponse>(line);
        }
        catch
        {
            return null;
        }
    }

    internal static BootServiceResponse? SendForTest(BootServiceRequest request, string pipeName) => Send(request, pipeName);
}
