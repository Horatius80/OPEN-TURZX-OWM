// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Shell;

// Disposing it does not end the process.
internal interface IUpdateProcess : IDisposable
{
    string? ProgramPath { get; }
    DateTime StartTime { get; }
    bool WaitForExit(TimeSpan time);

    // Also ends the processes it started.
    void Stop();
}

internal interface IUpdateSignal : IDisposable
{
    bool Wait(TimeSpan time);
}

internal interface IApplyUpdateSystem
{
    DateTime OwnStartTime { get; }
    IUpdateProcess? OpenParent(int pid);
    bool IsEditorOpen(string folder);
    bool SignalReady(int parentPid);

    // Returns null when another instance keeps running. The result must be disposed on the same thread.
    IDisposable? HoldInstance(TimeSpan wait);
    IUpdateSignal? CreateSuccessSignal();
    IUpdateProcess? StartProgram(string path, string arguments);
    void Pause(TimeSpan time);
}

// Runs from the unpacked package, replaces the files of the app that started it and starts the app again.
// When the new version does not report success, the old version is put back. Everything runs on one thread,
// because the single-instance mutex belongs to the thread that took it.
internal sealed class ApplyUpdateCommand(IApplyUpdateSystem system, string programPath, string stagingRoot, string version,
    string logFile, TimeProvider? clock = null)
{
    public const int Updated = 0, NotUpdated = 1, MixedFolder = 2;

    private const string ProgramName = "OpenTURZX.exe";
    private const int RollbackTries = 5;
    private static readonly TimeSpan ParentLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan InstanceLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SuccessLimit = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan SuccessPoll = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RollbackPause = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private IDisposable? _instance;
    private IUpdateSignal? _signal;
    private IUpdateProcess? _app;
    private bool _replaced;
    private bool _committed;

    public static string ReadyEventName(int parentPid) =>
        @"Local\OpenTURZX.UpdateReady." + parentPid.ToString(CultureInfo.InvariantCulture);

    public static string SuccessEventName(string suffix) => @"Local\OpenTURZX.Updated" + suffix;

    // Never throws, because the app would show a crash window.
    public static int Start(LaunchArgs la, string suffix)
    {
        try
        {
            string log = Path.Combine(la.SettingsDir ?? ShellPaths.DefaultSettingsDir(), "logs", "update.log");
            return new ApplyUpdateCommand(new WindowsUpdateSystem(suffix), Environment.ProcessPath ?? "",
                UpdateStaging.DefaultRoot, AppVersion(), log).Run(la.ParentPid);
        }
        catch (Exception ex)
        {
            Trace.TraceError("Update could not run: " + ex);
            return NotUpdated;
        }
    }

    public int Run(int? parentPid)
    {
        Log("Update to version " + version + " requested.");
        string target;
        UpdateSwap swap;
        try
        {
            if (Prepare(parentPid) is not { } prepared) return NotUpdated;
            (target, swap) = prepared;
        }
        catch (Exception ex)
        {
            Log("Refused: " + ex.GetType().Name + ".");
            return NotUpdated;
        }

        try
        {
            return Replace(target, swap);
        }
        finally
        {
            ReleaseInstance();
            _signal?.Dispose();
            _app?.Dispose();
        }
    }

    // Checks everything and waits until the old app has ended. Returns null when the update must not run.
    private (string Target, UpdateSwap Swap)? Prepare(int? parentPid)
    {
        if (parentPid is not int pid) return Refuse("the parent process is not given");

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingRoot));
        string source = Path.GetDirectoryName(Path.GetFullPath(programPath)) ?? "";
        string package = Path.GetDirectoryName(source) ?? "";
        if (!SamePath(source, UpdateStaging.ProgramFolder(package)) || !SamePath(Path.GetDirectoryName(package), root))
            return Refuse("this program is not in the update folder");

        using IUpdateProcess? parent = system.OpenParent(pid);
        if (parent is null) return Refuse("the parent process was not found");

        // A process that got the number of an ended parent is always younger than this one.
        if (parent.StartTime > system.OwnStartTime) return Refuse("the parent process is younger than this one");

        string? parentPath = parent.ProgramPath;
        if (parentPath is null || !SamePath(Path.GetFileName(parentPath), ProgramName) || !File.Exists(parentPath))
            return Refuse("the parent process is not the app");
        string target = Path.GetDirectoryName(Path.GetFullPath(parentPath))!;
        if ((target + "\\").StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            return Refuse("the app is in the update folder");
        var swap = new UpdateSwap(source, target, Log);

        if (!system.SignalReady(pid)) return Refuse("the app does not wait for the update");
        Log("Ready. Waiting for the app in " + target + " to end.");
        if (!parent.WaitForExit(ParentLimit))
        {
            Log("The app did not end. Nothing was changed.");
            return null;
        }
        return (target, swap);
    }

    private (string Target, UpdateSwap Swap)? Refuse(string reason)
    {
        Log("Refused: " + reason + ".");
        return null;
    }

    private int Replace(string target, UpdateSwap swap)
    {
        string program = Path.Combine(target, ProgramName);
        Attempt(() => TryUpdate(target, program, swap));
        if (_committed) return Updated;

        if (_replaced)
        {
            // The app may have ended while processes it started still run.
            if (_app is not null) Attempt(_app.Stop);
            if (_instance is null) Attempt(() => HoldInstance());
            if (!Restore(swap)) return MixedFolder;
        }

        ReleaseInstance();
        Log("Starting the old version.");
        Attempt(() =>
        {
            using IUpdateProcess? old = system.StartProgram(program, "--update-failed");
            if (old is null) Log("The old version could not be started.");
        });
        return NotUpdated;
    }

    // On return, the fields tell how far the update came.
    private void TryUpdate(string target, string program, UpdateSwap swap)
    {
        if (!HoldInstance()) return;
        if (system.IsEditorOpen(target))
        {
            Log("The theme editor is open. Nothing was changed.");
            return;
        }
        _signal = system.CreateSuccessSignal();
        if (_signal is null)
        {
            Log("The success event could not be created. Nothing was changed.");
            return;
        }

        // Set before the swap, so an unexpected error inside it is rolled back too.
        _replaced = true;
        UpdateSwapResult result = swap.Apply();
        Log("Replacing the files: " + result + ".");
        if (result == UpdateSwapResult.RollbackFailed) Log("The program folder may hold a mix of both versions.");
        else if (result != UpdateSwapResult.Ok) _replaced = false;
        if (result != UpdateSwapResult.Ok) return;

        Log("Starting the new version.");
        ReleaseInstance();
        _app = system.StartProgram(program, "--updated " + version);
        if (_app is null)
        {
            Log("The new version could not be started.");
            return;
        }
        if (!WaitForSuccess(_app, _signal)) return;

        _committed = true;
        Log("The new version reported success.");
        swap.Commit();
    }

    private bool WaitForSuccess(IUpdateProcess app, IUpdateSignal signal)
    {
        long start = _clock.GetTimestamp();
        while (!signal.Wait(SuccessPoll))
        {
            bool exited = app.WaitForExit(TimeSpan.Zero);
            if (!exited && _clock.GetElapsedTime(start) < SuccessLimit) continue;

            // The report can come between the wait and this check.
            if (signal.Wait(TimeSpan.Zero)) return true;
            Log(exited ? "The new version ended without reporting success." : "The new version did not report success in time.");
            return false;
        }
        return true;
    }

    private bool Restore(UpdateSwap swap)
    {
        bool restored = false;
        for (int i = 1; ; i++)
        {
            Attempt(() => restored = swap.Rollback());
            if (restored)
            {
                Log("The old files are back.");
                return true;
            }
            if (i == RollbackTries) break;
            Log("Some old files could not be restored yet.");
            system.Pause(RollbackPause);
        }
        Log("The old files could not be restored. The program folder may hold a mix of both versions.");
        return false;
    }

    private bool HoldInstance()
    {
        _instance = system.HoldInstance(InstanceLimit);
        if (_instance is null) Log("Another instance of the app is running.");
        return _instance is not null;
    }

    private void ReleaseInstance()
    {
        _instance?.Dispose();
        _instance = null;
    }

    // An unexpected error must not skip the steps that bring the old version back.
    private void Attempt(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log("Unexpected error: " + ex.GetType().Name + ".");
        }
    }

    private void Log(string text)
    {
        string time = _clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
            File.AppendAllText(logFile, time + " " + text + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Update log could not be written: " + ex.GetType().Name + ": " + text);
        }
    }

    private static bool SamePath(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string AppVersion()
    {
        Assembly assembly = typeof(ApplyUpdateCommand).Assembly;
        string? info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string text = !string.IsNullOrWhiteSpace(info) ? info
            : assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "0";
        int plus = text.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? text[..plus] : text;
    }
}

internal sealed class WindowsUpdateSystem(string suffix) : IApplyUpdateSystem
{
    private const string EditorProcessName = "OpenTURZX.EditorApp";

    public DateTime OwnStartTime
    {
        get
        {
            using Process own = Process.GetCurrentProcess();
            return own.StartTime.ToUniversalTime();
        }
    }

    public IUpdateProcess? OpenParent(int pid) => Open(() => Process.GetProcessById(pid));

    public IUpdateProcess? StartProgram(string path, string arguments) => Open(() => Process.Start(
        new ProcessStartInfo(path, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) }));

    // An editor whose folder cannot be read counts as open.
    public bool IsEditorOpen(string folder)
    {
        bool open = false;
        foreach (Process process in Process.GetProcessesByName(EditorProcessName))
        {
            using var editor = new WindowsProcess(process);
            try
            {
                string? path = editor.ProgramPath;
                open |= path is null
                    ? !process.HasExited
                    : string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase);
            }
            catch (InvalidOperationException)
            {
                Trace.TraceInformation("The theme editor has just ended.");
            }
            catch (Win32Exception ex)
            {
                Trace.TraceWarning("The theme editor could not be checked: " + ex.NativeErrorCode);
                open = true;
            }
        }
        return open;
    }

    // The app creates the event. An event that did not exist before means that no app waits for it.
    public bool SignalReady(int parentPid)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset,
            ApplyUpdateCommand.ReadyEventName(parentPid), out bool createdNew);
        return !createdNew && ready.Set();
    }

    public IDisposable? HoldInstance(TimeSpan wait)
    {
        var instance = new SingleInstance(SingleInstance.DefaultMutexName + suffix, SingleInstance.BuildPipeName() + suffix);
        if (instance.TryAcquire(wait)) return instance;
        instance.Dispose();
        return null;
    }

    public IUpdateSignal? CreateSuccessSignal()
    {
        var success = new EventWaitHandle(false, EventResetMode.ManualReset,
            ApplyUpdateCommand.SuccessEventName(suffix), out bool createdNew);
        if (createdNew) return new WindowsSignal(success);
        success.Dispose();
        return null;
    }

    public void Pause(TimeSpan time) => Thread.Sleep(time);

    private static WindowsProcess? Open(Func<Process?> open)
    {
        Process? process = null;
        try
        {
            process = open();
            if (process is null) return null;

            // The open handle keeps the process number from being used again.
            _ = process.SafeHandle;
            return new WindowsProcess(process);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            Trace.TraceWarning("Process could not be opened: " + ex.GetType().Name);
            process?.Dispose();
            return null;
        }
    }

    private sealed class WindowsSignal(EventWaitHandle success) : IUpdateSignal
    {
        public bool Wait(TimeSpan time) => success.WaitOne(time);
        public void Dispose() => success.Dispose();
    }

    private sealed class WindowsProcess(Process process) : IUpdateProcess
    {
        private const int MaxPath = 32768;
        private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(5);

        // Null when the process has ended.
        public string? ProgramPath
        {
            get
            {
                var path = new StringBuilder(MaxPath);
                int size = path.Capacity;
                return QueryFullProcessImageName(process.SafeHandle, 0, path, ref size) ? path.ToString() : null;
            }
        }

        public DateTime StartTime => process.StartTime.ToUniversalTime();

        public bool WaitForExit(TimeSpan time) => process.WaitForExit(time);

        public void Stop()
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
            {
                // The app has already ended, or a part of it cannot be stopped.
                Trace.TraceWarning("The new version could not be stopped: " + ex.GetType().Name);
            }
            if (!process.WaitForExit(StopLimit)) Trace.TraceWarning("The new version is still running.");
        }

        public void Dispose() => process.Dispose();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder name, ref int size);
    }
}
