// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using System.Xml.Linq;

namespace OpenTurzx.Core.Shell;

// S08 sec 3.1-3.2, ruling AS1.
public sealed record AutostartOptions(string ExePath, int DelaySec, string? Port, string UserId);

public static class AutostartTask
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static string Duration(int sec) =>
        sec >= 60 && sec % 60 == 0 ? $"PT{sec / 60}M" :
        sec >= 60 && sec % 60 != 0 ? $"PT{sec / 60}M{sec % 60}S" :
        $"PT{sec}S";

    public static string BuildXml(AutostartOptions options)
    {
        var delay = Math.Max(0, options.DelaySec);
        var args = string.IsNullOrEmpty(options.Port) ? "--autostart" : $"--autostart --port {options.Port}";
        var doc = new XDocument(
            new XElement(Ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(Ns + "Triggers",
                    new XElement(Ns + "LogonTrigger",
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "UserId", options.UserId),
                        new XElement(Ns + "Delay", Duration(delay)))),
                new XElement(Ns + "Principals",
                    new XElement(Ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(Ns + "UserId", options.UserId),
                        new XElement(Ns + "LogonType", "InteractiveToken"),
                        new XElement(Ns + "RunLevel", "HighestAvailable"))),
                new XElement(Ns + "Settings",
                    new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(Ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(Ns + "StartWhenAvailable", "true"),
                    new XElement(Ns + "RestartOnFailure",
                        new XElement(Ns + "Interval", "PT1M"),
                        new XElement(Ns + "Count", "3"))),
                new XElement(Ns + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(Ns + "Exec",
                        new XElement(Ns + "Command", options.ExePath),
                        new XElement(Ns + "Arguments", args)))));
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" + doc.ToString(SaveOptions.None);
    }
}

public interface ITaskSchedulerService
{
    void Create(string xml);
    void Delete();
    string? QueryXml();
}

public enum AutostartReconcileResult
{
    NoChange,
    Created,
    Recreated,
    Deleted,
}

public sealed record AutostartApplyResult(bool Succeeded, string? Reason);

public static class AutostartReconciler
{
    public static AutostartReconcileResult Reconcile(bool enabled, AutostartOptions options, ITaskSchedulerService scheduler)
    {
        var current = scheduler.QueryXml();
        if (!enabled)
        {
            if (current is null) return AutostartReconcileResult.NoChange;
            scheduler.Delete();
            return AutostartReconcileResult.Deleted;
        }

        var wanted = AutostartTask.BuildXml(options);
        if (current is null)
        {
            scheduler.Create(wanted);
            return AutostartReconcileResult.Created;
        }

        if (SemanticallyEqual(current, wanted)) return AutostartReconcileResult.NoChange;
        scheduler.Create(wanted);
        return AutostartReconcileResult.Recreated;
    }

    private static (string Cmd, string Args, string Delay)? Parse(string xml)
    {
        try
        {
            var d = XDocument.Parse(xml.Trim().TrimStart('﻿'));
            var ns = d.Root!.Name.Namespace;
            var exec = d.Descendants(ns + "Exec").FirstOrDefault();
            var trig = d.Descendants(ns + "LogonTrigger").FirstOrDefault();
            var cmd = exec?.Element(ns + "Command")?.Value;
            if (cmd is null || trig is null) return null;
            var full = System.IO.Path.GetFullPath(cmd.Trim().Trim('"'));
            return (full, (exec!.Element(ns + "Arguments")?.Value ?? "").Trim(),
                (trig.Element(ns + "Delay")?.Value ?? "").Trim());
        }
        catch (Exception) { return null; }
    }

    private static bool SemanticallyEqual(string current, string wanted)
    {
        var a = Parse(current);
        var b = Parse(wanted);
        return a is not null && b is not null
            && string.Equals(a.Value.Cmd, b.Value.Cmd, StringComparison.OrdinalIgnoreCase)
            && a.Value.Args == b.Value.Args && a.Value.Delay == b.Value.Delay;
    }

    public static AutostartApplyResult Apply(bool enabled, AutostartOptions options, ITaskSchedulerService scheduler)
    {
        try
        {
            Reconcile(enabled, options, scheduler);
            return new AutostartApplyResult(true, null);
        }
        catch (Exception ex)
        {
            var msg = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            return new AutostartApplyResult(false, msg);
        }
    }
}
