// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OpenTurzx.Core.Fps.Windows;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.Core.Library;

// S19 sec 2: read-only discovery of manufacturer theme folders plus the run-once first-start import.
public interface IManufacturerThemeLocator
{
    IReadOnlyList<string> Find();
}

public sealed record AutoImportResult(int Found, int Imported, int Skipped, int Failed);

// uninstall: install folders (a); defaultParents: parents whose TURZX* children are roots (b); runningExeFolders: (c).
public sealed class ManufacturerProbes
{
    public Func<IEnumerable<string>> Uninstall { get; }
    public Func<IEnumerable<string>> DefaultParents { get; }
    public Func<IEnumerable<string>> RunningExeFolders { get; }

    public ManufacturerProbes(Func<IEnumerable<string>> uninstall, Func<IEnumerable<string>> defaultParents, Func<IEnumerable<string>> runningExeFolders)
    {
        Uninstall = uninstall;
        DefaultParents = defaultParents;
        RunningExeFolders = runningExeFolders;
    }

    internal static bool IsTurzx(string? s) => s?.Contains("TURZX", StringComparison.OrdinalIgnoreCase) == true;

    public static ManufacturerProbes Windows() => new(WindowsUninstall, WindowsParents, WindowsRunning);

    private static IEnumerable<string> WindowsUninstall()
    {
        var res = new List<string>();
        foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using RegistryKey? un = baseKey.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                    foreach (string n in un?.GetSubKeyNames() ?? Array.Empty<string>())
                    {
                        using RegistryKey? k = un!.OpenSubKey(n);
                        if (k?.GetValue("DisplayName") is string dn && IsTurzx(dn) && k.GetValue("InstallLocation") is string loc && loc.Length > 0)
                            res.Add(loc.Trim('"'));
                    }
                    using RegistryKey? ap = baseKey.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
                    foreach (string n in ap?.GetSubKeyNames() ?? Array.Empty<string>())
                    {
                        if (!IsTurzx(n)) continue;
                        using RegistryKey? k = ap!.OpenSubKey(n);
                        if (k?.GetValue(null) is string exe && exe.Length > 0 && Path.GetDirectoryName(exe.Trim('"')) is string d) res.Add(d);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidCastException) { }
            }
        return res;
    }

    private static IEnumerable<string> WindowsParents()
    {
        var res = new List<string>();
        foreach (string? p in new[]
        {
            Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
            Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", "Programs"),
        })
            if (!string.IsNullOrEmpty(p)) res.Add(p);
        try { res.AddRange(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.RootDirectory.FullName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return res;
    }

    private static IEnumerable<string> WindowsRunning()
    {
        var res = new List<string>();
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (IsTurzx(p.ProcessName) && ImagePath(p.Id) is string f && Path.GetDirectoryName(f) is string d) res.Add(d);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { }
            }
        }
        return res;
    }

    // Full image path via PROCESS_QUERY_LIMITED_INFORMATION; null when the process exited or access is denied.
    private static string? ImagePath(int pid)
    {
        var h = FpsNative.OpenProcess(0x1000, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buf = new char[1024];
            uint size = (uint)buf.Length;
            return FpsNative.QueryFullProcessImageName(h, 0, buf, ref size) && size > 0 ? new string(buf, 0, (int)size) : null;
        }
        finally
        {
            FpsNative.CloseHandle(h);
        }
    }
}

public sealed class ManufacturerThemeLocator : IManufacturerThemeLocator
{
    private readonly ManufacturerProbes _probes;

    public ManufacturerThemeLocator(ManufacturerProbes probes) => _probes = probes;

    public IReadOnlyList<string> Find()
    {
        var roots = new List<string>();
        Probe(_probes.Uninstall, roots.Add);
        Probe(_probes.RunningExeFolders, roots.Add);
        Probe(_probes.DefaultParents, parent =>
        {
            foreach (string c in Directory.EnumerateDirectories(parent, "TURZX*", SearchOption.TopDirectoryOnly)) roots.Add(c);
        });

        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            if (!ManufacturerProbes.IsTurzx(root)) continue; // an InstallLocation like C:\ must not walk the drive
            try
            {
                foreach (string dir in Walk(root, 0))
                    if (Directory.EnumerateFiles(dir, "*.turtheme", SearchOption.TopDirectoryOnly).Any())
                        found.TryAdd(Path.GetFullPath(dir), dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found.Values.ToList();
    }

    internal const int MaxDepth = 3;

    private static IEnumerable<string> Walk(string dir, int depth)
    {
        yield return dir;
        if (depth >= MaxDepth) yield break;
        foreach (string sub in Directory.EnumerateDirectories(dir))
            foreach (string d in Walk(sub, depth + 1)) yield return d;
    }

    // A failing probe (bad path, access denied) must not hide the others.
    private static void Probe(Func<IEnumerable<string>> probe, Action<string> each)
    {
        try
        {
            foreach (string p in probe().ToList())
            {
                try { if (Directory.Exists(p)) each(p); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public static class ManufacturerVideoLocator
{
    public static IReadOnlyList<string> FindVideoRoots(ManufacturerProbes probes)
    {
        var roots = new List<string>();
        Probe(probes.Uninstall, roots.Add);
        Probe(probes.RunningExeFolders, roots.Add);
        Probe(probes.DefaultParents, parent =>
        {
            foreach (string c in Directory.EnumerateDirectories(parent, "TURZX*", SearchOption.TopDirectoryOnly)) roots.Add(c);
        });

        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            if (!ManufacturerProbes.IsTurzx(root)) continue;
            try
            {
                string direct = Path.Combine(root, "video");
                if (Directory.Exists(direct)) found.TryAdd(Path.GetFullPath(direct), direct);
                foreach (string sub in Directory.EnumerateDirectories(root))
                {
                    string nested = Path.Combine(sub, "video");
                    if (Directory.Exists(nested)) found.TryAdd(Path.GetFullPath(nested), nested);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found.Values.ToList();
    }

    private static void Probe(Func<IEnumerable<string>> probe, Action<string> each)
    {
        try
        {
            foreach (string p in probe().ToList())
            {
                try { if (Directory.Exists(p)) each(p); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public static class AutoImporter
{
    private const string Flag = "themes.autoImportDone";

    // null = already done. IOException / cancellation propagate with the flag left false so the next start retries.
    public static async Task<AutoImportResult?> RunOnceAsync(SettingsStore store, ThemeLibrary library, IManufacturerThemeLocator locator, CancellationToken ct, object? ioLock = null)
    {
        if (store.Model.Get(Flag)?.GetValue<bool>() == true) return null;
        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<string> folders = locator.Find();
            int found = 0, imported = 0, skipped = 0, failed = 0;
            foreach (string file in folders.SelectMany(f => Directory.EnumerateFiles(f, "*.turtheme", SearchOption.TopDirectoryOnly))
                         .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                ThemeImportResult r = library.ImportTurtheme(file, DuplicatePolicy.Skip);
                found++;
                imported += r.Imported;
                skipped += r.Skipped;
                if (r.Errors.Count > 0) failed++;
            }
            lock (ioLock ?? new object()) store.Model.Set(Flag, true); // caller's settings lock: single writer
            return new AutoImportResult(found, imported, skipped, failed);
        }, ct);
    }
}
