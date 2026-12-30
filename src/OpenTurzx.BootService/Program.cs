// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using OpenTurzx.Core.Service;

namespace OpenTurzx.BootService;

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
        try
        {
            string targetExe = BootDisplayConfigStore.DefaultServiceExePath();
            string targetDir = Path.GetDirectoryName(targetExe)!;
            Directory.CreateDirectory(targetDir);

            // Stop existing service before replacing binary
            RunSc($"stop {BootServiceProtocol.ServiceName}");
            Thread.Sleep(400);

            string? self = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(self) && !string.Equals(Path.GetFullPath(self), Path.GetFullPath(targetExe), StringComparison.OrdinalIgnoreCase))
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

            // Register / update Windows Service
            int q = RunSc($"query {BootServiceProtocol.ServiceName}");
            string binArg = $"binPath= \"\\\"{targetExe}\\\"\"";
            if (q != 0)
            {
                int cr = RunSc($"create {BootServiceProtocol.ServiceName} {binArg} start= auto DisplayName= \"Open-TURZX-OWM Boot Display Service\"");
                if (cr != 0) return cr;
            }
            else
            {
                RunSc($"config {BootServiceProtocol.ServiceName} {binArg} start= auto");
            }
            RunSc($"description {BootServiceProtocol.ServiceName} \"Displays Open-TURZX-OWM logo, clock and date on TURZX USB displays before Windows logon and on lock screen.\"");
            RunSc($"failure {BootServiceProtocol.ServiceName} reset= 86400 actions= restart/5000/restart/15000/none/0");
            RunSc($"start {BootServiceProtocol.ServiceName}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Uninstall(string[] args)
    {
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

            RunSc($"stop {BootServiceProtocol.ServiceName}");
            Thread.Sleep(400);
            RunSc($"delete {BootServiceProtocol.ServiceName}");
            string targetDir = Path.GetDirectoryName(BootDisplayConfigStore.DefaultServiceExePath())!;
            try { if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true); } catch { }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int RunSc(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("sc.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (p is null) return -1;
        p.WaitForExit(10_000);
        return p.ExitCode;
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
