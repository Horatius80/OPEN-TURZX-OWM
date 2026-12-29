// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using OpenTurzx.App.Tests.Process;
using Xunit;

namespace OpenTurzx.App.Tests;

// Exe-level smoke (2026-11-15 regression: real OpenTURZX.exe crashed at startup with XamlParseException
// in InfoView/AboutView/SettingsView while view-level tests were green, because they merged resources
// differently than the real App). This runs the BUILT exe on a hidden desktop in test mode
// (instance suffix => NullDeviceRuntime) and asks it to visit every main page, open the editor and each
// Studio dialog once, then exit 0. --smoke is a new launch flag; until it exists the app ignores it and
// keeps running, so the wait times out and this test is RED.
[Collection("Views")]
public class AppSmokeTests
{
    private static readonly TimeSpan SmokeTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CrashTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void Smoke_Exe_NavigatesAllPagesAndDialogs_ExitsZero()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        Assert.True(File.Exists(exe), "built OpenTURZX.exe must exist: " + exe);

        var settingsDir = Path.Combine(Path.GetTempPath(), "otz-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        try
        {
            var args = "--smoke --no-activate --settings-dir \"" + settingsDir + "\"";
            using var p = HiddenDesktopProcess.Start(exe, args, "smoke-" + Guid.NewGuid().ToString("N"));
            var code = p.WaitForExit(SmokeTimeout);

            Assert.True(code.HasValue,
                "--smoke run did not exit within " + SmokeTimeout.TotalSeconds + " s (flag unimplemented or a page/dialog hangs)");
            Assert.Equal(0, code.Value);
        }
        finally
        {
            try { Directory.Delete(settingsDir, recursive: true); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // A54 / CRASH1: a forced InvalidOperationException("crash-test view-ctor") thrown inside a view
    // constructor during startup (test-only flag --crash-test=view-ctor, honoured only in test mode) must
    // exit 1 (not the CLR fatal 0xE0434352), write <settings>\logs\crash-*.txt naming the exception type,
    // and log an ERROR line to the rolling app log (<settings>\logs\app-*.log).
    // The flag does not exist yet, so this is RED until CRASH1 lands.
    [Fact]
    public void CrashTest_ViewCtorThrows_WritesCrashFileAndLog_ExitsOne()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        Assert.True(File.Exists(exe), "built OpenTURZX.exe must exist: " + exe);

        var settingsDir = Path.Combine(Path.GetTempPath(), "otz-crash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        try
        {
            var args = "--crash-test=view-ctor --no-activate --settings-dir \"" + settingsDir + "\"";
            using var p = HiddenDesktopProcess.Start(exe, args, "crash-" + Guid.NewGuid().ToString("N"));
            var code = p.WaitForExit(CrashTimeout);

            Assert.True(code.HasValue,
                "--crash-test run did not exit within " + CrashTimeout.TotalSeconds + " s (flag unimplemented or startup hangs)");
            Assert.Equal(1, code.Value);

            var logsDir = Path.Combine(settingsDir, "logs");
            Assert.True(Directory.Exists(logsDir), "logs dir missing after crash: " + logsDir);

            var crashFiles = Directory.GetFiles(logsDir, "crash-*.txt");
            Assert.NotEmpty(crashFiles);
            var crashText = File.ReadAllText(crashFiles[0]);
            Assert.Contains("InvalidOperationException", crashText);
            Assert.Contains("crash-test view-ctor", crashText);

            var errorLineFound = false;
            foreach (var logFile in Directory.GetFiles(logsDir, "app-*.log"))
            {
                foreach (var line in File.ReadAllLines(logFile))
                {
                    if (line.Contains(" ERROR ") && line.Contains("InvalidOperationException")) errorLineFound = true;
                }
            }
            Assert.True(errorLineFound, "rolling app log has no ERROR line naming InvalidOperationException");
        }
        finally
        {
            try { Directory.Delete(settingsDir, recursive: true); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // CRASH2: a forced InvalidOperationException("crash-test dispatcher-post") posted via
    // Dispatcher.BeginInvoke AFTER startup completes (test-only flag --crash-test=dispatcher-post, honoured
    // only in test mode). In --smoke mode any async error must fail the run: exit 1 and a crash-*.txt
    // containing the marker. The flag value is not implemented yet, so the app ignores it, the smoke run
    // exits 0 and this test is RED.
    [Fact]
    public void Smoke_PostStartupDispatcherError_ExitsOneAndWritesCrashFile()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        Assert.True(File.Exists(exe), "built OpenTURZX.exe must exist: " + exe);

        var settingsDir = Path.Combine(Path.GetTempPath(), "otz-smokecrash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        try
        {
            var args = "--smoke --crash-test=dispatcher-post --no-activate --settings-dir \"" + settingsDir + "\"";
            using var p = HiddenDesktopProcess.Start(exe, args, "smokecrash-" + Guid.NewGuid().ToString("N"));
            var code = p.WaitForExit(SmokeTimeout);

            Assert.True(code.HasValue,
                "--smoke --crash-test=dispatcher-post run did not exit within " + SmokeTimeout.TotalSeconds + " s (flag unimplemented or post-startup error swallowed)");
            Assert.Equal(1, code.Value);

            var logsDir = Path.Combine(settingsDir, "logs");
            Assert.True(Directory.Exists(logsDir), "logs dir missing after post-startup error: " + logsDir);
            var crashFiles = Directory.GetFiles(logsDir, "crash-*.txt");
            Assert.NotEmpty(crashFiles);
            var crashText = File.ReadAllText(crashFiles[0]);
            Assert.Contains("InvalidOperationException", crashText);
            Assert.Contains("crash-test dispatcher-post", crashText);
        }
        finally
        {
            try { Directory.Delete(settingsDir, recursive: true); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // CRASH2 guard: normal test mode (no --smoke) with --crash-test=dispatcher-post must keep running
    // (non-fatal dispatcher handling) while still writing a crash-*.txt containing the marker.
    // Expected to stay RED until the dispatcher-post test flag is implemented: the crash file is missing.
    [Fact]
    public void CrashTest_PostStartupDispatcherError_NonSmoke_KeepsRunningAndWritesCrashFile()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        Assert.True(File.Exists(exe), "built OpenTURZX.exe must exist: " + exe);

        var settingsDir = Path.Combine(Path.GetTempPath(), "otz-dispatcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        try
        {
            var args = "--crash-test=dispatcher-post --no-activate --settings-dir \"" + settingsDir + "\"";
            using var p = HiddenDesktopProcess.Start(exe, args, "dispatcher-" + Guid.NewGuid().ToString("N"));
            var earlyExit = p.WaitForExit(TimeSpan.FromSeconds(5));
            Assert.False(earlyExit.HasValue, "non-smoke run exited early with code " + earlyExit + " (non-fatal dispatcher error must not kill the app)");

            var logsDir = Path.Combine(settingsDir, "logs");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && (!Directory.Exists(logsDir) || Directory.GetFiles(logsDir, "crash-*.txt").Length == 0))
                System.Threading.Thread.Sleep(200);
            p.Kill();

            Assert.True(Directory.Exists(logsDir), "logs dir missing after post-startup dispatcher error: " + logsDir);
            var crashFiles = Directory.GetFiles(logsDir, "crash-*.txt");
            Assert.NotEmpty(crashFiles);
            Assert.Contains("crash-test dispatcher-post", File.ReadAllText(crashFiles[0]));
        }
        finally
        {
            try { Directory.Delete(settingsDir, recursive: true); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
