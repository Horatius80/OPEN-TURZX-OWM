// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Threading;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Fps.Windows;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Helper.Windows;

namespace OpenTurzx.Helper;

// S08 sec 2.2.1 HLP2: thin composition root over the same Core ETW pipeline the in-process EtwFpsSource uses.
internal static class Program
{
    internal static int Main(string[] args)
    {
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal; } catch { }
        using var etw = new EtwTraceSessionFactory();
        using var fans = LhmFanReader.CreateDefault();
        var clock = new WindowsFpsClock();
        var pipeline = new EtwHelperFpsPipeline(etw.Presents, clock);
        var host = new HelperHost(
            new NamedPipeHelperPipeFactory(ParseParentPid(args)),
            new ProcessParentMonitor(),
            new EtwHelperSessionFactory(etw),
            new EtwTraceSessionRegistry(),
            pipeline,
            clock,
            Environment.ProcessId,
            typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                is [System.Reflection.AssemblyInformationalVersionAttribute v, ..] ? v.InformationalVersion : "helper",
            new TimerHelperTickScheduler(),
            fans,
            new WindowsTokenIdentity(),
            new PipeNameProbe(),
            new ProcessImageProbe());
        return host.RunAsync(args, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static int? ParseParentPid(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--parent-pid" && int.TryParse(args[i + 1], out var pid))
            {
                return pid;
            }
        }

        return null;
    }
}
