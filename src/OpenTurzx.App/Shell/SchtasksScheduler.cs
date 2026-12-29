// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Shell;

// S08 AS1 schtasks.exe adapter.
public interface IProcessRunner
{
    (int ExitCode, string StdOut, string StdErr) Run(string file, IReadOnlyList<string> args);
}

public sealed class ProcessRunner : IProcessRunner
{
    private const int TimeoutMs = 15000;

    public (int ExitCode, string StdOut, string StdErr) Run(string file, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(file)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        var so = new StringBuilder();
        var se = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (so) so.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (se) se.AppendLine(e.Data); };
        p.Start();
        p.StandardInput.Close();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!p.WaitForExit(TimeoutMs))
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            throw new TimeoutException("schtasks.exe timed out after 15 s");
        }
        p.WaitForExit();
        lock (so) lock (se) return (p.ExitCode, so.ToString(), se.ToString());
    }
}

public sealed class SchtasksScheduler : ITaskSchedulerService
{
    public const string TaskName = @"\OpenTURZX\OpenTURZX Autostart";

    private readonly IProcessRunner _runner;

    public SchtasksScheduler(IProcessRunner runner) { _runner = runner; }

    private static string Exe =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");

    public void Create(string xml)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "openturzx-task-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(tmp, xml, new UnicodeEncoding(false, true));
            var r = _runner.Run(Exe, new[] { "/Create", "/TN", TaskName, "/XML", tmp, "/F" });
            if (r.ExitCode != 0)
            {
                var text = string.IsNullOrWhiteSpace(r.StdErr) ? r.StdOut : r.StdErr;
                text = text.Replace(tmp, "<task.xml>", StringComparison.OrdinalIgnoreCase).Trim();
                throw new InvalidOperationException($"schtasks /Create failed ({r.ExitCode}): {text}");
            }
        }
        finally
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public void Delete() => _runner.Run(Exe, new[] { "/Delete", "/TN", TaskName, "/F" });

    public string? QueryXml()
    {
        var r = _runner.Run(Exe, new[] { "/Query", "/TN", TaskName, "/XML" });
        return r.ExitCode == 0 ? r.StdOut : null;
    }
}
