// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Helper;

namespace OpenTurzx.Core.Shell;

// S08 sec 3.4 + CEO ruling INS1. Per-user installer/uninstaller behind seams.

public enum SettingsChoice { Ask, Keep, Delete }

public sealed record InstallerPaths(
    string SourceDir,
    string InstallDir,
    string SettingsDir,
    string StartMenuDir,
    string ExeName,
    string ShortcutName,
    string UninstallKeyName,
    string RunValueName);

public sealed record ShortcutInfo(string TargetPath, string Arguments, string WorkingDirectory);

public interface IInstallFileSystem
{
    IReadOnlyList<string> ListFiles(string root);
    bool FileExists(string path);
    bool DirectoryExists(string path);
    long FileLength(string path);
    void CopyFile(string source, string destination);
    void CreateDirectory(string path);
    void DeleteFile(string path);
    void DeleteDirectory(string path);
}

public interface IUninstallRegistry
{
    void WriteUninstallEntry(string keyName, IReadOnlyDictionary<string, object> values);
    IReadOnlyDictionary<string, object>? ReadUninstallEntry(string keyName);
    bool DeleteUninstallEntry(string keyName);
    string? GetRunValue(string valueName);
    bool DeleteRunValue(string valueName);
}

public interface IShortcutCreator
{
    void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory);
    void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory, string? iconPath)
        => Create(shortcutPath, targetPath, arguments, workingDirectory);
    ShortcutInfo? Read(string shortcutPath);
    bool Exists(string shortcutPath);
    void Delete(string shortcutPath);
}

public interface ITaskFolderCleaner
{
    void DeleteFolder(string folderPath);
}

public interface IUserPrompt
{
    bool Confirm(string question);
}

public interface IInstallClock
{
    void Sleep(TimeSpan delay);
}

// True while another OpenTURZX instance still owns the single-instance mutex/pipe.
public interface IInstanceProbe
{
    bool IsRunning();
}

public static class InstanceWait
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultPoll = TimeSpan.FromMilliseconds(100);

    // Polls until the instance is gone or the summed sleeps reach the timeout. True when it is gone.
    public static bool WaitForExit(IInstanceProbe probe, IInstallClock clock, TimeSpan? timeout = null, TimeSpan? poll = null)
    {
        var limit = timeout ?? DefaultTimeout;
        var step = poll ?? DefaultPoll;
        var waited = TimeSpan.Zero;
        while (probe.IsRunning())
        {
            if (waited >= limit) return false;
            clock.Sleep(step);
            waited += step;
        }
        return true;
    }
}

// S34 item 6: one elevated removal of the permanent helper task + Program Files folder (real adapter: one UAC).
public interface IPermanentHelperElevation
{
    bool RunElevatedRemove();
    void Inform(string message);
}

public sealed class Installer
{
    private const string TaskFolderPath = @"\OpenTURZX\";
    private readonly InstallerPaths _p;
    private readonly IInstallFileSystem _fs;
    private readonly IUninstallRegistry _reg;
    private readonly IShortcutCreator _shortcuts;
    private readonly ITaskSchedulerService _scheduler;
    private readonly ITaskFolderCleaner _taskFolders;
    private readonly IInstanceGate _instance;
    private readonly IUserPrompt _prompt;
    private readonly IInstallClock _clock;
    private readonly IInstanceProbe? _probe;
    private readonly IPermanentHelperTasks? _helperTasks;
    private readonly IPermanentHelperFileSystem? _helperFs;
    private readonly IPermanentHelperIdentity? _helperId;
    private readonly IPermanentHelperElevation? _helperElevation;
    private readonly string _helperDir = string.Empty;

    public Installer(
        InstallerPaths paths,
        IInstallFileSystem fileSystem,
        IUninstallRegistry registry,
        IShortcutCreator shortcuts,
        ITaskSchedulerService scheduler,
        ITaskFolderCleaner taskFolders,
        IInstanceGate instance,
        IUserPrompt prompt,
        IInstallClock clock,
        IInstanceProbe? probe = null)
    {
        _probe = probe;
        _p = paths;
        _fs = fileSystem;
        _reg = registry;
        _shortcuts = shortcuts;
        _scheduler = scheduler;
        _taskFolders = taskFolders;
        _instance = instance;
        _prompt = prompt;
        _clock = clock;
    }

    public Installer(
        InstallerPaths paths,
        IInstallFileSystem fileSystem,
        IUninstallRegistry registry,
        IShortcutCreator shortcuts,
        ITaskSchedulerService scheduler,
        ITaskFolderCleaner taskFolders,
        IInstanceGate instance,
        IUserPrompt prompt,
        IInstallClock clock,
        IInstanceProbe? probe,
        IPermanentHelperTasks helperTasks,
        IPermanentHelperFileSystem helperFs,
        IPermanentHelperIdentity helperIdentity,
        IPermanentHelperElevation helperElevation,
        string helperDir)
        : this(paths, fileSystem, registry, shortcuts, scheduler, taskFolders, instance, prompt, clock, probe)
    {
        _helperTasks = helperTasks;
        _helperFs = helperFs;
        _helperId = helperIdentity;
        _helperElevation = helperElevation;
        _helperDir = helperDir;
    }

    public int Install(bool quiet)
    {
        try
        {
            if (!IsUsableDir(_p.InstallDir)) return 1;
            string src = Norm(_p.SourceDir);
            string dst = Norm(_p.InstallDir);
            StopRunningInstance();

            long total = 0;
            var files = _fs.ListFiles(_p.SourceDir);
            bool same = string.Equals(src, dst, StringComparison.OrdinalIgnoreCase);
            _fs.CreateDirectory(_p.InstallDir);
            foreach (var f in files)
            {
                total += _fs.FileLength(f);
                if (same) continue;
                string rel = Path.GetRelativePath(src, Norm(f));
                string target = Path.GetFullPath(Path.Combine(dst, rel));
                if (!IsWithin(target, dst)) return 1;
                string? dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) _fs.CreateDirectory(dir);
                _fs.CopyFile(f, target);
            }

            string exe = Path.Combine(_p.InstallDir, _p.ExeName);
            _fs.CreateDirectory(_p.StartMenuDir);
            _shortcuts.Create(Path.Combine(_p.StartMenuDir, _p.ShortcutName), exe, string.Empty, _p.InstallDir);
            var version = typeof(Installer).Assembly.GetName().Version?.ToString() ?? "0.0.0";
            _reg.WriteUninstallEntry(_p.UninstallKeyName, new Dictionary<string, object>
            {
                ["DisplayName"] = "OpenTURZX",
                ["DisplayVersion"] = version,
                ["Publisher"] = "Open-TURZX-OWM contributors",
                ["InstallLocation"] = _p.InstallDir,
                ["DisplayIcon"] = exe + ",0",
                ["UninstallString"] = $"\"{exe}\" --uninstall",
                ["QuietUninstallString"] = $"\"{exe}\" --uninstall --quiet",
                ["NoModify"] = 1,
                ["NoRepair"] = 1,
                ["EstimatedSize"] = (int)((total + 1023) / 1024),
            });
            return 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Install failed: " + ex.GetType().Name);
            return 1;
        }
    }

    public int Uninstall(bool quiet, SettingsChoice settings)
    {
        try
        {
            if (!IsUsableDir(_p.InstallDir)) return 1;
            StopRunningInstance();
            RemovePermanentHelper();
            _scheduler.Delete();
            _taskFolders.DeleteFolder(TaskFolderPath);

            string exe = Path.Combine(_p.InstallDir, _p.ExeName);
            var run = _reg.GetRunValue(_p.RunValueName);
            if (run != null && run.IndexOf(exe, StringComparison.OrdinalIgnoreCase) >= 0)
                _reg.DeleteRunValue(_p.RunValueName);

            _shortcuts.Delete(Path.Combine(_p.StartMenuDir, _p.ShortcutName));
            _reg.DeleteUninstallEntry(_p.UninstallKeyName);
            SafeDeleteDir(_p.InstallDir, _p.InstallDir);

            bool deleteSettings = settings == SettingsChoice.Delete
                || (settings == SettingsChoice.Ask && !quiet
                    && _prompt.Confirm("Also delete your OpenTURZX settings?"));
            if (deleteSettings && IsUsableDir(_p.SettingsDir))
                SafeDeleteDir(_p.SettingsDir, _p.SettingsDir);
            return 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Uninstall failed: " + ex.GetType().Name);
            return 1;
        }
    }

    // S34 item 6: own Helper-<sid> task or helper folder present -> one elevated remove; declined -> list leftovers, exit stays 0.
    private void RemovePermanentHelper()
    {
        if (_helperTasks is null || _helperFs is null || _helperId is null || _helperElevation is null) return;
        string task = OpenTurzx.Core.Helper.PermanentHelperInstaller.TaskPrefix + _helperId.UserSid();
        bool present;
        try { present = _helperTasks.Get(task) is not null || _helperFs.DirExists(_helperDir); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Permanent helper probe failed: " + ex.Message);
            return;
        }
        if (!present) return;
        if (_helperElevation.RunElevatedRemove()) return;
        _helperElevation.Inform("The permanent elevated helper was not removed. Remove it manually in an administrator prompt: "
            + "schtasks /delete /tn \"" + task + "\" /f   and   rmdir /s /q \"" + _helperDir + "\"");
    }

    private void StopRunningInstance()
    {
        var r = _instance.Send("EXIT");
        if (r.ExitCode != 0) return;
        if (_probe is null) _clock.Sleep(TimeSpan.FromSeconds(1));
        else InstanceWait.WaitForExit(_probe, _clock);
    }

    private void SafeDeleteDir(string dir, string scope)
    {
        string full = Norm(dir);
        if (!IsUsableDir(dir) || !IsWithin(full, Norm(scope))) throw new InvalidOperationException("unsafe delete");
        if (!_fs.DirectoryExists(dir)) return;
        foreach (var f in _fs.ListFiles(dir))
        {
            if (IsWithin(Norm(f), full) && !string.Equals(Norm(f), full, StringComparison.OrdinalIgnoreCase))
                _fs.DeleteFile(f);
        }
        _fs.DeleteDirectory(dir);
    }

    private static string Norm(string path) => Path.GetFullPath(path).TrimEnd(Sep);

    private static readonly char[] Sep = { (char)92, '/' };

    private static bool IsWithin(string path, string dir) =>
        path.Equals(dir, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);

    // Rejects empty paths, relative traversal and filesystem roots.
    private static bool IsUsableDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
        if (path.Split(Sep).Contains("..")) return false;
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        return !string.IsNullOrEmpty(root)
            && !string.Equals(full.TrimEnd(Sep), root.TrimEnd(Sep), StringComparison.OrdinalIgnoreCase);
    }
}
