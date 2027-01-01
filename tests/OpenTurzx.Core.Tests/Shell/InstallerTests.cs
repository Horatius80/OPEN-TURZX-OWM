// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S08 sec 3.4 + CEO ruling INS1. Headless: in-memory fakes only for file system, HKCU, shortcuts,
// scheduler, task folders, control pipe, prompt and clock. Never touches the real %LOCALAPPDATA%,
// %APPDATA%, HKCU, Start menu or Task Scheduler.
public sealed class InstallerTests
{
    private const string Root = @"C:\FakeUser";
    private const string SourceDir = @"X:\FakePkg\OpenTURZX";
    private const string ExeName = "OpenTURZX.exe";
    private const string ShortcutName = "OpenTURZX.lnk";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenTURZX";
    private const string RunValue = "OpenTURZX";
    private const string TaskFolder = @"\OpenTURZX\";

    private static readonly string InstallDir = Path.Combine(Root, "AppData", "Local", "Programs", "OpenTURZX");
    private static readonly string SettingsDir = Path.Combine(Root, "AppData", "Roaming", "OpenTURZX");
    private static readonly string StartMenuDir = Path.Combine(Root, "AppData", "Roaming", "Microsoft", "Windows", "Start Menu", "Programs");
    private static readonly string ThemeFile = Path.Combine(Root, "Documents", "TURZX", "Themes", "Factory", "theme.bin");
    private static readonly string UserNotes = Path.Combine(Root, "Documents", "notes.txt");

    private static InstallerPaths Paths() => new(
        SourceDir, InstallDir, SettingsDir, StartMenuDir, ExeName, ShortcutName, UninstallKey, RunValue);

    private static byte[] Filled(int count, byte value) => Enumerable.Repeat(value, count).ToArray();

    private static bool Within(string path, string dir) =>
        path.Equals(dir, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static T Get<T>(IReadOnlyDictionary<string, object> values, string key)
    {
        Assert.True(values.ContainsKey(key), $"uninstall entry missing value '{key}'");
        return (T)values[key];
    }

    private sealed class FakeFs : IInstallFileSystem
    {
        private readonly List<string> _journal;
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> CopyAttempts = new();
        public string? FailCopyTo;
        public bool FailDeleteDir;

        public FakeFs(List<string> journal) => _journal = journal;

        public IReadOnlyList<string> ListFiles(string root) =>
            Files.Keys.Where(k => Within(k, root) && !k.Equals(root, StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

        public bool FileExists(string path) => Files.ContainsKey(path);

        public bool DirectoryExists(string path) =>
            Dirs.Contains(path) || Files.Keys.Any(k => Within(k, path) && !k.Equals(path, StringComparison.OrdinalIgnoreCase));

        public long FileLength(string path) => Files[path].LongLength;

        public void CopyFile(string source, string destination)
        {
            CopyAttempts.Add(destination);
            if (string.Equals(destination, FailCopyTo, StringComparison.OrdinalIgnoreCase))
                throw new IOException("simulated copy failure");
            if (!Files.TryGetValue(source, out var data)) throw new FileNotFoundException(source);
            Files[destination] = (byte[])data.Clone();
            _journal.Add("copy:" + destination);
        }

        public void CreateDirectory(string path) => Dirs.Add(path);

        public void DeleteFile(string path)
        {
            Files.Remove(path);
            _journal.Add("rm:" + path);
        }

        public void DeleteDirectory(string path)
        {
            if (FailDeleteDir) throw new IOException("simulated delete failure");
            foreach (var k in Files.Keys.Where(k => Within(k, path)).ToList()) Files.Remove(k);
            Dirs.Remove(path);
            _journal.Add("rmdir:" + path);
        }
    }

    private sealed class FakeRegistry : IUninstallRegistry
    {
        public readonly Dictionary<string, IReadOnlyDictionary<string, object>> Keys = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> RunValues = new(StringComparer.OrdinalIgnoreCase);

        public void WriteUninstallEntry(string keyName, IReadOnlyDictionary<string, object> values) =>
            Keys[keyName] = new Dictionary<string, object>(values);

        public IReadOnlyDictionary<string, object>? ReadUninstallEntry(string keyName) =>
            Keys.TryGetValue(keyName, out var v) ? v : null;

        public bool DeleteUninstallEntry(string keyName) => Keys.Remove(keyName);

        public string? GetRunValue(string valueName) => RunValues.TryGetValue(valueName, out var v) ? v : null;

        public bool DeleteRunValue(string valueName) => RunValues.Remove(valueName);
    }

    private sealed class FakeShortcuts : IShortcutCreator
    {
        public readonly Dictionary<string, ShortcutInfo> Items = new(StringComparer.OrdinalIgnoreCase);

        public void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory) =>
            Items[shortcutPath] = new ShortcutInfo(targetPath, arguments, workingDirectory);

        public ShortcutInfo? Read(string shortcutPath) => Items.TryGetValue(shortcutPath, out var v) ? v : null;

        public bool Exists(string shortcutPath) => Items.ContainsKey(shortcutPath);

        public void Delete(string shortcutPath) => Items.Remove(shortcutPath);
    }

    private sealed class FakeScheduler : ITaskSchedulerService
    {
        private readonly List<string> _journal;
        public string? Stored;
        public int DeleteCalls;

        public FakeScheduler(List<string> journal) => _journal = journal;

        public void Create(string xml) => Stored = xml;

        public void Delete()
        {
            DeleteCalls++;
            Stored = null;
            _journal.Add("task-delete");
        }

        public string? QueryXml() => Stored;
    }

    private sealed class FakeTaskFolders : ITaskFolderCleaner
    {
        private readonly List<string> _journal;
        public readonly List<string> Deleted = new();

        public FakeTaskFolders(List<string> journal) => _journal = journal;

        public void DeleteFolder(string folderPath)
        {
            Deleted.Add(folderPath);
            _journal.Add("taskfolder:" + folderPath);
        }
    }

    private sealed class FakePipe : IInstanceGate
    {
        private readonly List<string> _journal;
        public bool Running;
        public readonly List<string> Commands = new();

        public FakePipe(List<string> journal) => _journal = journal;

        public bool TryAcquire() => true;

        public SendResult Send(string command)
        {
            Commands.Add(command);
            _journal.Add("pipe:" + command);
            if (!Running) return new SendResult(3, string.Empty);
            Running = false;
            return new SendResult(0, "OK");
        }

        public void RunServer(Func<string, string> handler) { }

        public void Release() { }
    }

    private sealed class FakePrompt : IUserPrompt
    {
        public readonly List<string> Questions = new();
        public bool Answer;

        public bool Confirm(string question)
        {
            Questions.Add(question);
            return Answer;
        }
    }

    private sealed class FakeClock : IInstallClock
    {
        public readonly List<TimeSpan> Sleeps = new();

        public void Sleep(TimeSpan delay) => Sleeps.Add(delay);
    }

    private sealed class Harness
    {
        public readonly List<string> Journal = new();
        public readonly FakeFs Fs;
        public readonly FakeRegistry Registry = new();
        public readonly FakeShortcuts Shortcuts = new();
        public readonly FakeScheduler Scheduler;
        public readonly FakeTaskFolders TaskFolders;
        public readonly FakePipe Pipe;
        public readonly FakePrompt Prompt = new();
        public readonly FakeClock Clock = new();
        public readonly Installer Sut;

        public Harness()
        {
            Fs = new FakeFs(Journal);
            Scheduler = new FakeScheduler(Journal);
            TaskFolders = new FakeTaskFolders(Journal);
            Pipe = new FakePipe(Journal);
            // Source package: exe 1000 B + dll 2048 B + readme 512 B = 3560 B total.
            Fs.Files[Path.Combine(SourceDir, ExeName)] = Filled(1000, 1);
            Fs.Files[Path.Combine(SourceDir, "OpenTurzx.Core.dll")] = Filled(2048, 2);
            Fs.Files[Path.Combine(SourceDir, "themes", "readme.txt")] = Filled(512, 3);
            Sut = new Installer(Paths(), Fs, Registry, Shortcuts, Scheduler, TaskFolders, Pipe, Prompt, Clock);
        }

        // Seeds an already-installed state directly into the fakes (independent of Installer).
        public Harness SeedInstalled()
        {
            var exe = Path.Combine(InstallDir, ExeName);
            Fs.Files[exe] = Filled(1000, 1);
            Fs.Files[Path.Combine(InstallDir, "OpenTurzx.Core.dll")] = Filled(2048, 2);
            Fs.Files[Path.Combine(InstallDir, "themes", "readme.txt")] = Filled(512, 3);
            Shortcuts.Items[Path.Combine(StartMenuDir, ShortcutName)] = new ShortcutInfo(exe, string.Empty, InstallDir);
            Registry.Keys[UninstallKey] = new Dictionary<string, object>
            {
                ["DisplayName"] = "OpenTURZX",
                ["UninstallString"] = $"\"{exe}\" --uninstall",
            };
            Registry.RunValues[RunValue] = $"\"{exe}\" --autostart";
            Scheduler.Stored = "<Task/>";
            Pipe.Running = true;
            Fs.Files[Path.Combine(SettingsDir, "settings.json")] = Filled(64, 9);
            Fs.Files[Path.Combine(SettingsDir, "recovery", "r.bin")] = Filled(16, 4);
            Fs.Files[ThemeFile] = Filled(32, 5);
            Fs.Files[UserNotes] = Filled(8, 6);
            return this;
        }
    }

    // ---- Install (S08 3.4 / INS1) ----

    [Fact]
    public void Install_CopiesAllSourceFiles_ToLocalProgramsDir()
    {
        var h = new Harness();

        int rc = h.Sut.Install(quiet: true);

        Assert.Equal(0, rc);
        Assert.True(h.Fs.FileExists(Path.Combine(InstallDir, ExeName)));
        Assert.True(h.Fs.FileExists(Path.Combine(InstallDir, "OpenTurzx.Core.dll")));
        Assert.True(h.Fs.FileExists(Path.Combine(InstallDir, "themes", "readme.txt")));
        Assert.Equal(3, h.Fs.ListFiles(InstallDir).Count);
        Assert.Equal(512, h.Fs.FileLength(Path.Combine(InstallDir, "themes", "readme.txt")));
    }

    [Fact]
    public void Install_CreatesPerUserStartMenuShortcut_TargetingInstalledExe()
    {
        var h = new Harness();

        int rc = h.Sut.Install(quiet: true);

        Assert.Equal(0, rc);
        var lnk = Path.Combine(StartMenuDir, ShortcutName);
        Assert.True(h.Shortcuts.Exists(lnk));
        var info = h.Shortcuts.Read(lnk);
        Assert.NotNull(info);
        Assert.Equal(Path.Combine(InstallDir, ExeName), info!.TargetPath);
        Assert.Equal(InstallDir, info.WorkingDirectory);
    }

    [Fact]
    public void Install_WritesUninstallKey_WithEveryListedValue()
    {
        var h = new Harness();

        int rc = h.Sut.Install(quiet: true);

        Assert.Equal(0, rc);
        var entry = h.Registry.ReadUninstallEntry(UninstallKey);
        Assert.NotNull(entry);
        var v = entry!;
        var exe = Path.Combine(InstallDir, ExeName);
        Assert.Equal("OpenTURZX", Get<string>(v, "DisplayName"));
        Assert.False(string.IsNullOrEmpty(Get<string>(v, "DisplayVersion")));
        Assert.Equal("Open-TURZX-OWM contributors", Get<string>(v, "Publisher"));
        Assert.Equal(InstallDir, Get<string>(v, "InstallLocation"));
        Assert.StartsWith(exe, Get<string>(v, "DisplayIcon"));
        Assert.Equal($"\"{exe}\" --uninstall", Get<string>(v, "UninstallString"));
        Assert.Equal($"\"{exe}\" --uninstall --quiet", Get<string>(v, "QuietUninstallString"));
        Assert.Equal(1, Get<int>(v, "NoModify"));
        Assert.Equal(1, Get<int>(v, "NoRepair"));
        // Source payload 1000 + 2048 + 512 = 3560 B -> ceiling to KB = 4 (ruling: ceiling).
        Assert.Equal(4, Get<int>(v, "EstimatedSize"));
    }

    [Fact]
    public void Install_Reinstall_IsIdempotent_OverwritesFiles_AndKeepsSingleShortcut()
    {
        var h = new Harness();
        Assert.Equal(0, h.Sut.Install(quiet: true));

        h.Fs.Files[Path.Combine(SourceDir, ExeName)] = Filled(2222, 7);
        int rc = h.Sut.Install(quiet: true);

        Assert.Equal(0, rc);
        Assert.Equal(2222, h.Fs.FileLength(Path.Combine(InstallDir, ExeName)));
        Assert.Single(h.Shortcuts.Items);
        Assert.NotNull(h.Registry.ReadUninstallEntry(UninstallKey));
    }

    [Fact]
    public void Install_WithRunningInstance_SendsExit_BeforeAnyCopy()
    {
        var h = new Harness();
        h.Pipe.Running = true;

        int rc = h.Sut.Install(quiet: true);

        Assert.Equal(0, rc);
        Assert.Contains("EXIT", h.Pipe.Commands);
        int exitAt = h.Journal.IndexOf("pipe:EXIT");
        int firstCopyAt = h.Journal.FindIndex(e => e.StartsWith("copy:", StringComparison.Ordinal));
        Assert.True(exitAt >= 0, "EXIT was not sent to the running instance");
        Assert.True(firstCopyAt > exitAt, "files were copied before the running instance was told to EXIT");
    }

    [Fact]
    public void Install_NeverTouches_AppDataSettingsDir()
    {
        var h = new Harness();
        var settings = Path.Combine(SettingsDir, "settings.json");
        h.Fs.Files[settings] = Filled(64, 9);

        int rc = h.Sut.Install(quiet: true);

        Assert.Equal(0, rc);
        Assert.True(h.Fs.FileExists(settings));
        Assert.Equal(64, h.Fs.FileLength(settings));
        Assert.DoesNotContain(h.Fs.CopyAttempts, p => Within(p, SettingsDir));
        Assert.DoesNotContain(h.Journal, e => e.Contains(SettingsDir, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Install_CopyFailure_ReturnsOne_AndStopsBeforeShortcutOrKey()
    {
        var h = new Harness();
        var exe = Path.Combine(InstallDir, ExeName);
        h.Fs.FailCopyTo = exe;

        int rc = h.Sut.Install(quiet: true);

        Assert.Equal(1, rc);
        Assert.Contains(exe, h.Fs.CopyAttempts);
        Assert.False(h.Shortcuts.Exists(Path.Combine(StartMenuDir, ShortcutName)));
        Assert.Null(h.Registry.ReadUninstallEntry(UninstallKey));
    }

    [Fact]
    public void Install_Failure_IsTraced_WithExceptionTypeOnly()
    {
        var h = new Harness();
        h.Fs.FailCopyTo = Path.Combine(InstallDir, ExeName);
        using var trace = new TraceCapture();

        Assert.Equal(1, h.Sut.Install(quiet: true));

        Assert.Contains("Install failed: IOException", trace.Text);
        Assert.DoesNotContain("simulated copy failure", trace.Text);
    }

    [Fact]
    public void Uninstall_Failure_IsTraced_WithExceptionTypeOnly()
    {
        var h = new Harness().SeedInstalled();
        h.Fs.FailDeleteDir = true;
        using var trace = new TraceCapture();

        Assert.Equal(1, h.Sut.Uninstall(quiet: true, SettingsChoice.Keep));

        Assert.Contains("Uninstall failed: IOException", trace.Text);
        Assert.DoesNotContain("simulated delete failure", trace.Text);
    }

    // ---- Uninstall (S08 3.4 / INS1) ----

    [Fact]
    public void Uninstall_SendsExit_ThenDeletesTask_AndTaskFolder()
    {
        var h = new Harness().SeedInstalled();

        int rc = h.Sut.Uninstall(quiet: true, SettingsChoice.Keep);

        Assert.Equal(0, rc);
        int exitAt = h.Journal.IndexOf("pipe:EXIT");
        int taskAt = h.Journal.IndexOf("task-delete");
        Assert.True(exitAt >= 0, "EXIT was not sent");
        Assert.True(taskAt > exitAt, "task deleted before EXIT was sent");
        Assert.Equal(1, h.Scheduler.DeleteCalls);
        Assert.Null(h.Scheduler.Stored);
        Assert.Contains(TaskFolder, h.TaskFolders.Deleted);
    }

    [Fact]
    public void Uninstall_RemovesLegacyRunValue_OnlyWhenItPointsToOurExe()
    {
        var ours = new Harness().SeedInstalled();
        Assert.Equal(0, ours.Sut.Uninstall(quiet: true, SettingsChoice.Keep));
        Assert.Null(ours.Registry.GetRunValue(RunValue));

        var other = new Harness().SeedInstalled();
        const string foreign = "\"D:\\Old\\OpenTURZX.exe\" --autostart";
        other.Registry.RunValues[RunValue] = foreign;
        Assert.Equal(0, other.Sut.Uninstall(quiet: true, SettingsChoice.Keep));
        Assert.Equal(foreign, other.Registry.GetRunValue(RunValue));
    }

    [Fact]
    public void Uninstall_DeletesShortcut_UninstallKey_AndInstallDir_ReturnsZero()
    {
        var h = new Harness().SeedInstalled();

        int rc = h.Sut.Uninstall(quiet: true, SettingsChoice.Keep);

        Assert.Equal(0, rc);
        Assert.False(h.Shortcuts.Exists(Path.Combine(StartMenuDir, ShortcutName)));
        Assert.Null(h.Registry.ReadUninstallEntry(UninstallKey));
        Assert.False(h.Fs.DirectoryExists(InstallDir));
        Assert.Empty(h.Fs.ListFiles(InstallDir));
    }

    [Fact]
    public void Uninstall_Interactive_DefaultsToKeepingSettings_WhenDeclined()
    {
        var h = new Harness().SeedInstalled();
        h.Prompt.Answer = false;

        int rc = h.Sut.Uninstall(quiet: false, SettingsChoice.Ask);

        Assert.Equal(0, rc);
        Assert.Single(h.Prompt.Questions);
        Assert.True(h.Fs.FileExists(Path.Combine(SettingsDir, "settings.json")));
        Assert.False(h.Fs.DirectoryExists(InstallDir));
    }

    [Fact]
    public void Uninstall_DeleteSettings_RemovesAppDataSettingsDir_WithoutAsking()
    {
        var h = new Harness().SeedInstalled();

        int rc = h.Sut.Uninstall(quiet: true, SettingsChoice.Delete);

        Assert.Equal(0, rc);
        Assert.Empty(h.Fs.ListFiles(SettingsDir));
        Assert.Empty(h.Prompt.Questions);
    }

    [Fact]
    public void Uninstall_NeverDeletesPaths_OutsideInstallDirOrSettingsDir()
    {
        var h = new Harness().SeedInstalled();

        int rc = h.Sut.Uninstall(quiet: true, SettingsChoice.Delete);

        Assert.Equal(0, rc);
        Assert.True(h.Fs.FileExists(ThemeFile), "manufacturer theme file was deleted");
        Assert.True(h.Fs.FileExists(UserNotes), "user file was deleted");
        var deleted = h.Journal
            .Where(e => e.StartsWith("rm:", StringComparison.Ordinal) || e.StartsWith("rmdir:", StringComparison.Ordinal))
            .Select(e => e.Substring(e.IndexOf(':') + 1))
            .ToList();
        Assert.NotEmpty(deleted);
        Assert.All(deleted, p => Assert.True(Within(p, InstallDir) || Within(p, SettingsDir), $"deleted outside scope: {p}"));
    }

    [Fact]
    public void Uninstall_Quiet_NeverPrompts_AndKeepsSettingsByDefault()
    {
        var h = new Harness().SeedInstalled();
        h.Prompt.Answer = true; // would delete settings if asked; quiet must not ask at all

        int rc = h.Sut.Uninstall(quiet: true, SettingsChoice.Ask);

        Assert.Equal(0, rc);
        Assert.Empty(h.Prompt.Questions);
        Assert.True(h.Fs.FileExists(Path.Combine(SettingsDir, "settings.json")));
        Assert.False(h.Fs.DirectoryExists(InstallDir));
    }

    // ---- LaunchArgs installer flags (INS1) ----

    [Fact]
    public void LaunchArgs_InstallAndQuiet_AreDetected()
    {
        var a = LaunchArgs.Parse(new[] { "--install", "--quiet" });

        Assert.True(a.Install);
        Assert.True(a.Quiet);
        Assert.False(a.Uninstall);
        Assert.False(a.HasError);
    }

    [Fact]
    public void LaunchArgs_UninstallWithSettingsFlags_AreDetected()
    {
        var keep = LaunchArgs.Parse(new[] { "--uninstall", "--keep-settings" });
        Assert.True(keep.Uninstall);
        Assert.True(keep.KeepSettings);
        Assert.False(keep.DeleteSettings);
        Assert.False(keep.HasError);

        var delete = LaunchArgs.Parse(new[] { "--uninstall", "--quiet", "--delete-settings" });
        Assert.True(delete.Uninstall);
        Assert.True(delete.Quiet);
        Assert.True(delete.DeleteSettings);
        Assert.False(delete.KeepSettings);
        Assert.False(delete.HasError);
    }
}
