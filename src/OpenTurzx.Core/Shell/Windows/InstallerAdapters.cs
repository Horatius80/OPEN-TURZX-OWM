// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace OpenTurzx.Core.Shell.Windows;

// INS1 real adapters behind the Installer seams. HKCU only; no elevation.

// Uninstall from inside the install dir: loaded files (exe, dlls) cannot be deleted while we run.
// Decision: DeleteFile/DeleteDirectory swallow the lock failure and remember the directory; the entry point calls
// StartDeferredCleanup() after a successful uninstall, which starts one hidden `cmd /c ping ... & rmdir /s /q "<dir>"`
// (CreateNoWindow, cwd = %TEMP%, not waited for). Chosen over copy-self-to-TEMP: no second exe copy, no leftover in %TEMP%.
public sealed class WindowsInstallFileSystem : IInstallFileSystem
{
    private readonly List<string> _locked = new();
    private readonly List<string> _deferred = new();

    public IReadOnlyList<string> DeferredDirectories => _deferred;

    public IReadOnlyList<string> ListFiles(string root) =>
        Directory.Exists(root)
            ? Walk(root, new List<string>()).SelectMany(d => Directory.EnumerateFiles(d)).ToList()
            : new List<string>();

    // Returns root and the real folders below it. Folder links are collected in links and never entered.
    private static List<string> Walk(string root, List<string> links)
    {
        var folders = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var dir))
        {
            folders.Add(dir);
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint)) links.Add(sub);
                else pending.Push(sub);
            }
        }
        return folders;
    }

    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public long FileLength(string path) => new FileInfo(path).Length;
    public void CopyFile(string source, string destination) => File.Copy(source, destination, true);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void DeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(path)) _locked.Add(path); else throw;
        }
    }

    public void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            // Recursive delete throws on a junction inside, so remove the links first. A linked root is only unlinked.
            if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                var links = new List<string>();
                Walk(path, links);
                foreach (var link in links) Directory.Delete(link);
            }
            Directory.Delete(path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var prefix = path.TrimEnd('\\', '/') + "\\";
            bool lockedInside = _locked.Any(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (!lockedInside) throw;
            if (!_deferred.Contains(path, StringComparer.OrdinalIgnoreCase)) _deferred.Add(path);
        }
    }

    public void StartDeferredCleanup()
    {
        foreach (var dir in _deferred)
        {
            var args = DeferredDelete.BuildCmdArguments(dir);
            if (args is null) continue;
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetTempPath(),
            };
            Process.Start(psi)?.Dispose();
        }
    }
}

public sealed class HkcuUninstallRegistry : IUninstallRegistry
{
    private readonly string _runKeyPath;

    public HkcuUninstallRegistry(string runKeyPath) => _runKeyPath = runKeyPath;

    public void WriteUninstallEntry(string keyName, IReadOnlyDictionary<string, object> values)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyName, true)
            ?? throw new IOException("cannot create HKCU\\" + keyName);
        foreach (var kv in values)
        {
            if (kv.Value is int i) key.SetValue(kv.Key, i, RegistryValueKind.DWord);
            else key.SetValue(kv.Key, Convert.ToString(kv.Value) ?? string.Empty, RegistryValueKind.String);
        }
    }

    public IReadOnlyDictionary<string, object>? ReadUninstallEntry(string keyName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyName);
        if (key is null) return null;
        var d = new Dictionary<string, object>();
        foreach (var n in key.GetValueNames())
            if (key.GetValue(n) is { } v) d[n] = v;
        return d;
    }

    public bool DeleteUninstallEntry(string keyName)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(keyName))
            if (key is null) return false;
        Registry.CurrentUser.DeleteSubKeyTree(keyName, false);
        return true;
    }

    public string? GetRunValue(string valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath);
        return key?.GetValue(valueName) as string;
    }

    public bool DeleteRunValue(string valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, true);
        if (key?.GetValue(valueName) is null) return false;
        key.DeleteValue(valueName, false);
        return true;
    }
}

// Own COM declarations (IShellLinkW + IPersistFile); vtable order matters.
[ComImport, Guid("00021401-0000-0000-C000-000000000046")]
internal class ShellLinkCoClass { }

[ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellLinkW
{
    void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
    void GetIDList(out IntPtr ppidl);
    void SetIDList(IntPtr pidl);
    void GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
    void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
    void GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
    void GetHotkey(out short pwHotkey);
    void SetHotkey(short wHotkey);
    void GetShowCmd(out int piShowCmd);
    void SetShowCmd(int iShowCmd);
    void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
    void Resolve(IntPtr hwnd, uint fFlags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
}

[ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPersistFileW
{
    void GetClassID(out Guid pClassID);
    [PreserveSig] int IsDirty();
    void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
    void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
    void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
    void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
}

public sealed class ShellLinkCreator : IShortcutCreator
{
    private const int PathChars = 1024;

    public void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory)
        => Create(shortcutPath, targetPath, arguments, workingDirectory, null);

    public void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory, string? iconPath)
    {
        var obj = new ShellLinkCoClass();
        try
        {
            var link = (IShellLinkW)obj;
            link.SetPath(targetPath);
            link.SetArguments(arguments ?? string.Empty);
            link.SetWorkingDirectory(workingDirectory ?? string.Empty);
            link.SetIconLocation(string.IsNullOrWhiteSpace(iconPath) ? targetPath : iconPath, 0);
            link.SetDescription(string.IsNullOrWhiteSpace(iconPath) ? "OpenTURZX" : "OpenTURZX Editor");
            var dir = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            ((IPersistFileW)obj).Save(shortcutPath, true);
        }
        finally { Marshal.FinalReleaseComObject(obj); }
    }

    public ShortcutInfo? Read(string shortcutPath)
    {
        if (!File.Exists(shortcutPath)) return null;
        var obj = new ShellLinkCoClass();
        try
        {
            ((IPersistFileW)obj).Load(shortcutPath, 0);
            var link = (IShellLinkW)obj;
            var target = new StringBuilder(PathChars);
            var args = new StringBuilder(PathChars);
            var dir = new StringBuilder(PathChars);
            link.GetPath(target, PathChars, IntPtr.Zero, 4); // SLGP_RAWPATH
            link.GetArguments(args, PathChars);
            link.GetWorkingDirectory(dir, PathChars);
            return new ShortcutInfo(target.ToString(), args.ToString(), dir.ToString());
        }
        finally { Marshal.FinalReleaseComObject(obj); }
    }

    public bool Exists(string shortcutPath) => File.Exists(shortcutPath);

    public void Delete(string shortcutPath)
    {
        if (!File.Exists(shortcutPath)) return;
        File.SetAttributes(shortcutPath, FileAttributes.Normal);
        File.Delete(shortcutPath);
    }
}

// True while the single-instance mutex of a running OpenTURZX exists.
public sealed class MutexInstanceProbe : IInstanceProbe
{
    private readonly string _name;

    public MutexInstanceProbe(string mutexName) => _name = mutexName;

    public bool IsRunning()
    {
        try
        {
            // Create-or-open: createdNew=false means another instance owns it (avoids the OpenExisting scan rule).
            using var m = new Mutex(false, _name, out var createdNew);
            return !createdNew;
        }
        catch (UnauthorizedAccessException) { return true; }
    }
}

public sealed class ThreadInstallClock : IInstallClock
{
    public void Sleep(TimeSpan delay) => Thread.Sleep(delay);
}
