// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Process;

// Tier-2 process lifecycle tests (S08 sec 2.1 / 2.5, PM2-PM4). Every test runs the built exe on a
// private hidden desktop with --no-activate, a temp --settings-dir and a unique instance suffix.
[Collection("Process")]
public class ProcessLifecycleTests
{
    private static string NewSettingsDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "OpenTurzxLifecycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void FirstInstance_StaysAlive_AndWritesSettingsFile()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        var suffix = Guid.NewGuid().ToString("N");
        var settingsDir = NewSettingsDir();
        try
        {
            using var first = HiddenDesktopProcess.Start(exe,
                $"--no-activate --settings-dir \"{settingsDir}\"", suffix);
            try
            {
                var early = first.WaitForExit(TimeSpan.FromSeconds(3));
                Assert.Null(early); // still running after 3 s
                Assert.True(File.Exists(Path.Combine(settingsDir, "settings.json")),
                    "settings.json must be created in --settings-dir on first start (PM4)");
            }
            finally
            {
                first.Kill();
            }
        }
        finally
        {
            TryDeleteDir(settingsDir);
        }
    }

    [Fact]
    public void SecondInstance_SameSuffix_ExitsZero_AndFirstStaysAlive()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        var suffix = Guid.NewGuid().ToString("N");
        var settingsDir = NewSettingsDir();
        try
        {
            using var first = HiddenDesktopProcess.Start(exe,
                $"--no-activate --settings-dir \"{settingsDir}\"", suffix);
            try
            {
                Assert.Null(first.WaitForExit(TimeSpan.FromSeconds(3)));

                using var second = HiddenDesktopProcess.Start(exe,
                    $"--no-activate --settings-dir \"{settingsDir}\"", suffix);
                try
                {
                    var secondCode = second.WaitForExit(TimeSpan.FromSeconds(5));
                    Assert.NotNull(secondCode); // exited within 5 s
                    Assert.Equal(0, secondCode);
                }
                finally
                {
                    second.Kill();
                }

                Assert.Null(first.WaitForExit(TimeSpan.FromSeconds(1))); // first still alive
            }
            finally
            {
                first.Kill();
            }
        }
        finally
        {
            TryDeleteDir(settingsDir);
        }
    }

    [Fact]
    public void PipeExitCommand_WithSuffixedPipe_RepliesOk_AndFirstExitsZero()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        var suffix = Guid.NewGuid().ToString("N");
        var settingsDir = NewSettingsDir();
        try
        {
            using var first = HiddenDesktopProcess.Start(exe,
                $"--no-activate --settings-dir \"{settingsDir}\"", suffix);
            try
            {
                Assert.Null(first.WaitForExit(TimeSpan.FromSeconds(3)));

                using var control = new SingleInstance(
                    SingleInstance.DefaultMutexName + suffix,
                    SingleInstance.BuildPipeName() + suffix);
                var reply = control.Send("EXIT");
                Assert.Equal("OK", reply.Reply);

                var code = first.WaitForExit(TimeSpan.FromSeconds(6));
                Assert.NotNull(code); // exited within 6 s
                Assert.Equal(0, code);
            }
            finally
            {
                first.Kill();
            }
        }
        finally
        {
            TryDeleteDir(settingsDir);
        }
    }

    [Fact]
    public void Autostart_StaysAlive_AndShowsNoVisibleTopLevelWindow()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        var suffix = Guid.NewGuid().ToString("N");
        var settingsDir = NewSettingsDir();
        try
        {
            using var p = HiddenDesktopProcess.Start(exe,
                $"--autostart --no-activate --settings-dir \"{settingsDir}\"", suffix);
            try
            {
                Assert.Null(p.WaitForExit(TimeSpan.FromSeconds(3))); // still alive after 3 s
                Assert.Equal(0, p.CountVisibleTopLevelWindows());
            }
            finally
            {
                p.Kill();
            }
        }
        finally
        {
            TryDeleteDir(settingsDir);
        }
    }
}
