// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Helper.Windows;

namespace OpenTurzx.App.Shell;

// S34 Design 3: IsPermanent -> run the registered task (no runas, no UAC) with the per-session args as its single
// parameter ($(Arg0)); otherwise (or ForceRunas) the per-start runas launcher (HLP8). A throwing probe/run = runas.
public sealed class PermanentTaskElevatedLauncher : IElevatedLauncher
{
    private readonly IElevatedLauncher _runas;
    private readonly Func<PermanentHelperProbe> _probe;
    private readonly Func<string, string, ElevatedLaunchResult> _runTask;
    private readonly string _taskName;

    public PermanentTaskElevatedLauncher(IElevatedLauncher runas, Func<PermanentHelperProbe> probe,
        Func<string, string, ElevatedLaunchResult> runTask, string taskName)
    {
        _runas = runas;
        _probe = probe;
        _runTask = runTask;
        _taskName = taskName;
    }

    public ElevatedLaunchResult Launch(ElevatedLaunchRequest request)
    {
        if (request.ForceRunas) return _runas.Launch(request);
        try
        {
            if (_probe().IsPermanent)
            {
                var r = _runTask(_taskName, request.Arguments);
                if (r.Process is not null && r.Win32Error == 0) return r with { ViaTask = true };
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException
            or ArgumentException or System.IO.FileNotFoundException)
        {
            // task unavailable or its helper already gone: fall through to runas
            System.Diagnostics.Trace.TraceWarning("helper task not used: " + ex.GetType().Name);
        }
        return _runas.Launch(request);
    }
}

// Real task runner: Task Scheduler 2.0 late-bound COM, IRegisteredTask.Run(args) -> IRunningTask.EnginePID. Not run in tests.
public static class RegisteredTaskRunner
{
    public static ElevatedLaunchResult Run(string taskName, string args)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler unavailable");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        dynamic task = service.GetFolder("\\").GetTask(taskName);
        dynamic running = task.Run(args);
        int pid = (int)running.EnginePID;
        return new ElevatedLaunchResult(new ElevatedProcessHandle(Process.GetProcessById(pid)), 0);
    }
}
