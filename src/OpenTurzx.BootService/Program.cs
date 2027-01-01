// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using OpenTurzx.Core.Service;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("OpenTurzx.Core.Tests")]

namespace OpenTurzx.BootService;

internal readonly record struct ScResult(int ExitCode, string Output);

internal static class Program
{
    internal static int Main(string[] args)
    {
        if (HasFlag(args, "--install"))
            return Install(args);
        if (HasFlag(args, "--uninstall"))
            return Uninstall(args);

        var app = new BootServiceApp();
        if (HasFlag(args, "--console"))
        {
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
            Console.WriteLine("OpenTURZX.BootService running in console mode. Ctrl+C to stop.");
            app.Run(cts.Token);
            return 0;
        }

        var host = new WindowsServiceHost(app);
        return host.TryRunAsService() ? 0 : 1;
    }

    private static int Install(string[] args)
    {
        // Lines wait here until the folder is secured and install.log can be written.
        var pending = new List<string>();
        string? logDir = null;
        void Report(string line)
        {
            Console.Error.WriteLine(line);
            if (logDir is null) pending.Add(line);
            else AppendInstallLog(logDir, line);
        }

        try
        {
            string targetExe = BootDisplayConfigStore.DefaultServiceExePath();
            string targetDir = Path.GetDirectoryName(targetExe)!;

            // Prepare deletes the installed binaries, so they cannot be their own install source.
            string? self = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(self) && string.Equals(Path.GetFullPath(self), Path.GetFullPath(targetExe), StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("Run --install from the application folder, not from the installed service.");
                return 2;
            }

            // Stop existing service before replacing binary
            string stopArgs = $"stop {BootServiceProtocol.ServiceName}";
            ScResult stopped = RunSc(stopArgs);
            if (stopped.ExitCode is not (0 or 1060 or 1062))
                LogFailure(Report, stopArgs, stopped);
            WaitUntilStopped(stopped, RunSc, Thread.Sleep);

            if (!new ServiceFolderSecurity().Prepare(targetDir))
            {
                Console.Error.WriteLine($"Cannot secure the service folder: {targetDir}");
                return 2;
            }

            logDir = targetDir;
            foreach (var line in pending) AppendInstallLog(logDir, line);

            if (!string.IsNullOrEmpty(self))
            {
                // Copy exe + any co-located managed/native DLLs needed for self-contained/framework-dependent run
                string srcDir = Path.GetDirectoryName(self)!;
                foreach (var f in Directory.GetFiles(srcDir))
                {
                    string name = Path.GetFileName(f);
                    if (name.StartsWith("OpenTURZX.BootService", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("OpenTurzx.Core", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("System.IO.Ports", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("System.Formats.Nrbf", StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(f, Path.Combine(targetDir, name), overwrite: true);
                    }
                }
            }

            var store = new BootDisplayConfigStore();
            string? userSid = GetArg(args, "--user-sid");
            string? appPath = GetArg(args, "--app-path");
            if (!string.IsNullOrWhiteSpace(userSid) && !string.IsNullOrWhiteSpace(appPath))
                store.UpsertApp(userSid, appPath);

            int? rot = int.TryParse(GetArg(args, "--rotation"), out int r) ? r : null;
            int? br = int.TryParse(GetArg(args, "--brightness"), out int b) ? b : null;
            string? lang = GetArg(args, "--lang");
            bool? h12 = GetArg(args, "--12h") is { } s12 ? s12 == "1" : null;
            if (rot.HasValue || br.HasValue || !string.IsNullOrWhiteSpace(lang) || h12.HasValue)
                store.UpdateDisplay(rot, br, lang, h12);

            return RegisterService(targetExe, RunSc, Report);
        }
        catch (Exception ex)
        {
            Report(ex.Message);
            return 1;
        }
    }

    private static int Uninstall(string[] args)
    {
        var lines = new List<string>();
        void Report(string line)
        {
            Console.Error.WriteLine(line);
            lines.Add(line);
        }

        int code;
        try
        {
            var store = new BootDisplayConfigStore();
            string? userSid = GetArg(args, "--user-sid");
            if (!string.IsNullOrWhiteSpace(userSid))
            {
                var updated = store.RemoveUser(userSid);
                if ((updated.RegisteredApps?.Count ?? 0) > 0 && !HasFlag(args, "--force"))
                    return 0; // Another user still has Autostart enabled.
            }

            string targetDir = Path.GetDirectoryName(BootDisplayConfigStore.DefaultServiceExePath())!;
            code = RemoveService(targetDir, RunSc, Report);
        }
        catch (Exception ex)
        {
            Report(ex.Message);
            code = 1;
        }

        // Written last, because RemoveService deletes the folder.
        if (lines.Count > 0)
        {
            string dir = Path.GetDirectoryName(BootDisplayConfigStore.DefaultServiceExePath())!;
            // A locked service exe makes Prepare fail, so an already secured folder is used as it is.
            if (IsSecuredFolder(dir) || new ServiceFolderSecurity().Prepare(dir))
                foreach (var line in lines) AppendInstallLog(dir, line);
        }
        return code;
    }

    // Appends one line with a UTC time to install.log. The folder must already exist. Never throws.
    internal static void AppendInstallLog(string folder, string line)
    {
        try
        {
            string time = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string text = line.Replace('\r', ' ').Replace('\n', ' ');
            File.AppendAllText(Path.Combine(folder, "install.log"), $"{time} {text}{Environment.NewLine}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Cannot write install.log: {ex.Message}");
        }
    }

    // True only for a real folder (no link) with protected rules, owned by Administrators.
    internal static bool IsSecuredFolder(string folder)
    {
        try
        {
            var info = new DirectoryInfo(folder);
            if (!info.Exists || info.LinkTarget is not null || info.Parent?.LinkTarget is not null) return false;
            DirectorySecurity security = info.GetAccessControl();
            return security.AreAccessRulesProtected
                && security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
                && owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Creates or updates the service and starts it. Returns the first failing sc exit code, else 0.
    internal static int RegisterService(string targetExe, Func<string, ScResult> sc, Action<string> log)
    {
        int Step(string arguments, params int[] alsoOk)
        {
            ScResult r = sc(arguments);
            if (r.ExitCode == 0 || Array.IndexOf(alsoOk, r.ExitCode) >= 0) return 0;
            LogFailure(log, arguments, r);
            return r.ExitCode;
        }

        int result = 0;
        int q = sc($"query {BootServiceProtocol.ServiceName}").ExitCode;
        string binArg = $"binPath= \"\\\"{targetExe}\\\"\"";
        if (q != 0)
        {
            int cr = Step($"create {BootServiceProtocol.ServiceName} {binArg} start= auto DisplayName= \"Open-TURZX-OWM Boot Display Service\"", 1073);
            if (cr != 0) return cr;
        }
        else
        {
            // Keep going so the service is started again.
            result = Step($"config {BootServiceProtocol.ServiceName} {binArg} start= auto");
        }
        Step($"description {BootServiceProtocol.ServiceName} \"Displays Open-TURZX-OWM logo, clock and date on TURZX USB displays before Windows logon and on lock screen.\"");
        Step($"failure {BootServiceProtocol.ServiceName} reset= 86400 actions= restart/5000/restart/15000/none/0");
        int started = Step($"start {BootServiceProtocol.ServiceName}", 1056);
        return result != 0 ? result : started;
    }

    // "sc stop" only asks for the stop; the service file stays locked until the state is STOPPED (1). Waits up to 10 s.
    private static void WaitUntilStopped(ScResult stopped, Func<string, ScResult> sc, Action<int> sleep)
    {
        bool running = stopped.ExitCode is not (1060 or 1062);
        for (int i = 0; running && i < 40; i++)
        {
            ScResult query = sc($"query {BootServiceProtocol.ServiceName}");
            // The labels may be translated: the first number is the type, the second one the state.
            var numbers = System.Text.RegularExpressions.Regex.Matches(query.Output, @":\s+(\d+)\s");
            running = query.ExitCode == 0 && numbers.Count > 1 && numbers[1].Groups[1].Value != "1";
            if (running) sleep(250);
        }
        sleep(400);
    }

    // Stops and deletes the service, then removes its folder. Leftover files do not change the exit code.
    internal static int RemoveService(string targetDir, Func<string, ScResult> sc, Action<string> log, Action<int>? sleep = null)
    {
        string stopArgs = $"stop {BootServiceProtocol.ServiceName}";
        ScResult stopped = sc(stopArgs);
        if (stopped.ExitCode is not (0 or 1060 or 1062))
            LogFailure(log, stopArgs, stopped);
        WaitUntilStopped(stopped, sc, sleep ?? Thread.Sleep);

        string deleteArgs = $"delete {BootServiceProtocol.ServiceName}";
        ScResult deleted = sc(deleteArgs);
        int result = deleted.ExitCode is 0 or 1060 or 1072 ? 0 : deleted.ExitCode;
        if (result != 0)
            LogFailure(log, deleteArgs, deleted);

        try
        {
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
        }
        catch (Exception ex)
        {
            log($"Cannot delete the service folder {targetDir}: {ex.Message}");
            LogRemainingFiles(targetDir, log);
        }
        return result;
    }

    private static void LogRemainingFiles(string dir, Action<string> log)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                log($"File remains: {f}");
        }
        catch (Exception ex)
        {
            log($"Cannot list remaining files in {dir}: {ex.Message}");
        }
    }

    private static void LogFailure(Action<string> log, string arguments, ScResult r) =>
        log($"sc {arguments.Split(' ')[0]} failed (exit {r.ExitCode}): {r.Output}");

    private static ScResult RunSc(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("sc.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (p is null) return new ScResult(-1, "sc.exe did not start");
        // Read both streams while waiting, so a full pipe cannot block sc.
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(10_000)) return new ScResult(-1, "sc.exe did not finish in 10 s");
        return new ScResult(p.ExitCode, $"{stdout.GetAwaiter().GetResult().Trim()} {stderr.GetAwaiter().GetResult().Trim()}".Trim());
    }

    private static bool HasFlag(string[] args, string flag)
    {
        foreach (var a in args) if (string.Equals(a, flag, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }
}
