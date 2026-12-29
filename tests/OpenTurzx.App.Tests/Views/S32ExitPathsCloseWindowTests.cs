// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using OpenTurzx.App.Tests.Process;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S32 risk review of 87a991c: MainWindow.Closing cancels UNCONDITIONALLY and hides. Real exits must still
// close the window and end the process; only the user's X / Alt+F4 may hide.
//  (1) tray Exit -> AppBootstrap.Exit -> AppLifecycle.ExitAsync (same entry as the pipe EXIT command, used
//      here because the tray menu cannot be driven without focus). Process must exit 0 within the timeout.
//  (2) Application shutdown tail (App.xaml.cs ExitCompleted -> Shutdown(0)) runs as part of (1); the
//      process must end, so the window cannot keep it alive.
//  (3) user close (Window.Close() as X does) -> hidden, not closed, UI still alive.
[Collection("Process")]
public class S32ExitPathsCloseWindowProcessTests
{
    [Fact]
    public void TrayExitPath_PipeExitCommand_ProcessExitsZeroWithinTimeout()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        var suffix = Guid.NewGuid().ToString("N");
        var settingsDir = Path.Combine(Path.GetTempPath(), "otz-s32-exit-" + suffix);
        Directory.CreateDirectory(settingsDir);
        try
        {
            using var first = HiddenDesktopProcess.Start(exe,
                $"--no-activate --settings-dir \"{settingsDir}\"", suffix);
            try
            {
                Assert.Null(first.WaitForExit(TimeSpan.FromSeconds(3))); // started and still running

                using var control = new SingleInstance(
                    SingleInstance.DefaultMutexName + suffix,
                    SingleInstance.BuildPipeName() + suffix);
                var reply = control.Send("EXIT");
                Assert.Equal("OK", reply.Reply);

                var code = first.WaitForExit(TimeSpan.FromSeconds(8));
                Assert.True(code.HasValue, "exit path did not end the process within 8 s (window kept it alive?)");
                Assert.Equal(0, code.Value);
            }
            finally
            {
                first.Kill();
            }
        }
        finally
        {
            try { Directory.Delete(settingsDir, recursive: true); } catch (IOException) { }
        }
    }
}

[Collection("Views")]
public class S32ExitPathsCloseWindowUiTests
{
    [Fact]
    public void UserClose_HidesMainWindow_DoesNotCloseIt()
    {
        using var ui = new UiSession();
        var settings = DeviceViewTests.BoundSettings(sleep: false);
        var (window, _, _, _, _) = DeviceViewTests.ShowBoundDetail(ui, settings);

        var closedCount = 0;
        var visibleBefore = ui.Invoke(() => window.IsVisible);
        ui.Invoke(() => { window.Closed += (_, _) => closedCount++; return true; });

        ui.Invoke(() => { window.Close(); return true; }); // what the user's X / Alt+F4 issues

        var visibleAfter = ui.Invoke(() => window.IsVisible);
        Assert.True(visibleBefore, "precondition: MainWindow must be visible before the user close");
        Assert.False(visibleAfter, "user close must hide MainWindow to the tray");
        Assert.Equal(0, closedCount); // Closed must NOT fire: the window stays alive for tray Show
    }
}
