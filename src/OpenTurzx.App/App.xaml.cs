// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal; } catch { }
        OpenTurzx.App.Shell.CrashHandler.Register(this, OpenTurzx.Core.Shell.LaunchArgs.Parse(e.Args));
        base.OnStartup(e);
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        var cla = OpenTurzx.Core.Shell.LaunchArgs.Parse(e.Args);
        if (cla.CrashTest == "view-ctor" && !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable(AppBootstrap.SuffixEnvVar)))
            _ = new CrashProbeView();
        var overrides = new BootstrapOverrides
        {
            ExitCompleted = () => Dispatcher.BeginInvoke(new System.Action(() => { CloseAllEditorsOnExit(MainWindow); Shutdown(0); })),
        };
        int code = AppBootstrap.Run(e.Args, overrides);
        if (code != 0 || !AppBootstrap.OwnerRunning)
        {
            Shutdown(code);
            return;
        }
        OpenTurzx.App.Shell.CrashHandler.StartupDone = true;
        if (cla.CrashTest == "dispatcher-post" && !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable(AppBootstrap.SuffixEnvVar)))
            Dispatcher.BeginInvoke(new System.Action(() => throw new System.InvalidOperationException("crash-test dispatcher-post")));
        var la = cla;
        if (OpenTurzx.App.Shell.SmokeRunner.Enabled(la)) OpenTurzx.App.Shell.SmokeRunner.Start(this, la.SettingsDir);
    }

    /// <summary>T45d: every exit path force-closes open editors (recovery snapshot kept, no unsaved prompt).</summary>
    internal static void CloseAllEditorsOnExit(System.Windows.Window? mainWindow) =>
        (mainWindow as MainWindow)?.EditorOpener?.CloseAll();
}

// CRASH1 test hook: a view whose constructor throws during startup.
internal sealed class CrashProbeView
{
    public CrashProbeView() => throw new System.InvalidOperationException("crash-test view-ctor");
}
