// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using OpenTurzx.Core.Video;
using Xunit;

namespace OpenTurzx.Core.Tests.Video;

// T199: ProcessVideoToolHost against cmd.exe stubs (no real ffmpeg, no window).
public class VideoImportProcessHostTests : IDisposable
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t199-" + Guid.NewGuid().ToString("N"));

    public VideoImportProcessHostTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        for (int i = 0; i < 20; i++)
        {
            try { Directory.Delete(_dir, true); return; }
            catch (IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }

    private static void AssertDeletable(string file)
    {
        for (int i = 0; i < 20; i++)
        {
            try { File.Delete(file); return; }
            catch (IOException) { Thread.Sleep(100); }
        }
        File.Delete(file);
    }

    private sealed class Bg
    {
        public Thread T = null!;
        public VideoToolOutput? Result;
        public Exception? Error;
        public bool Join(TimeSpan t) => T.Join(t);
    }

    private static Bg StartRun(ProcessVideoToolHost host, string marker)
    {
        var bg = new Bg();
        bg.T = new Thread(() =>
        {
            try { bg.Result = host.Run(Cmd, new[] { "/c", "ping -n 30 127.0.0.1 > " + marker }, null); }
            catch (Exception ex) { bg.Error = ex; }
        });
        bg.T.Start();
        for (int i = 0; i < 50 && !File.Exists(marker); i++) Thread.Sleep(100);
        Thread.Sleep(500);
        return bg;
    }

    [Fact]
    public void NonZeroExitReturnedNotThrown()
    {
        var o = new ProcessVideoToolHost().Run(Cmd, new[] { "/c", "exit 3" }, null);
        Assert.Equal(3, o.ExitCode);
    }

    [Fact]
    public void CapturesStdoutAndStderr()
    {
        var o = new ProcessVideoToolHost().Run(Cmd, new[] { "/c", "echo out1& echo err1 1>&2" }, null);
        Assert.Equal(0, o.ExitCode);
        Assert.Contains("out1", o.StdOut);
        Assert.Contains("err1", o.StdErr);
    }

    [Fact]
    public void MissingExeThrowsWin32Exception()
    {
        Assert.Throws<Win32Exception>(() =>
            new ProcessVideoToolHost().Run(Path.Combine(_dir, "nope.exe"), new[] { "x" }, null));
    }

    [Fact]
    public void ArgumentWithSpacesPassesIntact()
    {
        var o = new ProcessVideoToolHost().Run(Cmd, new[] { "/c", "echo", "a b" }, null);
        Assert.Contains("a b", o.StdOut);
    }

    [Fact]
    public void StderrFloodCompletesKeepsTailAndCap()
    {
        var sw = Stopwatch.StartNew();
        var o = new ProcessVideoToolHost().Run(Cmd,
            new[] { "/c", "for /L %i in (1,1,5000) do @echo %i-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx 1>&2" }, null);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20));
        Assert.Equal(0, o.ExitCode);
        Assert.True(o.StdErr.Length <= 65536);
        Assert.True(o.StdErr.Length > 1000);
        Assert.Contains("5000-xxx", o.StdErr);
        Assert.DoesNotContain("\n1-xxx", "\n" + o.StdErr.TrimStart());
    }

    [Fact]
    public void TimeoutThrowsAndKillsTree()
    {
        var marker = Path.Combine(_dir, "ping.txt");
        var sw = Stopwatch.StartNew();
        Assert.Throws<TimeoutException>(() => new ProcessVideoToolHost().Run(Cmd,
            new[] { "/c", "ping -n 30 127.0.0.1 > " + marker }, TimeSpan.FromMilliseconds(500)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        AssertDeletable(marker);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void NullTimeoutDoesNotTimeOutOneSecondRun()
    {
        var o = new ProcessVideoToolHost().Run(Cmd, new[] { "/c", "ping -n 2 127.0.0.1 >nul" }, null);
        Assert.Equal(0, o.ExitCode);
    }

    [Fact]
    public void CancelMidRunReturnsMinusOneAndKillsTree()
    {
        var host = new ProcessVideoToolHost();
        var marker = Path.Combine(_dir, "pingc.txt");
        var sw = Stopwatch.StartNew();
        var t = StartRun(host, marker);
        host.Cancel();
        Assert.True(t.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(t.Error);
        Assert.Equal(ProcessVideoToolHost.CancelledExitCode, t.Result!.ExitCode);
        Assert.Equal(-1, t.Result.ExitCode);
        Assert.True(host.WasCancelled);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        AssertDeletable(marker);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void CancelWithoutRunIsNoOp()
    {
        var host = new ProcessVideoToolHost();
        host.Cancel();
        Assert.False(host.WasCancelled);
    }

    [Fact]
    public void CancelAfterFinishedRunHasNoEffectAndFlagResetsOnNextRun()
    {
        var host = new ProcessVideoToolHost();
        Assert.Equal(0, host.Run(Cmd, new[] { "/c", "exit 0" }, null).ExitCode);
        host.Cancel();
        Assert.False(host.WasCancelled);

        var marker = Path.Combine(_dir, "pingr.txt");
        var t = StartRun(host, marker);
        host.Cancel();
        Assert.True(t.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(t.Error);
        Assert.True(host.WasCancelled);
        Assert.Equal(0, host.Run(Cmd, new[] { "/c", "exit 0" }, null).ExitCode);
        Assert.False(host.WasCancelled);
        AssertDeletable(marker);
    }

    [Fact]
    public void CancelSessionBetweenRuns_NextRunNotStarted()
    {
        var host = new ProcessVideoToolHost();
        Assert.Equal(0, host.Run(Cmd, new[] { "/c", "exit 0" }, null).ExitCode);
        host.CancelSession();

        var marker = Path.Combine(_dir, "convert.txt");
        var o = host.Run(Cmd, new[] { "/c", "echo x> " + marker }, null);

        Assert.Equal(ProcessVideoToolHost.CancelledExitCode, o.ExitCode);
        Assert.Equal("", o.StdOut);
        Assert.Equal("", o.StdErr);
        Assert.False(File.Exists(marker));
        Assert.True(host.WasCancelled);
    }

    [Fact]
    public void CancelSession_NewHostStartsClean()
    {
        var cancelled = new ProcessVideoToolHost();
        cancelled.CancelSession();

        var host = new ProcessVideoToolHost();
        Assert.Equal(3, host.Run(Cmd, new[] { "/c", "exit 3" }, null).ExitCode);
        Assert.False(host.WasCancelled);
    }

    [Fact]
    public void ConvertOutputPathTakesArgBeforeY()
    {
        Assert.Equal("out.mp4", ProcessVideoToolHost.ConvertOutputPath(new[] { "-i", "a", "-f", "mp4", "out.mp4", "-y" }));
    }

    [Fact]
    public void ConvertOutputPathNullWhenNotConvert()
    {
        Assert.Null(ProcessVideoToolHost.ConvertOutputPath(new[] { "-v", "error", "x.mp4" }));
        Assert.Null(ProcessVideoToolHost.ConvertOutputPath(Array.Empty<string>()));
        Assert.Null(ProcessVideoToolHost.ConvertOutputPath(new[] { "-y" }));
    }

    [Fact]
    public void RunCreatesMissingNestedOutputDirOnConvert()
    {
        var outFile = Path.Combine(_dir, "a", "b c", "o.mp4");
        new ProcessVideoToolHost().Run(Cmd, new[] { "/c", "rem", outFile, "-y" }, null);
        Assert.True(Directory.Exists(Path.Combine(_dir, "a", "b c")));
    }

    [Fact]
    public void RunWithExistingOutputDirIsFine()
    {
        var outFile = Path.Combine(_dir, "o.mp4");
        var o = new ProcessVideoToolHost().Run(Cmd, new[] { "/c", "rem", outFile, "-y" }, null);
        Assert.Equal(0, o.ExitCode);
    }

    [Fact]
    public void ProbeDoesNotCreateDirs()
    {
        var p = Path.Combine(_dir, "probe", "x.mp4");
        new ProcessVideoToolHost().Run(Cmd, new[] { "/c", "rem", p }, null);
        Assert.False(Directory.Exists(Path.Combine(_dir, "probe")));
    }

    [Fact]
    public void DeleteFileMissingNoThrowExistingDeleted()
    {
        var host = new ProcessVideoToolHost();
        var f = Path.Combine(_dir, "d.txt");
        host.DeleteFile(f);
        File.WriteAllText(f, "x");
        Assert.True(host.FileExists(f));
        host.DeleteFile(f);
        Assert.False(host.FileExists(f));
    }

    [Fact]
    public void DeleteFileLockedThrowsIOException()
    {
        var f = Path.Combine(_dir, "l.txt");
        File.WriteAllText(f, "x");
        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Throws<IOException>(() => new ProcessVideoToolHost().DeleteFile(f));
    }

    [Fact]
    public void CreateStartInfoIsHiddenRedirectedArgumentList()
    {
        var args = new[] { "-i", "a b", "x\"y" };
        var psi = ProcessVideoToolHost.CreateStartInfo(Cmd, args);
        Assert.Equal(Cmd, psi.FileName);
        Assert.True(psi.CreateNoWindow);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.RedirectStandardOutput);
        Assert.True(psi.RedirectStandardError);
        Assert.True(psi.RedirectStandardInput);
        Assert.Equal(ProcessWindowStyle.Hidden, psi.WindowStyle);
        Assert.Equal(args, psi.ArgumentList);
        Assert.True(string.IsNullOrEmpty(psi.Arguments));
        Assert.Equal(System.Text.Encoding.UTF8.WebName, psi.StandardOutputEncoding!.WebName);
        Assert.Equal(System.Text.Encoding.UTF8.WebName, psi.StandardErrorEncoding!.WebName);
    }
}
