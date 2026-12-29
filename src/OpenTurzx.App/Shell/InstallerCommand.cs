// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Shell.Windows;

namespace OpenTurzx.App.Shell;

// INS1 entry: composes the real adapters for --install / --uninstall. Runs before single-instance and UI.
public static class InstallerCommand
{
    // Test seams (title,text -> Yes?); null = real themed dialog.
    internal static Func<string, string, bool>? NoticeDialogOverride;
    internal static Func<string, string, bool>? ConfirmDialogOverride;

    public static int Run(LaunchArgs la, Func<string, string?> env, IUserPrompt? prompt = null)
    {
        try
        {
            if (la.Install && la.Uninstall) return 1;
            var suffix = env(InstallerEnvironmentResolver.SuffixVar) ?? string.Empty;
            var e = InstallerEnvironmentResolver.Resolve(env,
                AppContext.BaseDirectory.TrimEnd((char)92, '/'),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs));

            var fs = new WindowsInstallFileSystem();
            ITaskSchedulerService scheduler = e.TestMode ? new NoopScheduler() : new SchtasksScheduler(new ProcessRunner());
            ITaskFolderCleaner folders = e.TestMode ? new NoopTaskFolderCleaner() : new SchtasksFolderCleaner(new ProcessRunner());
            var permTasks = new OpenTurzx.Core.Helper.Windows.WindowsPermanentTasks();
            var permFs = new OpenTurzx.Core.Helper.Windows.WindowsPermanentFileSystem();
            var permId = new OpenTurzx.Core.Helper.Windows.WindowsPermanentIdentity();
            var permDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenTURZX", "Helper");
            var installer = new Installer(
                e.Paths, fs, new HkcuUninstallRegistry(e.RunKeyPath), new ShellLinkCreator(), scheduler, folders,
                new InstanceGateAdapter(new SingleInstance(SingleInstance.DefaultMutexName + suffix, SingleInstance.BuildPipeName() + suffix)),
                prompt ?? new MessageBoxPrompt(), new ThreadInstallClock(),
                new MutexInstanceProbe(SingleInstance.DefaultMutexName + suffix),
                permTasks, permFs, permId,
                new PermanentHelperUacRemoval(permTasks, permFs, permId, permDir, e.TestMode, la.Quiet,
                    new OpenTurzx.Core.Helper.Windows.ShellExecuteElevatedLauncher(), Environment.ProcessPath ?? string.Empty), permDir);

            if (la.Install) return installer.Install(la.Quiet);

            var choice = la.KeepSettings ? SettingsChoice.Keep : la.DeleteSettings ? SettingsChoice.Delete : SettingsChoice.Ask;
            int code = installer.Uninstall(la.Quiet, choice);
            if (code == 0) fs.StartDeferredCleanup();
            return code;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Installer failed: " + ex.Message);
            return 1;
        }
    }

    // Elevated side of --remove-permanent: exit code 0 only when Remove reports Ok.
    public static int RunRemovePermanent(PermanentHelperInstaller installer, string helperDir)
    {
        try { return installer.Remove(helperDir, PermanentHelperInstaller.HelperExeName).Code == PermanentHelperResultCode.Ok ? 0 : 1; }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Remove permanent helper failed: " + ex.Message);
            return 2;
        }
    }

    public static int RunRemovePermanentElevated()
    {
        var installer = new PermanentHelperInstaller(new OpenTurzx.Core.Helper.Windows.WindowsPermanentFileSystem(),
            new OpenTurzx.Core.Helper.Windows.WindowsPermanentTasks(), new OpenTurzx.Core.Helper.Windows.WindowsPermanentAcl(),
            new OpenTurzx.Core.Helper.Windows.WindowsPermanentIdentity());
        return RunRemovePermanent(installer, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenTURZX", "Helper"));
    }

    private sealed class NoopScheduler : ITaskSchedulerService
    {
        public void Create(string xml) { }
        public void Delete() { }
        public string? QueryXml() => null;
    }

    private sealed class NoopTaskFolderCleaner : ITaskFolderCleaner
    {
        public void DeleteFolder(string folderPath) { }
    }
}

// S34 item 6: ONE UAC launches this app's own exe with --remove-permanent (no cmd.exe, no user text on the command
// line). The elevated process runs PermanentHelperInstaller.Remove (target guard included). Success is verified
// afterwards and fails closed: own task gone AND (folder gone OR another Helper-* task keeps the folder).
// TestMode is a no-op (never elevates).
public sealed class PermanentHelperUacRemoval : IPermanentHelperElevation
{
    private readonly IPermanentHelperTasks _tasks;
    private readonly IPermanentHelperFileSystem _fs;
    private readonly IPermanentHelperIdentity _id;
    private readonly string _dir;
    private readonly bool _testMode;
    private readonly bool _quiet;
    private readonly IElevatedLauncher _launcher;
    private readonly string _appExePath;

    public PermanentHelperUacRemoval(IPermanentHelperTasks tasks, IPermanentHelperFileSystem fs, IPermanentHelperIdentity id,
        string dir, bool testMode, bool quiet, IElevatedLauncher launcher, string appExePath)
    {
        _tasks = tasks; _fs = fs; _id = id; _dir = dir; _testMode = testMode; _quiet = quiet;
        _launcher = launcher; _appExePath = appExePath;
    }

    public bool RunElevatedRemove()
    {
        if (_testMode) return true;
        try
        {
            var r = _launcher.Launch(new ElevatedLaunchRequest(_appExePath, "--remove-permanent"));
            if (r.Process is not IElevatedProcessExit exit) return false;
            if (!exit.WaitForExit(TimeSpan.FromSeconds(60))) return false;
            if (_tasks.Get(PermanentHelperInstaller.TaskPrefix + _id.UserSid()) is not null) return false;
            return !_fs.DirExists(_dir) || _tasks.ListNames(PermanentHelperInstaller.TaskPrefix).Count > 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Permanent helper removal failed: " + ex.Message);
            return false;
        }
    }

    public void Inform(string message)
    {
        System.Diagnostics.Trace.TraceWarning(message);
        if (_quiet || _testMode) return;
        InstallerDialogs.Notice("OpenTURZX", message);
    }
}

// Removes the (empty) \OpenTURZX\ task folder. Best effort: failures are logged only.
public sealed class SchtasksFolderCleaner : ITaskFolderCleaner
{
    private readonly IProcessRunner _runner;
    public SchtasksFolderCleaner(IProcessRunner runner) => _runner = runner;

    public void DeleteFolder(string folderPath)
    {
        try { _runner.Run("schtasks.exe", new[] { "/Delete", "/TN", folderPath.TrimEnd((char)92), "/F" }); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Task folder cleanup failed: " + ex.Message); }
    }
}

// Interactive "delete settings?" question; only reachable in non-quiet uninstall (never in tests).
public sealed class MessageBoxPrompt : IUserPrompt
{
    public bool Confirm(string question) => InstallerDialogs.Confirm("OpenTURZX", question);
}

// Themed installer dialogs. Failure to build or show never falls back to MessageBox: Confirm answers No, Notice is a no-op.
public static class InstallerDialogs
{

    internal static void Notice(string title, string text)
    {
        try
        {
            if (InstallerCommand.NoticeDialogOverride is { } o) { o(title, text); return; }
            Create(title, text, notice: true).ShowDialog();
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Installer notice failed: " + ex.Message); }
    }

    internal static bool Confirm(string title, string text)
    {
        try
        {
            if (InstallerCommand.ConfirmDialogOverride is { } o) return o(title, text);
            var w = Create(title, text, notice: false);
            w.ShowDialog();
            return w.Result == OpenTurzx.App.ViewModels.DialogButton.Ok;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Installer confirm failed: " + ex.Message);
            return false;
        }
    }

    private static OpenTurzx.App.Dialogs.DialogWindow Create(string title, string text, bool notice)
    {
        var loc = new OpenTurzx.Core.Localization.LocalizationService(ShellPaths.LocalizationFor(AppContext.BaseDirectory, "en"));
        var theme = ResolveTheme();
        return notice
            ? OpenTurzx.App.Dialogs.DialogWindow.CreateNotice(title, text, loc, theme)
            : OpenTurzx.App.Dialogs.DialogWindow.CreateConfirm(title, text, loc, theme);
    }

    private static ThemeMode ResolveTheme()
    {
        try
        {
            using var os = new WindowsOsThemeSource();
            return ThemeResolver.Resolve("auto", os);
        }
        catch (Exception) { return ThemeMode.Light; }
    }
}
