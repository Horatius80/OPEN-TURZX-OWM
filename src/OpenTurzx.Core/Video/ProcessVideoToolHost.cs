// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace OpenTurzx.Core.Video;

public sealed class ProcessVideoToolHost : IVideoToolHost
{
    public const int CancelledExitCode = -1;
    private const int OutputCap = 65536;

    private readonly object _lock = new();
    private Process? _current;
    private bool _cancelled;
    private bool _sessionCancelled;

    public IProgress<double>? Progress { get; set; }

    public bool WasCancelled
    {
        get { lock (_lock) return _cancelled; }
    }

    public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
    {
        var outDir = ConvertOutputPath(args);
        if (outDir is not null) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outDir))!);
        using var p = new Process { StartInfo = CreateStartInfo(exePath, args) };
        var so = new StringBuilder();
        var se = new StringBuilder();
        p.OutputDataReceived += (_, e) => Append(so, e.Data);
        var progress = Progress;
        var parser = new FfmpegProgressParser();
        var progressLock = new object();
        double lastReported = -1;
        bool faulted = false;
        p.ErrorDataReceived += (_, e) =>
        {
            Append(se, e.Data);
            if (progress is null) return;
            lock (progressLock)
            {
                if (faulted || !parser.TryFeed(e.Data, out var percent)) return;
                lastReported = percent;
                try { progress.Report(percent); }
                catch (Exception) { faulted = true; }
            }
        };
        lock (_lock)
        {
            _cancelled = _sessionCancelled;
            if (_cancelled) return new VideoToolOutput(CancelledExitCode, "", "");
        }
        p.Start();
        lock (_lock)
        {
            _current = p;
            if (_sessionCancelled) Cancel();
        }
        try
        {
            p.StandardInput.Close();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (timeout is null) p.WaitForExit();
            else if (!p.WaitForExit((int)timeout.Value.TotalMilliseconds))
            {
                KillTree(p);
                p.WaitForExit();
                throw new TimeoutException("video tool timed out after " + timeout.Value.TotalSeconds + " s");
            }
            p.WaitForExit();
            int code = WasCancelled ? CancelledExitCode : p.ExitCode;
            if (progress is not null && code == 0)
            {
                lock (progressLock)
                {
                    if (!faulted && parser.HasDuration && lastReported < 100)
                    {
                        try { progress.Report(100); }
                        catch (Exception) { faulted = true; }
                    }
                }
            }
            lock (so) lock (se) return new VideoToolOutput(code, so.ToString(), se.ToString());
        }
        finally
        {
            lock (_lock) _current = null;
        }
    }

    public bool FileExists(string path) => File.Exists(path);

    public void DeleteFile(string path) => File.Delete(path);

    public void Cancel()
    {
        lock (_lock)
        {
            var p = _current;
            if (p is null) return;
            _cancelled = true;
            try
            {
                p.CloseMainWindow();
                if (!p.HasExited) p.Kill(true);
            }
            catch (InvalidOperationException) { }
        }
    }

    // Cancel that also stops every later Run on this host (e.g. between probe and convert).
    public void CancelSession()
    {
        lock (_lock)
        {
            _sessionCancelled = true;
            Cancel();
        }
    }

    public static ProcessStartInfo CreateStartInfo(string exePath, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    public static string? ConvertOutputPath(IReadOnlyList<string> args)
        => args.Count >= 2 && args[^1] == "-y" ? args[^2] : null;

    private static void Append(StringBuilder sb, string? line)
    {
        if (line is null) return;
        lock (sb)
        {
            sb.AppendLine(line);
            if (sb.Length > OutputCap) sb.Remove(0, sb.Length - OutputCap);
        }
    }

    private static void KillTree(Process p)
    {
        try { p.Kill(true); } catch (InvalidOperationException) { }
    }
}
